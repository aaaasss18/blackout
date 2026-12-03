// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Runtime.InteropServices;

internal sealed class NvidiaTachometers : IDisposable
{
    private const int MaxFans=32;
    // The read-only cooler status layout is also used by LibreHardwareMonitor.
    [StructLayout(LayoutKind.Sequential,Size=52)]
    internal struct Cooler
    {
        internal uint Index, Rpm, Minimum, Maximum, Level;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct CoolerStatus
    {
        internal uint Version, Count;
        private ulong reserved1,reserved2,reserved3,reserved4;
        [MarshalAs(UnmanagedType.ByValArray,SizeConst=MaxFans)]
        internal Cooler[] Items;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ReadCoolers(IntPtr gpu,ref CoolerStatus result);

    private Blackout.NoArgs unload;
    private Blackout.EnumGpus enumerate;
    private Blackout.GpuLocation busId,slotId,readTach;
    private Blackout.PciInfo identifiers;
    private ReadCoolers readCoolers;
    private readonly IntPtr[] handles=new IntPtr[64];
    private readonly Cooler[] items=new Cooler[MaxFans];
    private static readonly uint Version=(uint)Marshal.SizeOf(typeof(CoolerStatus))|0x10000u;
    private int gpuCount;

    internal NvidiaTachometers()
    {
        try
        {
            var init=Blackout.FindNvApi<Blackout.NoArgs>(0x0150E828);
            if(init==null || init()!=0)return;
            unload=Blackout.FindNvApi<Blackout.NoArgs>(0xD22BDD7E);
            enumerate=Blackout.FindNvApi<Blackout.EnumGpus>(0xE5AC921F);
            busId=Blackout.FindNvApi<Blackout.GpuLocation>(0x1BE0B8E5);
            slotId=Blackout.FindNvApi<Blackout.GpuLocation>(0x2A0A350F);
            identifiers=Blackout.FindNvApi<Blackout.PciInfo>(0x2DDFB66E);
            readTach=Blackout.FindNvApi<Blackout.GpuLocation>(0x5F608315);
            readCoolers=Blackout.FindNvApi<ReadCoolers>(0x35AED5E8);
        }
        catch(DllNotFoundException) { }
        catch(EntryPointNotFoundException) { }
        catch(BadImageFormatException) { }
    }
    internal void Discover()
    {
        if(enumerate==null || enumerate(handles,out gpuCount)!=0 || gpuCount<0 || gpuCount>handles.Length)gpuCount=0;
    }
    private IntPtr FindDevice(uint bus,uint slot,uint device,uint subsystem)
    {
        if(busId==null || slotId==null || identifiers==null)return IntPtr.Zero;
        IntPtr match=IntPtr.Zero;
        for(int i=0;i<gpuCount;i++)
        {
            var gpu=handles[i];uint b,s,d,sub,revision,extended;
            if(gpu==IntPtr.Zero || busId(gpu,out b)!=0 || b!=bus || slotId(gpu,out s)!=0 || s!=slot ||
                identifiers(gpu,out d,out sub,out revision,out extended)!=0 || d!=device || sub!=subsystem)continue;
            if(match!=IntPtr.Zero)return IntPtr.Zero;
            match=gpu;
        }
        return match;
    }
    internal int?[] Read(uint bus,uint slot,uint device,uint subsystem,int fans)
    {
        var readings=new int?[fans];
        IntPtr match=FindDevice(bus,slot,device,subsystem);
        if(match==IntPtr.Zero || fans==0)return readings;
        if(readCoolers!=null)
        {
            Array.Clear(items,0,items.Length);
            var result=new CoolerStatus{Version=Version,Items=items};
            if(readCoolers(match,ref result)==0 && result.Count==fans && MapCoolers(result.Items,readings))return readings;
        }
        uint rpm;
        // The public tachometer API reports one speed per GPU. It cannot identify a channel on a multi-fan board.
        if(fans==1 && readTach!=null && readTach(match,out rpm)==0 && rpm<60000)readings[0]=(int)rpm;
        return readings;
    }
    internal static bool MapCoolers(Cooler[] source,int?[] readings)
    {
        int count=readings.Length;
        if(count<1 || count>MaxFans || source==null || source.Length<count)return false;
        uint first=1;
        for(int i=0;i<count;i++)if(source[i].Index==0)first=0;
        uint seen=0;
        for(int i=0;i<count;i++)
        {
            uint index=source[i].Index-first;
            if(index>=count || (seen&(1u<<(int)index))!=0)return false;
            seen|=1u<<(int)index;
        }
        for(int i=0;i<count;i++)
            if(source[i].Rpm<60000)readings[source[i].Index-first]=(int)source[i].Rpm;
        return true;
    }
    public void Dispose(){if(unload!=null){unload();unload=null;}}
}
