// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using Windows.Devices.Lights.Effects;
using Windows.Foundation.Metadata;

internal sealed class ExternalDevice
{
    internal string Id,Name,Provider,Address;
    internal int Count;
    internal string Health="ready",Detail="";
    internal RigZone? Position;
    internal string TypeName;
    internal int Channel,FixedCount,HeaderCount;
    internal LightMode[] Available
    {
        get
        {
            return Provider=="Windows" ? new[]{LightMode.Off,LightMode.Solid,LightMode.Breath,LightMode.Flash,LightMode.Rainbow} :
                new[]{LightMode.Off,LightMode.Solid,LightMode.Breath,LightMode.Flash,LightMode.Rainbow,LightMode.Chase};
        }
    }
    internal static string Key(string provider,string identity)
    {
        using(var sha=SHA256.Create())
            return provider+"-"+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-","").ToLowerInvariant();
    }
    internal bool HasLevel(LightMode effect)
    {
        return effect!=LightMode.Off && (Provider=="Windows" || Provider=="MSI ITE9" || effect!=LightMode.Rainbow);
    }
    internal bool HasSpeed(LightMode effect) { return Rig.Dynamic(effect) && Provider!="ASUS Aura"; }
    internal int MaxSpeed { get { return Provider=="Corsair USB" || Provider=="MSI ITE9"?3:5; } }
    internal bool CanReverse(LightMode effect) { return (Provider=="MSI ITE9" && effect==LightMode.Rainbow) || (Provider=="Corsair USB" && (effect==LightMode.Chase || effect==LightMode.Rainbow)); }
    internal bool CanColor(LightMode effect) { return Rig.Colored(effect); }
    internal LightStyle Fallback(StudioScene scene)
    {
        var style=scene[Position??RigZone.Gpu].Copy();
        style.Rotation=0;
        style.Speed=Math.Min(style.Speed,MaxSpeed);
        if(Provider=="MSI ITE9") style.Level=Rig.Level(RigZone.Gpu,style.Level);
        if(!Available.Contains(style.Mode)) style.Mode=Available.Contains(LightMode.Solid)?LightMode.Solid:Available[0];
        return style;
    }
    internal string About { get { return Provider+(Count>0?" · "+Count+" LED":"")+(String.IsNullOrWhiteSpace(TypeName)?"":" · "+TypeName); } }
}

[DataContract]
internal sealed class ExternalSetting
{
    [DataMember(Name="id",IsRequired=true)] public string Id;
    [DataMember(Name="light",IsRequired=true)] public LightStyle Style;
}

internal sealed class Inventory
{
    internal DevicePart Native;
    internal readonly List<ExternalDevice> Devices=new List<ExternalDevice>();
    internal string Note;
    internal int Total { get { return DeviceFacts.Order.Count(p=>(p&Native)!=0)+Devices.Count; } }
}

