// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.InteropServices;

[DataContract] internal sealed class Meter
{
    [DataMember] internal string Id, Name, Unit;
    [DataMember] internal double Value;
    [DataMember] internal double? Capacity;
}
[DataContract] internal sealed class FanReading
{
    [DataMember] internal string Id, Name, Device, DeviceId, Mode, Group, Preset, RpmSource, ControlProblem;
    [DataMember] internal int? Rpm, DriverRpm, Duty, Target, FixedDuty, Min, Max, Temperature, Low, Middle;
    [DataMember] internal long SampledAt;
    [DataMember] internal int TestMilliseconds, ChannelCount;
    [DataMember] internal bool Adjustable;
    [DataMember] internal bool AccessRequired;
    [DataMember] internal bool Pump, BoardChannel;
    internal FanReading Copy(){return (FanReading)MemberwiseClone();}
    // The timestamp is from the local performance counter, shared by the worker and the window.
    internal bool Fresh(long now)
    {
        if(!Rpm.HasValue || SampledAt<=0 || SampledAt>now)return false;
        return now-SampledAt<=Stopwatch.Frequency*(RpmSource=="NVAPI" || RpmSource=="sim" || RpmSource==BoardCooling.Source?2:7);
    }
}
[DataContract] internal sealed class ThermalFrame
{
    [DataMember] internal List<Meter> Meters=new List<Meter>();
    [DataMember] internal List<FanReading> Fans=new List<FanReading>();
    [DataMember] internal string Notice, Board, BoardStatus;
    [DataMember] internal bool Applied, Managed, ThroughAccess;
    internal void Meter(string id,string name,string unit,double value,double? capacity=null)
    {
        if(!Double.IsNaN(value) && !Double.IsInfinity(value))
            Meters.Add(new Meter { Id=id,Name=name,Unit=unit,Value=value,Capacity=capacity });
    }
}
[DataContract] internal sealed class CoolingCommand
{
    [DataMember] internal string Op="read", Fan, Preset;
    [DataMember] internal int Low, Middle, Duty;
    [DataMember] internal bool Together, BoardTelemetry;

    internal bool TakesControl {get{return Op=="curve" || Op=="manual" || Op=="test";}}
    internal bool Allowed
    {
        get
        {
            if(Op=="read" || Op=="quit" || Op=="reset-all")return true;
            return (TakesControl || Op=="auto" || Op=="end-test") && (!Together || Op=="manual" || Op=="auto") &&
                !String.IsNullOrEmpty(Fan) && Fan.Length<=160 && (Preset==null || Preset.Length<=24);
        }
    }
}

internal sealed class WindowsMeters
{
    [StructLayout(LayoutKind.Sequential)] private struct Ram
    {
        public uint Size,Load; public ulong Total,Available,Page,PageFree,Virtual,VirtualFree,Extended;
    }
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref Ram value);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    private long previousIdle,previousTotal;
    internal void Read(ThermalFrame result)
    {
        long idle,kernel,user;
        if(GetSystemTimes(out idle,out kernel,out user))
        {
            long total=kernel+user, elapsed=total-previousTotal;
            if(previousTotal>0 && elapsed>0)result.Meter("cpu","Загрузка CPU","%",Math.Max(0,Math.Min(100,(1-(idle-previousIdle)/(double)elapsed)*100)),100);
            previousIdle=idle; previousTotal=total;
        }
        var ram=new Ram {Size=(uint)Marshal.SizeOf(typeof(Ram))};
        if(GlobalMemoryStatusEx(ref ram) && ram.Total>=ram.Available)
            result.Meter("ram","Оперативная память","GiB",(ram.Total-ram.Available)/1073741824d,ram.Total/1073741824d);
    }
}

