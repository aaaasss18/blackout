// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;

[Flags]
internal enum DevicePart { Gpu = 1, Memory = 2, Board = 4, Screen = 8, All = 15 }

internal enum ResultKind { Found, VerifiedOff, Sent, Unavailable, Failed }

[DataContract]
internal sealed class DeviceResult
{
    [DataMember] public DevicePart Part { get; set; }
    [DataMember] public ResultKind Kind { get; set; }
    [DataMember] public string Detail { get; set; }
    [DataMember(EmitDefaultValue=false)] public string DeviceKey { get; set; }
    [DataMember(EmitDefaultValue=false)] public string DeviceName { get; set; }

    internal bool Succeeded
    {
        get { return Kind == ResultKind.Found || Kind == ResultKind.VerifiedOff || Kind == ResultKind.Sent; }
    }
}

[DataContract]
internal sealed class LightingReport
{
    [DataMember] public string Title { get; set; }
    [DataMember] public string Diagnostics { get; set; }
    [DataMember] public List<DeviceResult> Results { get; set; }
    [IgnoreDataMember] internal Inventory Inventory;

    internal LightingReport(string title)
    {
        Title = title;
        Results = new List<DeviceResult>();
    }

    internal string LogText()
    {
        var text = new StringBuilder(Title);
        foreach (DeviceResult result in Results)
            text.AppendLine().Append(result.DeviceName??DeviceFacts.Name(result.Part)).Append(" — ").Append(result.Detail);
        if (!String.IsNullOrWhiteSpace(Diagnostics)) text.AppendLine().Append(Diagnostics.TrimEnd());
        return text.ToString();
    }
}

internal static class DeviceFacts
{
    internal static readonly DevicePart[] Order = { DevicePart.Gpu, DevicePart.Memory, DevicePart.Board, DevicePart.Screen };

    internal static string Name(DevicePart part)
    {
        switch (part)
        {
            case DevicePart.Gpu: return Ui.T("Видеокарта");
            case DevicePart.Memory: return Ui.T("Оперативная память");
            case DevicePart.Board: return Ui.T("Материнская плата");
            case DevicePart.Screen: return Ui.T("Экран водянки");
            default: throw new ArgumentOutOfRangeException("part");
        }
    }

    internal static string Model(DevicePart part)
    {
        switch (part)
        {
            case DevicePart.Gpu: return "MSI RTX 4070 Ti Gaming Slim";
            case DevicePart.Memory: return Ui.T("ADATA XPG DDR5-6000, 2 × 16 ГБ");
            case DevicePart.Board: return "ASUS PRIME Z790-A WIFI";
            case DevicePart.Screen: return "MSI MPG CORELIQUID P22";
            default: throw new ArgumentOutOfRangeException("part");
        }
    }
}

