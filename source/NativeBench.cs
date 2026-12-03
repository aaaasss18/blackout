// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading;
using Microsoft.Win32;

internal static class NativeBench
{
    internal static string Key(RigZone z)
    {
        return "native/" + Rig.Part(z).ToString().ToLowerInvariant();
    }

    internal static string Machine
    {
        get
        {
            return Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", Environment.MachineName));
        }
    }

    internal static bool Serial(string v)
    {
        if (String.IsNullOrWhiteSpace(v))
            return false;
        v = v.Trim().ToLowerInvariant();
        return v.Length >= 3 && v != "n/a" && v != "none" && v != "unknown" && v != "default string" && !v.Contains("to be filled") && v.Distinct().Count() > 1;
    }

    private static string Identity(DevicePart p)
    {
        string[] values;
        if (p == DevicePart.Screen)
        {
            values = Blackout.P22Paths().ToArray();
            if (values.Length != 1)
                return null;
        }
        else
        {
            string field = p == DevicePart.Gpu ? "PNPDeviceID" : "SerialNumber";
            string table = p == DevicePart.Memory ? "Win32_PhysicalMemory" : p == DevicePart.Board ? "Win32_BaseBoard" : "Win32_VideoController";
            using (var q = new ManagementObjectSearcher("SELECT " + field + " FROM " + table))
            using (var rows = q.Get())
                values = rows.Cast<ManagementObject>().Select(r => Convert.ToString(r[field]).Trim()).Where(v => p != DevicePart.Gpu || v.IndexOf("VEN_10DE&DEV_2782&SUBSYS_E1301462", StringComparison.OrdinalIgnoreCase) >= 0).OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToArray();
            if (p == DevicePart.Gpu && values.Length != 1)
                return null;
        }

        bool portable = (p == DevicePart.Memory || p == DevicePart.Board) && values.Length > 0 && values.All(Serial) && values.Distinct().Count() == values.Length;
        return ExternalDevice.Key(p.ToString().ToLowerInvariant(), (portable ? "serial" : Machine) + "|" + String.Join("|", values));
    }

    internal static ZoneCaps Zone(RigZone z)
    {
        var caps = new ZoneCaps
        {
            Id = z.ToString(),
            Role = z.ToString(),
            Name = Rig.Names[(int)z],
            Format = z == RigZone.Screen ? "Display" : "RGB",
            HardwareEffects = z != RigZone.Screen,
            SoftwareUpdates = true,
            LedCount = z == RigZone.Board ? 4 : 0
        };
        foreach (var m in Rig.Available(z))
            caps.Modes.Add(new ModeCaps { Id = m.ToString(), Color = Rig.Colored(m), Brightness = Rig.HasLevel(z, m), Speed = Rig.HasSpeed(z, m), Direction = Rig.CanReverse(z, m), SpeedSteps = Rig.MaxSpeed(z), LevelStep = z == RigZone.Gpu ? 20 : 1 });
        return caps;
    }

    internal static ZoneCaps External(ExternalDevice d)
    {
        var z = new ZoneCaps
        {
            Id = "main",
            Name = d.Name,
            Role = d.Position.HasValue ? d.Position.Value.ToString() : "External",
            LedCount = Math.Max(0, Math.Min(8192, d.Count)),
            Individual = d.Provider == "Windows" && d.Count > 1 && d.Count <= 8192,
            SoftwareUpdates = true,
            HardwareEffects = d.Provider != "Windows"
        };
        foreach (var m in d.Available)
            z.Modes.Add(new ModeCaps { Id = m.ToString(), Color = d.CanColor(m), Brightness = d.HasLevel(m), Speed = d.HasSpeed(m), Direction = d.CanReverse(m), SpeedSteps = d.MaxSpeed, LevelStep = d.Provider == "MSI ITE9" ? 20 : 1 });
        return z;
    }

    private static bool Competing()
    {
        foreach (var name in new[]
        {
            "OpenRGB",
            "SignalRgb",
            "SignalRgbLauncher",
            "LEDKeeper2",
            "iCUE"
        }

        )
            foreach (var process in Process.GetProcessesByName(name))
                using (process)
                    return true;
        return false;
    }

