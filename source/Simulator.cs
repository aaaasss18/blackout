// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

internal sealed class Simulator : BenchAdapter
{
    internal override string Id
    {
        get
        {
            return "sim";
        }
    }

    internal readonly List<BenchDevice> Devices = new List<BenchDevice>();
    internal readonly Dictionary<string, BenchValue> Sent = new Dictionary<string, BenchValue>();
    internal string Hung, Unplug;
    internal int Limit = 1200;
    internal override int Deadline(string operation)
    {
        return Limit;
    }

    internal Simulator(bool empty = false)
    {
        if (empty)
            return;
        Add("bar", "Световая планка", Z("body", "Видеокарта", RigZone.Gpu, false, false, 1, false));
        Add("memory", "Двухзонная память", Z("left", "Левая планка", RigZone.Ram1, true, false, 0, true), Z("right", "Правая планка", RigZone.Ram2, true, false, 0, true));
        Add("strip", "Адресная лента RGBW", Z("strip", "Лента · 24 LED", RigZone.Header1, true, true, 24, true));
        Add("base", "Контур платы", Z("edge", "Контур платы", RigZone.Board, true, false, 1, true));
        Add("panel", "Круглый экран", NativeBench.Zone(RigZone.Screen));
        Devices.Add(new BenchDevice { Id = "undocumented", Name = "Неизвестный контроллер", Adapter = Id, Health = "unknown", Detail = "Протокол отсутствует. Доступен только просмотр." });
    }

    internal static ZoneCaps Z(string id, string name, RigZone role, bool level, bool individual, int leds, bool effects)
    {
        var z = new ZoneCaps
        {
            Id = id,
            Name = name,
            Role = role.ToString(),
            LedCount = leds,
            Format = individual ? "RGBW" : "RGB",
            Individual = individual,
            SoftwareUpdates = true,
            HardwareEffects = effects
        };
        z.Modes.Add(new ModeCaps { Id = "Off" });
        z.Modes.Add(new ModeCaps { Id = "Solid", Color = true, Brightness = level });
        if (effects)
            foreach (string m in new[]
            {
                "Breath",
                "Chase"
            }

            )
                z.Modes.Add(new ModeCaps { Id = m, Color = true, Brightness = level, Speed = true, SpeedSteps = 5, Direction = m == "Chase" });
        return z;
    }

    private void Add(string id, string name, params ZoneCaps[] zones)
    {
        Devices.Add(new BenchDevice { Id = id, Name = name, HardwareKey = "simulator:" + id, Adapter = Id, Detail = "Виртуальное устройство", Zones = zones.ToList() });
    }

    internal override AdapterReply Discover(CancellationToken t)
    {
        return new AdapterReply
        {
            Devices = Copy(Devices),
            Detail = "Симулятор оборудования"
        };
    }

    private static List<BenchDevice> Copy(List<BenchDevice> d)
    {
        return BenchJson.Read<List<BenchDevice>>(BenchJson.Bytes(d));
    }

    internal override AdapterReply GetCapabilities(string id, CancellationToken t)
    {
        var d = Devices.FirstOrDefault(x => x.Id == id);
        return d == null ? AdapterReply.Fail("offline", Ui.T("Устройство отключено.")) : new AdapterReply
        {
            State = d.Health,
            Detail = d.Detail,
            Devices = Copy(new List<BenchDevice> { d })
        };
    }

    internal override AdapterReply HealthCheck(string id, CancellationToken t)
    {
        return GetCapabilities(id, t);
    }

    internal override AdapterReply ApplyState(AdapterRequest r, CancellationToken t)
    {
        var d = Devices.FirstOrDefault(x => x.Id == r.Device);
        if (d == null)
            return AdapterReply.Fail("offline", Ui.T("Устройство отключено."));
        if (r.Device == Hung)
        {
            t.WaitHandle.WaitOne();
            t.ThrowIfCancellationRequested();
        }

        if (r.Device == Unplug)
        {
            d.Health = "offline";
            return AdapterReply.Fail("offline", Ui.T("Соединение потеряно во время эффекта."));
        }

        if (!d.Ready)
            return AdapterReply.Fail(d.Health, d.Detail);
        ValidateWrite(d, r);
        lock (Sent)
            foreach (var w in r.Zones)
                Sent[d.Key + "/" + w.Zone] = w.Value.Copy();
        return new AdapterReply
        {
            Detail = Ui.T("Принято симулятором.")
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