internal static class Lighting
{
    internal static bool IsAdministrator
    {
        get
        {
            using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
                return new System.Security.Principal.WindowsPrincipal(identity)
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
    }

    internal static T Exclusive<T>(Func<T> action)
    {
        using (var mutex = new Mutex(false, @"Local\Blackout.Hardware"))
        {
            bool acquired;
            try { acquired = mutex.WaitOne(4000); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new InvalidOperationException(Ui.T("Blackout уже работает с устройствами. Повтори через несколько секунд."));
            try { return action(); }
            finally { mutex.ReleaseMutex(); }
        }
    }

    internal static LightingReport Scan(){return ScanDirect(true);}
    internal static LightingReport ScanDirect(bool includeWindows)
    {
        return Execute(Ui.T("Проверка устройств"), report =>
        {
            var inventory=new Inventory();
            report.Inventory=inventory;
            try { if(includeWindows) inventory.Devices.AddRange(WindowsLights.List()); }
            catch(Exception error) { Console.WriteLine("Windows Lighting: "+error.Message); }
            inventory.Note=Ui.T("Прямое управление подсветкой.");
            ForDevice(report, DevicePart.Gpu, () => Blackout.ProbeGpu(false, false,null,inventory.Devices)
                ? Found(DevicePart.Gpu, Ui.T("RGB-контроллер MSI найден. Доступны цвет и эффекты."))
                : Missing(DevicePart.Gpu));
            ForDevice(report, DevicePart.Memory, ScanMemory);
            ForDevice(report, DevicePart.Board, () =>
            {
                BoardRam.Board(false, false);
                return Found(DevicePart.Board, Ui.T("Найден контроллер ASUS Aura."));
            });
            ForDevice(report, DevicePart.Screen, () => Blackout.ProbeP22()
                ? Found(DevicePart.Screen, Ui.T("USB-экран P22 найден. Доступны изображение и яркость."))
                : Missing(DevicePart.Screen));
            foreach(var item in report.Results.Where(r=>r.Succeeded)) inventory.Native|=item.Part;
            try { inventory.Devices.AddRange(UsbLighting.List((inventory.Native&DevicePart.Board)!=0)); }
            catch(Exception error) { Console.WriteLine("USB lighting: "+error.Message); }
            report.Results.RemoveAll(r=>!r.Succeeded);
            if((inventory.Native&DevicePart.Board)!=0) inventory.Devices.RemoveAll(d=>d.Provider=="ASUS Aura" && d.Address.IndexOf("VID_0B05&PID_19AF",StringComparison.OrdinalIgnoreCase)>=0);
            foreach(var device in inventory.Devices)
                report.Results.Add(ExternalResult(device,ResultKind.Found,device.About));
            Console.WriteLine(inventory.Note);
        });
    }
    private static DeviceResult ExternalResult(ExternalDevice device,ResultKind kind,string text)
    {
        return new DeviceResult { Part=0,DeviceKey=device.Id,DeviceName=device.Name,Kind=kind,Detail=text };
    }
    internal static LightingReport ApplyInventory(Inventory inventory, StudioScene scene,int mask,IEnumerable<ExternalDevice> extra,bool save,bool off)
    {
        scene.Validate();
        var summary=new LightingReport(off?Ui.T("Выключение подсветки"):Ui.T("Применение сцены «")+scene.Name+"»");
        int allowed=0;DevicePart parts=0;
        foreach(RigZone zone in Rig.Zones)
            if(Rig.Includes(mask,zone) && (inventory.Native&Rig.Part(zone))!=0) {allowed|=Rig.Bit(zone);parts|=Rig.Part(zone);}
        Action<LightingReport> add=r=> {summary.Results.AddRange(r.Results);summary.Diagnostics+=r.Diagnostics+Environment.NewLine;};
        if(allowed!=0)
        {
            if(!off) add(ApplyScene(scene,allowed,save));
            else add(Off(parts,save));
        }
        ExternalDevice[] targets=extra.ToArray();
        if(targets.Length>0) add(Execute(summary.Title,report=>
        {
                foreach(var device in targets)
                {
                    try
                    {
                        if(!inventory.Devices.Contains(device)) throw new InvalidDataException(Ui.T("Обнови список устройств."));
                        if(device.Health!="ready")throw new IOException(Ui.T("Контроллер недоступен. ")+device.Detail);
                        LightStyle style=scene.For(device,false).Copy();
                        if(off) style.Mode=LightMode.Off;
                        if(!device.Available.Contains(style.Mode)) throw new InvalidDataException(Ui.T("Это устройство не поддерживает эффект профиля."));
                        if(device.Provider=="MSI ITE9")
                        {
                            if(!Blackout.ProbeGpu(true,save,style,null,device)) throw new IOException(Ui.T("Видеокарта отключена или изменился RGB-контроллер."));
                        }
                        else if(device.Provider=="Windows") WindowsLights.Apply(device,style);
                        else UsbLighting.Apply(device,style,save,off);
                        report.Results.Add(ExternalResult(device,ResultKind.Sent,device.Provider=="Windows"?Ui.T("Эффект передан Windows. Приоритет подсветки определяет система."):Ui.T("Команда передана контроллеру подсветки.")));
                    }
                    catch(Exception error) {ReportError(report,device,error);}
                }
        }));
        if(summary.Results.Count==0) summary.Diagnostics=Ui.T("Нет доступных устройств для применения.");
        return summary;
    }
    private static void ReportError(LightingReport report,ExternalDevice device,Exception error)
    {
        Console.WriteLine(device.Name+" — "+error.Message);
        report.Results.Add(ExternalResult(device,ResultKind.Failed,error.Message));
    }

    internal static DeviceResult ScanMemory()
    {
        BoardRam.GuardBoard();
        int modules = 0, total = 0;
        using (var query = new ManagementObjectSearcher("SELECT PartNumber FROM Win32_PhysicalMemory"))
        using (var rows = query.Get())
        {
            foreach (ManagementObject row in rows)
            using (row)
            {
                total++;
                if (String.Equals(Convert.ToString(row["PartNumber"]).Trim(), "AX5U6000C3016G-BLABR", StringComparison.OrdinalIgnoreCase))
                    modules++;
            }
        }
        if (modules != 2 || total != 2) return Missing(DevicePart.Memory);
        Console.WriteLine("ADATA AX5U6000C3016G-BLABR: {0} modules.", modules);
        return Found(DevicePart.Memory, Ui.T("Найдены два модуля ADATA XPG."));
    }

    internal static LightingReport Off(DevicePart selection, bool save)
    {
        if (selection == 0 || (selection & ~DevicePart.All) != 0) throw new ArgumentOutOfRangeException("selection");
        if ((selection & DevicePart.Memory) != 0 && !BoardRam.CanOpenLightingDriver())
            throw new UnauthorizedAccessException(Ui.T("Драйвер памяти требует разрешения на запись."));
        return Execute(Ui.T("Выключение подсветки"), report =>
        {
            foreach (DevicePart part in DeviceFacts.Order)
            {
                if ((selection & part) != 0) ForDevice(report, part, () => OffOne(part, save));
            }
        });
    }

    private static DeviceResult OffOne(DevicePart part, bool save)
    {
        switch (part)
        {
            case DevicePart.Gpu:
                if (!Blackout.ProbeGpu(true, save)) return Missing(part);
                return Sent(part, save ? Ui.T("Выключение и сохранение отправлены контроллеру MSI.") : Ui.T("Команда выключения отправлена контроллеру MSI."));
            case DevicePart.Memory:
                BoardRam.Ram(true, save);
                return Result(part, ResultKind.VerifiedOff,
                    save ? Ui.T("Оба модуля подтвердили Off. Команда сохранения отправлена.") : Ui.T("Оба модуля подтвердили Off."));
            case DevicePart.Board:
                BoardRam.Board(true, save);
                return Sent(part, save ? Ui.T("Выключение и сохранение отправлены контроллеру ASUS Aura.") : Ui.T("Команда выключения отправлена контроллеру ASUS Aura."));
            case DevicePart.Screen:
                if (Blackout.P22Paths().Count == 0) return Missing(part);
                Blackout.OffP22();
                return Sent(part, Ui.T("Экран получил чёрный кадр с яркостью 0."));
            default:
                throw new ArgumentOutOfRangeException("part");
        }
    }

    internal static LightingReport Display(byte[] jpeg, int brightness)
    {
        return Execute(Ui.T("Изображение на P22"), report =>
            ForDevice(report, DevicePart.Screen, () =>
            {
                if (Blackout.P22Paths().Count == 0) return Missing(DevicePart.Screen);
                Blackout.SendP22Image(jpeg, brightness);
                return Sent(DevicePart.Screen, Ui.T("Изображение отправлено. Яркость ") + brightness + "%.");
            }));
    }

    internal static LightingReport SetRam(LightStyle first, LightStyle second, bool save)
    {
        return Execute(Ui.T("Подсветка памяти"), report => ForDevice(report, DevicePart.Memory, () =>
        {
            BoardRam.Ram(true, save, new[] { first, second });
            string who = first != null && second != null ? Ui.T("Оба модуля подтвердили режим.")
                : Ui.T("Модуль ") + (first != null ? "1" : "2") + Ui.T(" подтвердил режим.");
            return Sent(DevicePart.Memory, who);
        }));
    }

    internal static LightingReport ApplyScene(StudioScene scene, int mask, bool save)
    {
        if (mask <= 0 || (mask & ~Rig.All) != 0) throw new ArgumentOutOfRangeException("mask");
        scene.Validate();
        LightingReport ram = null;
        LightStyle a = Rig.Includes(mask, RigZone.Ram1) ? scene[RigZone.Ram1] : null;
        LightStyle b = Rig.Includes(mask, RigZone.Ram2) ? scene[RigZone.Ram2] : null;
        if (a != null || b != null) ram = SetRam(a,b,save);
        return Execute(Ui.T("Применение сцены «") + scene.Name + "»", report =>
        {
            if (ram != null)
            {
                report.Results.AddRange(ram.Results);
                Console.Write(ram.Diagnostics);
                if (ram.Results.Count == 0) report.Results.Add(Result(DevicePart.Memory, ResultKind.Failed, Ui.T("Память не подтвердила команду.")));
            }
            if (Rig.Includes(mask, RigZone.Gpu)) ForDevice(report, DevicePart.Gpu, () =>
                Blackout.ProbeGpu(true, save, scene[RigZone.Gpu]) ? Sent(DevicePart.Gpu, Ui.T("Команда видеокарте отправлена.")) : Missing(DevicePart.Gpu));
            if ((mask & 0x78) != 0) ForDevice(report, DevicePart.Board, () =>
            {
                BoardRam.Board(true, save, scene, mask);
                return Sent(DevicePart.Board, Ui.T("Команды выбранным зонам ASUS отправлены."));
            });
            if (Rig.Includes(mask, RigZone.Screen)) ForDevice(report, DevicePart.Screen, () =>
            {
                if (Blackout.P22Paths().Count != 1) return Missing(DevicePart.Screen);
                LightStyle style = scene[RigZone.Screen];
                if (style.Mode == LightMode.Off) Blackout.OffP22();
                else Blackout.SendP22Image(P22Picture.SceneFrame(style, scene.Image), style.Level);
                return Sent(DevicePart.Screen, Ui.T("Кадр передан экрану P22."));
            });
        });
    }

    private static LightingReport Execute(string title, Action<LightingReport> action)
    {
        return Exclusive(() =>
        {
            var report = new LightingReport(title);
            TextWriter previous = Console.Out;
            using (var diagnostics = new StringWriter())
            {
                Console.SetOut(diagnostics);
                try { action(report); }
                finally { Console.SetOut(previous); }
                report.Diagnostics = diagnostics.ToString();
            }
            return report;
        });
    }

    private static void ForDevice(LightingReport report, DevicePart part, Func<DeviceResult> action)
    {
        try { report.Results.Add(action()); }
        catch (Exception error)
        {
            Console.WriteLine("{0}: {1}", part, error.Message);
            report.Results.Add(Result(part, ResultKind.Failed, Ui.T("Не удалось выполнить действие. Подробности в журнале.")));
        }
    }

    private static DeviceResult Missing(DevicePart part)
    {
        return Result(part, ResultKind.Unavailable, Ui.T("Совместимое устройство не найдено."));
    }

    private static DeviceResult Found(DevicePart part, string detail) { return Result(part, ResultKind.Found, detail); }
    private static DeviceResult Sent(DevicePart part, string detail) { return Result(part, ResultKind.Sent, detail); }
    private static DeviceResult Result(DevicePart part, ResultKind kind, string detail)
    { return new DeviceResult { Part = part, Kind = kind, Detail = detail }; }
}