    private static List<BenchDevice> Passive()
    {
        var result = new List<BenchDevice>();
        using (var q = new ManagementObjectSearcher("SELECT Name,PNPDeviceID FROM Win32_PnPEntity WHERE PNPClass='HIDClass'"))
        using (var rows = q.Get())
            foreach (ManagementObject row in rows)
                using (row)
                {
                    string n = Convert.ToString(row["Name"]), p = Convert.ToString(row["PNPDeviceID"]);
                    if (p.Length == 0 || !(n.IndexOf("RGB", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Lighting Controller", StringComparison.OrdinalIgnoreCase) >= 0))
                        continue;
                    result.Add(new BenchDevice { Id = ExternalDevice.Key("hid", p), Name = n, Adapter = "native", Health = "unknown", HardwareKey = p, Detail = Ui.T("Windows видит HID-устройство. Протокол подсветки не подтверждён.") });
                }

        return result;
    }

    internal static int Worker()
    {
        AdapterReply reply;
        try
        {
            var r = BenchJson.Read<AdapterRequest>(ProcessBench.Bounded(Console.OpenStandardInput(), 6 * 1024 * 1024));
            reply = Handle(r);
        }
        catch (Exception e)
        {
            reply = AdapterReply.Fail("error", e.GetBaseException().Message);
        }

        var bytes = BenchJson.Bytes(reply);
        using (var output = Console.OpenStandardOutput())
        {
            output.Write(bytes, 0, bytes.Length);
            output.Flush();
        }

        return reply.Ok ? 0 : 1;
    }

    private static AdapterReply Outcome(LightingReport report)
    {
        if (report.Results.Count > 0 && report.Results.All(x => x.Succeeded))
            return new AdapterReply { Detail = report.LogText() };
        return AdapterReply.Fail(report.Results.Any(x => x.Kind == ResultKind.Unavailable) ? "offline" : "error", report.LogText());
    }

    internal static AdapterReply WriteMemory(RamLightCommand c)
    {
        if (Competing()) return AdapterReply.Fail("busy", Ui.T("Память занята другой утилитой подсветки."));
        if (!RamLightCommand.ValidDevice(c.Device) || Identity(DevicePart.Memory) != c.Device || !Lighting.ScanMemory().Succeeded)
            return AdapterReply.Fail("offline", Ui.T("Состав памяти изменился. Обнови устройства."));
        return Outcome(Lighting.SetRam(c.First, c.Second, c.Persist));
    }

    private static AdapterReply KnownTarget(DevicePart part, AdapterRequest request)
    {
        if (Competing()) return AdapterReply.Fail("busy", Ui.T("Управление занято другой утилитой освещения."));
        if (Identity(part) != request.Device) return AdapterReply.Fail("offline", Ui.T("Состав оборудования изменился. Обнови устройства."));
        if (request.Op == "health_check")
        {
            if (part == DevicePart.Board) BoardRam.Board(false, false);
            if (part == DevicePart.Memory && !Lighting.ScanMemory().Succeeded) return AdapterReply.Fail("offline", Ui.T("Состав памяти изменился."));
            return new AdapterReply { Detail = Ui.T("Устройство обнаружено.") };
        }

        var target = new BenchDevice { Id = request.Device, Adapter = "native", Zones = Rig.Zones.Where(z => Rig.Part(z) == part).Select(Zone).ToList() };
        BenchAdapter.ValidateWrite(target, request);
        if (part == DevicePart.Memory) return WriteMemory(RamLightCommand.From(target, request));
        var scene = StudioScene.Preset(3);
        if (request.Image != null)
        {
            if (part != DevicePart.Screen || !request.Zones.Any(w => w.Value.Mode == "Picture"))
                return AdapterReply.Fail("error", Ui.T("Изображение можно передать только на экран."));
            new BenchProfile { Name = "P22", Image = request.Image }.Validate();
            scene.Image = Convert.FromBase64String(request.Image);
        }
        int mask = 0;
        foreach (var w in request.Zones)
        {
            var zone = (RigZone)Enum.Parse(typeof(RigZone), w.Zone);
            var value = w.Value.Native();
            value.Level = Rig.Level(zone, value.Level);
            scene.Styles[(int)zone] = value;
            mask |= Rig.Bit(zone);
        }
        return Outcome(Lighting.ApplyScene(scene, mask, request.Persist));
    }

    private static AdapterReply Handle(AdapterRequest r)
    {
        if (r == null || r.Version != 1 || !new[]
        {
            "discover",
            "get_capabilities",
            "health_check",
            "apply_state",
            "stop",
            "restore"
        }.Contains(r.Op))
            return AdapterReply.Fail("error", Ui.T("Недопустимая операция."));
        Console.SetOut(TextWriter.Null);
        if (r.Op != "discover" && r.Op != "get_capabilities" && !String.IsNullOrEmpty(r.Device))
            foreach (var part in DeviceFacts.Order)
                if (r.Device.StartsWith(part.ToString().ToLowerInvariant() + "-", StringComparison.Ordinal))
                    return KnownTarget(part, r);
        var passive = new List<BenchDevice>();
        string passiveNote = "";
        try
        {
            passive = Passive();
        }
        catch (Exception e)
        {
            passiveNote = Ui.T("Перечень HID · ") + e.Message + "\n";
        }

        if (Competing())
        {
            foreach (var d in passive)
            {
                d.Health = "busy";
                d.Detail = Ui.T("Активна другая утилита освещения. Прямой доступ приостановлен.");
            }

            if (r.Op == "discover")
                return new AdapterReply
                {
                    Devices = passive,
                    Detail = Ui.T("Другая утилита управляет подсветкой. Прямые контроллеры не опрашиваются.")
                };
            return AdapterReply.Fail("busy", Ui.T("Управление занято другой утилитой освещения."));
        }

        var report = Lighting.ScanDirect(false);
        var inventory = report.Inventory;
        var devices = new List<BenchDevice>();
        foreach (var p in DeviceFacts.Order.Where(p => (p & inventory.Native) != 0))
        {
            string id;
            try
            {
                id = Identity(p);
            }
            catch (Exception e)
            {
                passiveNote += DeviceFacts.Name(p) + " · " + e.Message + "\n";
                id = null;
            }

            if (id == null)
            {
                devices.Add(new BenchDevice { Id = "ambiguous-" + p.ToString().ToLowerInvariant(), Name = DeviceFacts.Model(p), Adapter = "native", Health = "unknown", Detail = Ui.T("Устойчивая идентификация этой конфигурации отсутствует.") });
                continue;
            }

            var d = new BenchDevice
            {
                Adapter = "native",
                Id = id,
                HardwareKey = id,
                Name = DeviceFacts.Model(p),
                Detail = report.Results.First(x => x.Part == p).Detail,
                Zones = Rig.Zones.Where(z => Rig.Part(z) == p).Select(Zone).ToList()
            };
            if (p == DevicePart.Memory)
            {
                try
                {
                    using (var service = new System.ServiceProcess.ServiceController("PawnIO"))
                        if (service.Status != System.ServiceProcess.ServiceControllerStatus.Running)
                            throw new IOException();
                    d.RequiresMemoryAccess = !BoardRam.CanOpenLightingDriver();
                }
                catch
                {
                    d.Health = "error";
                    d.Detail = Ui.T("Память обнаружена по модели. Для доступа к её подсветке нужен работающий драйвер PawnIO.");
                }
            }

            devices.Add(d);
        }

        var external = new Dictionary<string, Dictionary<string, ExternalDevice>>();
        foreach (var group in inventory.Devices.GroupBy(d => d.Provider + "|" + d.Address))
        {
            var first = group.First();
            string id = ExternalDevice.Key("path", Machine + "|" + group.Key);
            var channels = new Dictionary<string, ExternalDevice>();
            var entry = new BenchDevice
            {
                Id = id,
                Adapter = "native",
                Name = first.Name.Split('·')[0].Trim(),
                HardwareKey = first.Address,
                Detail = first.Provider + " · " + first.TypeName
            };
            if (first.Health != "ready")
            {
                entry.Health = first.Health;
                entry.Detail = first.Detail;
                devices.Add(entry);
                continue;
            }

            foreach (var d in group)
            {
                var z = External(d);
                z.Id = d.Provider == "MSI ITE9" ? "main" : d.Channel < 0 ? "board" : "channel-" + (d.Channel + 1);
                channels.Add(z.Id, d);
                entry.Zones.Add(z);
            }

            external.Add(id, channels);
            devices.Add(entry);
        }

        foreach (var u in passive)
        {
            string hid = u.HardwareKey.Replace('#', '\\');
            int end = hid.LastIndexOf('\\');
            string family = end > 0 ? hid.Substring(0, end) : hid;
            if (devices.Any(d => (d.HardwareKey ?? "").Replace('#', '\\').IndexOf(family, StringComparison.OrdinalIgnoreCase) >= 0) || ((inventory.Native & DevicePart.Board) != 0 && hid.IndexOf("VID_0B05&PID_19AF", StringComparison.OrdinalIgnoreCase) >= 0))
                continue;
            devices.Add(u);
        }

        if (r.Op == "discover")
            return new AdapterReply
            {
                Devices = devices,
                Detail = passiveNote + (String.IsNullOrWhiteSpace(report.Diagnostics) ? Ui.T("Прямое подключение") : report.Diagnostics.Trim())
            };
        var target = devices.FirstOrDefault(d => d.Id == r.Device);
        if (target == null)
            return AdapterReply.Fail("offline", Ui.T("Устройство исчезло или изменился его идентификатор."));
        if (r.Op == "get_capabilities" || r.Op == "health_check")
            return new AdapterReply
            {
                State = target.Health,
                Detail = target.Detail,
                Devices = new List<BenchDevice>
                {
                    target
                }
            };
        if (!target.Ready)
            return AdapterReply.Fail(target.Health, target.Detail);
        BenchAdapter.ValidateWrite(target, r);
        var scene = StudioScene.Preset(3);
        var targetChannels = external[target.Id];
        var targets = new List<ExternalDevice>();
        scene.External = new List<ExternalSetting>();
        foreach (var w in r.Zones)
        {
            var d = targetChannels[w.Zone];
            var style = w.Value.Native();
            if (d.Provider == "MSI ITE9")
                style.Level = Rig.Level(RigZone.Gpu, style.Level);
            scene.External.Add(new ExternalSetting { Id = d.Id, Style = style });
            targets.Add(d);
        }

        return Outcome(Lighting.ApplyInventory(inventory, scene, 0, targets, r.Persist, r.Op == "stop"));
    }
}

internal sealed class WindowsBench : BenchAdapter
{
    private readonly Dictionary<string, ExternalDevice> map = new Dictionary<string, ExternalDevice>();
    internal override string Id
    {
        get
        {
            return "windows";
        }
    }

    internal override AdapterReply Discover(CancellationToken token)
    {
        var items = WindowsLights.List();
        lock (map)
        {
            map.Clear();
            foreach (var d in items)
                map[d.Id] = d;
        }

        return new AdapterReply
        {
            Devices = items.Select(Describe).ToList(),
            Detail = Ui.T("Динамическое освещение Windows · ") + items.Count
        };
    }

    private BenchDevice Describe(ExternalDevice d)
    {
        return new BenchDevice
        {
            Adapter = Id,
            Id = d.Id,
            Name = d.Name,
            HardwareKey = d.Address,
            Health = d.Health,
            Detail = String.IsNullOrEmpty(d.Detail) ? Ui.T("Приоритет управления определяет Windows.") : d.Detail,
            Zones = new List<ZoneCaps>
            {
                NativeBench.External(d)
            }
        };
    }

    internal override AdapterReply GetCapabilities(string key, CancellationToken token)
    {
        lock (map)
        {
            ExternalDevice d;
            return map.TryGetValue(key, out d) ? new AdapterReply
            {
                Devices = new List<BenchDevice>
                {
                    Describe(d)
                }
            }

            : AdapterReply.Fail("offline", Ui.T("Устройство отсоединено."));
        }
    }

    internal override AdapterReply HealthCheck(string key, CancellationToken token)
    {
        var d = WindowsLights.List().FirstOrDefault(x => x.Id == key);
        return d == null ? AdapterReply.Fail("offline", Ui.T("Устройство отсоединено.")) : new AdapterReply
        {
            State = d.Health,
            Detail = d.Detail
        };
    }

    internal override AdapterReply ApplyState(AdapterRequest r, CancellationToken token)
    {
        ExternalDevice d;
        lock (map)
        {
            if (!map.TryGetValue(r.Device, out d))
                return AdapterReply.Fail("offline", Ui.T("Устройство отсоединено."));
        }

        ValidateWrite(Describe(d), r);
        WindowsLights.Apply(d, r.Zones[0].Value.Native(), r.Zones[0].Value.Pixels);
        return new AdapterReply
        {
            Detail = Ui.T("Состояние передано Windows.")
        };
    }

    internal override AdapterReply Stop(AdapterRequest r, CancellationToken t)
    {
        return ApplyState(r, t);
    }

    internal override AdapterReply Restore(AdapterRequest r, CancellationToken t)
    {
        return ApplyState(r, t);
    }
}