internal static class WindowsLights
{
    // Holding the objects while the window is open preserves Windows foreground ownership.
    private static readonly ConcurrentDictionary<string,LampArray> handles=new ConcurrentDictionary<string,LampArray>();
    private static readonly ConcurrentDictionary<string,LampArrayEffectPlaylist> effects=new ConcurrentDictionary<string,LampArrayEffectPlaylist>();
    private static readonly ConcurrentDictionary<string,object> gates=new ConcurrentDictionary<string,object>();
    internal static List<ExternalDevice> List()
    {
        var result=new List<ExternalDevice>();
        if(!ApiInformation.IsTypePresent("Windows.Devices.Lights.LampArray")) return result;
        using(var stop=new CancellationTokenSource(3500))
        {
            var devices=DeviceInformation.FindAllAsync(LampArray.GetDeviceSelector()).AsTask(stop.Token).GetAwaiter().GetResult();
            foreach(var info in devices)
                if(info.IsEnabled)
                {
                    var entry=new ExternalDevice { Provider="Windows",Id=ExternalDevice.Key("win",NativeBench.Machine+"|"+info.Id),Address=info.Id,
                        Name=String.IsNullOrWhiteSpace(info.Name)?Ui.T("Устройство Windows Lighting"):info.Name,TypeName="HID LampArray" };
                    try {
                        var lamp=LampArray.FromIdAsync(info.Id).AsTask(stop.Token).GetAwaiter().GetResult();
                        if(lamp==null){entry.Health="busy";entry.Detail=Ui.T("Windows не предоставила доступ.");}
                        else {entry.Count=lamp.LampCount;
                            if(ApiInformation.IsPropertyPresent("Windows.Devices.Lights.LampArray","IsAvailable") && !lamp.IsAvailable)entry.Health="busy";
                            if(ApiInformation.IsPropertyPresent("Windows.Devices.Lights.LampArray","IsConnected") && !lamp.IsConnected)entry.Health="offline";}
                    } catch(UnauthorizedAccessException){entry.Health="busy";} catch(Exception e){entry.Health="error";entry.Detail=e.Message;}
                    result.Add(entry);
                }
            foreach(string old in handles.Keys.Where(key=>!result.Any(d=>d.Id==key)).ToArray())
                lock(gates.GetOrAdd(old,_=>new object())){LampArray gone;StopEffect(old);handles.TryRemove(old,out gone);}
        }
        return result;
    }
    internal static void Apply(ExternalDevice device,LightStyle style,List<PixelValue> pixels=null)
    {
        if(device.Id!=ExternalDevice.Key("win",NativeBench.Machine+"|"+device.Address)) throw new InvalidDataException(Ui.T("Идентификатор устройства изменился."));
        lock(gates.GetOrAdd(device.Id,_=>new object()))
        {
            LampArray lamp;
            if(!handles.TryGetValue(device.Id,out lamp))
            {
                using(var stop=new CancellationTokenSource(4000)) lamp=LampArray.FromIdAsync(device.Address).AsTask(stop.Token).GetAwaiter().GetResult();
                if(lamp==null) throw new IOException(Ui.T("Windows не открыла устройство. Проверь доступ к динамическому освещению."));
                handles[device.Id]=lamp;
            }
            const string type="Windows.Devices.Lights.LampArray";
            if(ApiInformation.IsPropertyPresent(type,"IsConnected") && !lamp.IsConnected) {LampArray gone;handles.TryRemove(device.Id,out gone);throw new IOException(Ui.T("Устройство отсоединено.")); }
            if(ApiInformation.IsPropertyPresent(type,"IsAvailable") && !lamp.IsAvailable)
                throw new IOException(Ui.T("Windows передала управление другому приложению. Проверь приоритет в параметрах динамического освещения."));
            bool dark=style.Mode==LightMode.Off;
            StopEffect(device.Id);
            lamp.IsEnabled=true;
            var color=Windows.UI.Color.FromArgb(255,style.Red,style.Green,style.Blue);
            lamp.BrightnessLevel=dark?0:style.Level/100.0;
            if(!Rig.Dynamic(style.Mode))
            {
                if(!dark && pixels!=null && pixels.Count>0) {
                    if(pixels.Any(p=>p.Index>=lamp.LampCount)) throw new IOException(Ui.T("Изменилось число LED."));
                    var colors=Enumerable.Repeat(color,lamp.LampCount).ToArray();
                    foreach(var p in pixels) colors[p.Index]=Windows.UI.Color.FromArgb(255,(byte)(p.Rgb>>16),(byte)(p.Rgb>>8),(byte)p.Rgb);
                    lamp.SetColorsForIndices(colors,Enumerable.Range(0,colors.Length).ToArray());
                } else lamp.SetColor(dark?Windows.UI.Colors.Black:color);
            }
            else
            {
                if(lamp.LampCount<1 || lamp.LampCount>65535) throw new InvalidDataException(Ui.T("Неизвестное число светодиодов."));
                int[] lamps=Enumerable.Range(0,lamp.LampCount).ToArray();
                var list=new LampArrayEffectPlaylist { RepetitionMode=LampArrayRepetitionMode.Forever,EffectStartMode=LampArrayEffectStartMode.Sequential };
                double period=2.8-(style.Speed-1)*.45;
                if(style.Mode==LightMode.Rainbow)
                {
                    foreach(var shade in new[]{Windows.UI.Colors.Red,Windows.UI.Colors.Yellow,Windows.UI.Colors.Lime,
                        Windows.UI.Colors.Cyan,Windows.UI.Colors.Blue,Windows.UI.Colors.Magenta})
                        list.Append(new LampArrayColorRampEffect(lamp,lamps) { Color=shade,RampDuration=TimeSpan.FromSeconds(period/3),
                            CompletionBehavior=LampArrayEffectCompletionBehavior.KeepState });
                }
                else
                {
                    double ramp=style.Mode==LightMode.Breath ? period*.46 : .02;
                    list.Append(new LampArrayBlinkEffect(lamp,lamps) { Color=color,AttackDuration=TimeSpan.FromSeconds(ramp),
                        DecayDuration=TimeSpan.FromSeconds(ramp),SustainDuration=TimeSpan.FromSeconds(period/2-ramp),
                        RepetitionDelay=TimeSpan.FromSeconds(period/2-ramp),Occurrences=1 });
                }
                effects[device.Id]=list;
                list.Start();
            }
        }
    }
    private static void StopEffect(string key)
    {
        LampArrayEffectPlaylist prior;
        if(effects.TryRemove(key,out prior))prior.Stop();
    }
}