// NVML is optional. Resolve only published entry points from the system driver.
internal sealed class NvidiaCooling : IDisposable
{
    private const int NotSupported=3, NoPermission=4;
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr LoadLibraryEx(string path,IntPtr file,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true)] private static extern IntPtr GetProcAddress(IntPtr lib,string name);
    [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr lib);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NoArgs();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Count(out uint n);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Handle(uint i,out IntPtr d);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int TextValue(IntPtr d,System.Text.StringBuilder s,uint n);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Value(IntPtr d,out uint n);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Indexed(IntPtr d,uint i,out uint n);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Range(IntPtr d,out uint lo,out uint hi);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Speed(IntPtr d,ref DriverFanSpeed n);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Pci(IntPtr d,ref PciInfo data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Memory(IntPtr d,out MemoryInfo n);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Util(IntPtr d,out Usage n);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Write(IntPtr d,uint i,uint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Reset(IntPtr d,uint i);
    [StructLayout(LayoutKind.Sequential)] private struct DriverFanSpeed { public uint Version,Fan,Rpm; }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Ansi)]
    private struct PciInfo
    {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=16)] internal string LegacyAddress;
        internal uint Domain,Bus,Device,Id,Subsystem;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] internal string Address;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MemoryInfo { public ulong Total,Free,Used; }
    [StructLayout(LayoutKind.Sequential)] private struct Usage { public uint Gpu,Memory; }
    private IntPtr library;
    private NoArgs shutdown;
    private Count count; private Handle handle; private TextValue name,uuid;
    private Value fanCount,power,legacyDuty; private Indexed temperature,policy,duty,target; private Range range;
    private Speed speed; private Pci pci; private Memory memory; private Util usage; private Write set; private Reset reset;
    private NvidiaTachometers tachometers;
    private sealed class Fan { internal IntPtr Gpu; internal uint Index; internal string GpuId; }
    private readonly Dictionary<string,Fan> fanHandles=new Dictionary<string,Fan>();
    private readonly HashSet<string> deniedGpus=new HashSet<string>();
    private readonly HashSet<string> unsupportedControls=new HashSet<string>();
    private T Function<T>(string export) where T:class
    {
        IntPtr ptr=GetProcAddress(library,"nvml"+export);
        return ptr==IntPtr.Zero?null:Marshal.GetDelegateForFunctionPointer(ptr,typeof(T)) as T;
    }
    internal NvidiaCooling()
    {
        library=LoadLibraryEx(System.IO.Path.Combine(Environment.SystemDirectory,"nvml.dll"),IntPtr.Zero,0x800);
        if(library==IntPtr.Zero)return;
        var init=Function<NoArgs>("Init_v2");
        if(init==null || init()!=0)return;
        shutdown=Function<NoArgs>("Shutdown"); count=Function<Count>("DeviceGetCount_v2"); handle=Function<Handle>("DeviceGetHandleByIndex_v2");
        name=Function<TextValue>("DeviceGetName"); uuid=Function<TextValue>("DeviceGetUUID");
        temperature=Function<Indexed>("DeviceGetTemperature"); usage=Function<Util>("DeviceGetUtilizationRates"); memory=Function<Memory>("DeviceGetMemoryInfo");power=Function<Value>("DeviceGetPowerUsage");
        fanCount=Function<Value>("DeviceGetNumFans"); duty=Function<Indexed>("DeviceGetFanSpeed_v2");legacyDuty=Function<Value>("DeviceGetFanSpeed");
        speed=Function<Speed>("DeviceGetFanSpeedRPM");range=Function<Range>("DeviceGetMinMaxFanSpeed");policy=Function<Indexed>("DeviceGetFanControlPolicy_v2");
        pci=Function<Pci>("DeviceGetPciInfo_v3");
        tachometers=new NvidiaTachometers();
        target=Function<Indexed>("DeviceGetTargetFanSpeed");
        set=Function<Write>("DeviceSetFanSpeed_v2");reset=Function<Reset>("DeviceSetDefaultFanSpeed_v2");
    }
    private static string GetText(TextValue fun,IntPtr d)
    {
        var sb=new System.Text.StringBuilder(128);return fun!=null && fun(d,sb,128)==0 ? sb.ToString():null;
    }
    internal void Read(ThermalFrame frame)
    {
        uint n;
        if(count==null || handle==null || count(out n)!=0)return;
        if(tachometers!=null)tachometers.Discover();
        for(uint index=0;index<Math.Min(n,32u);index++)
        {
            IntPtr gpu;if(handle(index,out gpu)!=0)continue;
            string key=GetText(uuid,gpu), label=GetText(name,gpu)??"GPU";string id=key??("display-"+index);
            string prefix=n==1?"GPU":label;uint val;
            int? temp=temperature!=null && temperature(gpu,0,out val)==0 && val<150?(int?)val:null;
            if(temp.HasValue)frame.Meter(id+"/temp",n==1?"Температура GPU":prefix+" · °C","°C",temp.Value);
            Usage utilization; if(usage!=null && usage(gpu,out utilization)==0)frame.Meter(id+"/load",n==1?"Загрузка GPU":prefix+" · %","%",utilization.Gpu,100);
            MemoryInfo vram;if(memory!=null && memory(gpu,out vram)==0 && vram.Total>0)frame.Meter(id+"/vram",n==1?"Видеопамять":label+" VRAM","GiB",vram.Used/1073741824d,vram.Total/1073741824d);
            if(power!=null && power(gpu,out val)==0)frame.Meter(id+"/power",n==1?"Мощность GPU":prefix+" · W","W",val/1000d);
            uint fans;
            if(fanCount==null || fanCount(gpu,out fans)!=0 || fans>32)
            {
                if(legacyDuty!=null && legacyDuty(gpu,out val)==0)frame.Meter(id+"/duty",label+" PWM","%",val,100);
                continue;
            }
            uint lo=0,hi=0; bool bands=range!=null && range(gpu,out lo,out hi)==0 && lo<=hi && hi<=100;
            var address=new PciInfo();
            int?[] measured=tachometers!=null && pci!=null && pci(gpu,ref address)==0 && address.Domain==0
                ?tachometers.Read(address.Bus,address.Device,address.Id,address.Subsystem,(int)fans):new int?[fans];
            long timestamp=Stopwatch.GetTimestamp();
            for(uint i=0;i<fans;i++)
            {
                var reported=new DriverFanSpeed{Version=0x0100000C,Fan=i};
                string fid=id+"/"+i; uint p=2;
                bool known=policy!=null && policy(gpu,i,out p)==0 && p<=1;
                var reading=new FanReading {Id=fid,Name="GPU "+(i+1),Device=label,DeviceId=key,ChannelCount=(int)fans,Group=n==1?"Graphics":null,Temperature=temp,
                    Rpm=measured[i],RpmSource=measured[i].HasValue?"NVAPI":null,SampledAt=timestamp,
                    DriverRpm=speed!=null && speed(gpu,ref reported)==0 && reported.Rpm<60000?(int?)reported.Rpm:null,
                    Duty=duty!=null && duty(gpu,i,out val)==0 && val<=100?(int?)val:null,
                    Target=target!=null && target(gpu,i,out val)==0 && val<=100?(int?)val:null,
                    Min=bands?(int?)lo:null,Max=bands?(int?)hi:null,Mode=known?(p==0?"auto":"external"):"read"};
                reading.Adjustable=key!=null && known && bands && temp.HasValue && set!=null && reset!=null && reading.Rpm.HasValue;
                frame.Fans.Add(reading);
                if(key!=null)fanHandles[fid]=new Fan {Gpu=gpu,Index=i,GpuId=key};
            }
        }
    }
    internal bool Set(string id,int value)
    {
        Fan f;
        if(!fanHandles.TryGetValue(id,out f) || GetText(uuid,f.Gpu)!=f.GpuId)return false;
        int result=value<0?(reset==null?NotSupported:reset(f.Gpu,f.Index)):
            (set==null?NotSupported:set(f.Gpu,f.Index,(uint)value));
        if(value>=0 && result==NoPermission)deniedGpus.Add(f.GpuId);
        if(value>=0 && result==NotSupported)unsupportedControls.Add(id);
        return result==0;
    }
    internal void MarkUnavailable(ThermalFrame frame)
    {
        foreach(var reading in frame.Fans)
        {
            Fan fan;
            if(!fanHandles.TryGetValue(reading.Id,out fan))continue;
            if(deniedGpus.Contains(fan.GpuId))
            {
                reading.AccessRequired=true;
                reading.ControlProblem="Драйвер требует права для регулировки. Обороты доступны.";
            }
            else if(unsupportedControls.Contains(reading.Id))reading.ControlProblem="Драйвер разрешает только чтение этого канала.";
            if(reading.ControlProblem!=null)reading.Adjustable=false;
        }
    }
    public void Dispose(){if(tachometers!=null)tachometers.Dispose();if(shutdown!=null)shutdown();if(library!=IntPtr.Zero)FreeLibrary(library);library=IntPtr.Zero;}
}
