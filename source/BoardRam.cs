// SPDX-License-Identifier: GPL-2.0-or-later
// ENE, ASUS Aura and PawnIO transactions derived from OpenRGB. See SOURCES.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;

internal static class BoardRam
{
    private const string PawnHash="C6E7C2F54643EF9CB51B9A3EC7B0EFC9E204803C206F33014E39F281546EA9B4";
    private const string ModuleHash="A0F7D066E7EFDA28C0E754C1F52DBD8DC280D388BA8575B514A80CB67490530C";
    private const string HidHash="263A662B014A7082871BB3E46F4D3C4790D7ED253768DCD585264FD598892DFB";
    private static readonly string[] LightingServices={"OpenRGB","MSI_Case_Service","MSI_Center_Service"};
    [DllImport("PawnIOLib.dll",CallingConvention=CallingConvention.StdCall)] private static extern int pawnio_open(out IntPtr handle);
    [DllImport("PawnIOLib.dll",CallingConvention=CallingConvention.StdCall)] private static extern int pawnio_load(IntPtr handle,byte[] blob,UIntPtr size);
    [DllImport("PawnIOLib.dll",CallingConvention=CallingConvention.StdCall,CharSet=CharSet.Ansi)] private static extern int pawnio_execute(IntPtr handle,string name,ulong[] input,UIntPtr inputCount,[Out] ulong[] output,UIntPtr outputCount,out UIntPtr returned);
    [DllImport("PawnIOLib.dll",CallingConvention=CallingConvention.StdCall)] private static extern int pawnio_close(IntPtr handle);
    [DllImport("hidapi-hotplug.dll",CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Ansi)] private static extern IntPtr hid_open_path(string path);
    [DllImport("hidapi-hotplug.dll",CallingConvention=CallingConvention.Cdecl)] private static extern void hid_close(IntPtr handle);
    [DllImport("hidapi-hotplug.dll",CallingConvention=CallingConvention.Cdecl)] private static extern int hid_write(IntPtr handle,byte[] packet,UIntPtr length);
    [DllImport("hidapi-hotplug.dll",CallingConvention=CallingConvention.Cdecl)] private static extern int hid_read_timeout(IntPtr handle,[Out] byte[] packet,UIntPtr length,int timeout);

    internal static void RequireAdmin()
    {
        using(WindowsIdentity identity=WindowsIdentity.GetCurrent())
            if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException("Administrator rights required for RAM and service cleanup. No UAC prompt was opened and no all-device writes were performed.");
    }
    internal static bool CanOpenLightingDriver()
    {
        NativeAssets.Library("PawnIOLib.dll", PawnHash);
        IntPtr handle;
        int status = pawnio_open(out handle);
        if (status == unchecked((int)0x80070005)) return false;
        HResult(status, Ui.T("Открытие драйвера памяти"));
        HResult(pawnio_close(handle), Ui.T("Закрытие драйвера памяти"));
        return true;
    }
    internal static void GuardBoard()
    {
        using(ManagementObjectSearcher query=new ManagementObjectSearcher("SELECT Manufacturer,Product FROM Win32_BaseBoard"))
        using(ManagementObjectCollection rows=query.Get())
        {
            int matches=0;
            foreach(ManagementObject row in rows)
                if(Convert.ToString(row["Manufacturer"]).IndexOf("ASUSTeK",StringComparison.OrdinalIgnoreCase)>=0 && Convert.ToString(row["Product"])=="PRIME Z790-A WIFI") matches++;
            if(matches!=1) throw new InvalidOperationException("Expected ASUS PRIME Z790-A WIFI; refusing board/RAM commands");
        }
    }
    internal static void Preflight()
    {
        GuardBoard();NativeAssets.Library("PawnIOLib.dll",PawnHash);
        NativeAssets.Embedded("SmbusI801.bin",ModuleHash);NativeAssets.Library("hidapi-hotplug.dll",HidHash);
    }
    private static void HResult(int status,string operation)
    { if(status<0) throw new InvalidOperationException(operation+": HRESULT 0x"+status.ToString("X8")); }
    private static ulong[] Execute(IntPtr handle,string name,ulong[] input,int outputCount)
    {
        ulong[] output=new ulong[outputCount]; UIntPtr returned;
        HResult(pawnio_execute(handle,name,input,(UIntPtr)input.Length,output,(UIntPtr)output.Length,out returned),name);
        if(returned.ToUInt64()!=(ulong)outputCount) throw new IOException("Unexpected PawnIO output length for "+name);
        return output;
    }
    private static byte Transfer(IntPtr handle,byte address,bool read,byte command,int size,ushort value)
    {
        ulong[] input=new ulong[9]; input[0]=address; input[1]=read?1UL:0UL; input[2]=command; input[3]=(ulong)size; input[4]=value;
        return (byte)Execute(handle,"ioctl_smbus_xfer",input,5)[0];
    }
    private static ushort RegisterAddress(ushort address)
    { return (ushort)((address<<8)|(address>>8)); }
    private static byte EneRead(IntPtr h,byte device,ushort register)
    { Transfer(h,device,false,0,3,RegisterAddress(register)); return Transfer(h,device,true,0x81,2,0); }
    private static void EneWrite(IntPtr h,byte device,ushort register,byte value)
    { Transfer(h,device,false,0,3,RegisterAddress(register)); Transfer(h,device,false,1,2,value); }
    internal static int Ram(bool apply,bool persist, LightStyle[] chosen = null)
    {
        GuardBoard();
        NativeAssets.Library("PawnIOLib.dll",PawnHash);
        byte[] module=NativeAssets.Embedded("SmbusI801.bin",ModuleHash);
        using(Mutex mutex=new Mutex(false,"Global\\Access_SMBUS.HTP.Method"))
        {
            bool locked=false; IntPtr handle=IntPtr.Zero;
            try
            {
                try { locked=mutex.WaitOne(2000); } catch(AbandonedMutexException) { locked=true; }
                if(!locked) throw new System.TimeoutException("SMBus busy; no RAM commands sent");
                HResult(pawnio_open(out handle),"Open PawnIO");
                HResult(pawnio_load(handle,module,(UIntPtr)module.Length),"Load signed I801 module");
                ulong[] identity=Execute(handle,"ioctl_identity",new ulong[]{0},3);
                if((identity[2]&0xFFFF)!=0x8086 || Encoding.ASCII.GetString(BitConverter.GetBytes(identity[0])).TrimEnd('\0')!="i801")
                    throw new InvalidOperationException("Unexpected SMBus identity");
                byte[] devices={0x71,0x73};
                // Validate both exact ENE controllers before changing either of them.
                int[] counts = new int[devices.Length];
                for (int index = 0; index < devices.Length; index++)
                {
                    byte device = devices[index];
                    byte[] name=new byte[15];
                    for(int i=0;i<name.Length;i++) name[i]=EneRead(handle,device,(ushort)(0x1000+i));
                    string version=Encoding.ASCII.GetString(name).TrimEnd('\0');
                    if(version!="AUDA0-E6K5-0101") throw new InvalidOperationException("Unexpected ENE DRAM identity at "+device.ToString("X2")+": "+version);
                    Console.WriteLine("RAM 0x"+device.ToString("X2")+": "+version+", mode "+EneRead(handle,device,0x8021));
                    if (chosen != null && chosen[index] != null)
                    {
                        counts[index] = EneRead(handle, device, 0x1C02);
                        StudioProtocol.Ram(chosen[index], counts[index]); // Preflight both before starting either write.
                    }
                }
                if(!apply) return 0;
                for (int index = 0; index < devices.Length; index++)
                {
                    byte device = devices[index];
                    LightStyle style = chosen == null ? StudioScene.Preset(3)[RigZone.Ram1] : chosen[index];
                    if (style == null) continue;
                    foreach (var entry in StudioProtocol.Ram(style, chosen == null ? 1 : counts[index]))
                        EneWrite(handle, device, entry.Key, entry.Value);
                    if (EneRead(handle,device,0x8020)!=0 || EneRead(handle,device,0x8021)!=StudioProtocol.AuraMode(style.Mode))
                        throw new IOException("ENE mode readback failed at " + device.ToString("X2") + "; save skipped");
                    if(persist) { EneWrite(handle,device,0x80A0,0xAA); Thread.Sleep(100); }
                    Console.WriteLine("RAM 0x"+device.ToString("X2")+": " + style.Mode + " verified"+(persist?", controller save sent":""));
                }
                return 0;
            }
            finally { if(handle!=IntPtr.Zero) pawnio_close(handle); if(locked) mutex.ReleaseMutex(); }
        }
    }
    internal static byte[] AsusPacket(byte command,byte channel,bool shutdown)
    {
        byte[] packet=new byte[65];packet[0]=0xEC;packet[1]=command;
        packet[2]=channel;packet[4]=shutdown?(byte)1:(byte)0;
        return packet;
    }
    private static void HidWrite(IntPtr handle,byte[] bytes)
    { if(hid_write(handle,bytes,(UIntPtr)bytes.Length)!=bytes.Length) throw new IOException(Ui.T("Контроллер не принял USB-пакет подсветки.")); }
    internal static T WithHid<T>(string path,Func<IntPtr,T> operation)
    {
        NativeAssets.Library("hidapi-hotplug.dll",HidHash);
        IntPtr handle=hid_open_path(path);if(handle==IntPtr.Zero) throw new IOException(Ui.T("Не удалось открыть USB-контроллер подсветки."));
        try { return operation(handle); } finally { hid_close(handle); }
    }
    internal static byte[] HidExchange(IntPtr handle,byte[] request,int timeout)
    {
        HidWrite(handle,request);
        byte[] response=new byte[65];int len=hid_read_timeout(handle,response,(UIntPtr)response.Length,timeout);
        if(len<=0) throw new IOException(Ui.T("USB-контроллер не ответил."));
        Array.Resize(ref response,len);return response;
    }
    internal static void HidSend(IntPtr handle,byte[] request) { HidWrite(handle,request); }
    internal static int Board(bool apply,bool persist, StudioScene scene = null, int mask = 0)
    {
        GuardBoard();NativeAssets.Library("hidapi-hotplug.dll",HidHash);
        List<string> paths=Blackout.MatchingPaths(new Guid("4d1e55b2-f16f-11cf-88cb-001111000030"),"VID_0B05&PID_19AF&MI_02");
        if(paths.Count!=1) throw new InvalidOperationException("Expected one exact ASUS Aura interface, found "+paths.Count);
        IntPtr handle=hid_open_path(paths[0]);
        if(handle==IntPtr.Zero) throw new IOException("ASUS Aura HID interface unavailable");
        try
        {
            byte[] request=AsusPacket(0x82,0,false),response=new byte[65];
            HidWrite(handle,request);
            int length=hid_read_timeout(handle,response,(UIntPtr)response.Length,1000);
            if(length<18 || response[1]!=2 || Encoding.ASCII.GetString(response,2,16).TrimEnd('\0')!="AULA3-AR32-0304")
                throw new InvalidOperationException("ASUS firmware reply differs from verified target; no effect commands sent");
            Console.WriteLine("ASUS firmware: AULA3-AR32-0304");
            if (scene != null || !apply)
            {
                byte[] config = new byte[65];
                HidWrite(handle, AsusPacket(0xB0, 0, false));
                int bytes = hid_read_timeout(handle, config, (UIntPtr)config.Length, 1000);
                if (bytes < 34 || config[1] != 0x30) throw new IOException("ASUS Aura configuration unavailable");
                int fixedLeds = config[4 + 0x1B], headers = config[4 + 2];
                Console.WriteLine("ASUS Aura: {0} fixed LEDs, {1} addressable headers.", fixedLeds, headers);
                if (!apply) return 0;
                var packets = new List<byte[]>();
                foreach (RigZone zone in Rig.Zones)
                    if (Rig.Part(zone) == DevicePart.Board && Rig.Includes(mask, zone))
                        packets.AddRange(StudioProtocol.Board(zone, scene[zone], fixedLeds, headers));
                if ((mask & (Rig.Bit(RigZone.Header1)|Rig.Bit(RigZone.Header2)|Rig.Bit(RigZone.Header3))) != 0)
                    HidWrite(handle, AsusPacket(0x52, 0x53, true));
                foreach (byte[] packet in packets) HidWrite(handle, packet);
                if (persist) HidWrite(handle, AsusPacket(0x3F,0x55,false));
                return 0;
            }
            for(byte channel=0;channel<4;channel++)
            {
                HidWrite(handle,AsusPacket(0x35,channel,false));
                HidWrite(handle,AsusPacket(0x35,channel,true));
            }
            if(persist) HidWrite(handle,AsusPacket(0x3F,0x55,false));
            Console.WriteLine("ASUS: four RGB/ARGB effect channels OFF, including shutdown effects"+(persist?"; commit sent":""));
            return 0;
        }
        finally { hid_close(handle); }
    }
    internal static void StopLightingServices()
    {
        RequireAdmin();
        foreach(string name in LightingServices)
        {
            if(!ServiceExists(name)) continue;
            using(ServiceController service=new ServiceController(name))
            {
                try { if(service.Status!=ServiceControllerStatus.Stopped) { service.Stop();service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(10)); } }
                catch(InvalidOperationException ex) { throw new InvalidOperationException("Cannot stop lighting service "+name,ex); }
            }
        }
    }
    internal static void DisableLightingServices()
    {
        RequireAdmin();
        foreach(string name in LightingServices)
        {
        if(!ServiceExists(name)) continue;
        using(ManagementObject service=new ManagementObject("Win32_Service.Name='"+name+"'"))
        {
            uint status=Convert.ToUInt32(service.InvokeMethod("ChangeStartMode",new object[]{"Disabled"}));
            if(status!=0) throw new IOException("Could not disable lighting service "+name+": "+status);
            service.Get();
            if(Convert.ToString(service["StartMode"])!="Disabled" || Convert.ToString(service["State"])!="Stopped")
                throw new IOException("Lighting service cleanup not confirmed: "+name);
            Console.WriteLine("Stopped and disabled: "+name);
        }
        }
    }
    private static bool ServiceExists(string name)
    {
        using(ServiceController service=new ServiceController(name))
        {
            try { ServiceControllerStatus status=service.Status; return true; }
            catch(InvalidOperationException ex)
            {
                System.ComponentModel.Win32Exception native=ex.InnerException as System.ComponentModel.Win32Exception;
                if(native!=null && native.NativeErrorCode==1060) return false;
                throw;
            }
        }
    }
    internal static void SelfTest()
    {
        if(RegisterAddress(0x8021)!=0x2180 || RegisterAddress(0x80A0)!=0xA080) throw new Exception("ENE register byte order mismatch");
        byte[] packet=AsusPacket(0x35,3,true);
        if(packet.Length!=65 || packet[0]!=0xEC || packet[1]!=0x35 || packet[2]!=3 || packet[4]!=1 || packet[5]!=0) throw new Exception("ASUS OFF packet mismatch");
    }
}
