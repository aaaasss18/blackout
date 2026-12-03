// SPDX-License-Identifier: GPL-2.0-or-later
// GPU I2C layout and RGB register meanings derived from OpenRGB (GPL-2.0-or-later).
// References and licensing are recorded in SOURCES.md before distribution.
// Hardware access and the original command-line interface.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;

internal static class Blackout
{
    internal const uint TargetDevice = 0x278210DE;
    internal const uint TargetSubsystem = 0xE1301462;

    [StructLayout(LayoutKind.Sequential)]
    internal struct I2cInfo
    {
        public uint Version, DisplayMask;
        public byte IsDdc, Address;
        public IntPtr Register;
        public uint RegisterSize;
        public IntPtr Data;
        public uint Size, Speed, SpeedKhz;
        public byte Port;
        public uint PortSet;
    }

    [DllImport("nvapi64.dll", CallingConvention=CallingConvention.Cdecl, EntryPoint="nvapi_QueryInterface")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr Query(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int NoArgs();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int EnumGpus([Out] IntPtr[] handles, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int PciInfo(IntPtr handle, out uint device, out uint subsystem, out uint revision, out uint ext);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int GpuLocation(IntPtr handle,out uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int I2cTransfer(IntPtr handle, ref I2cInfo info, ref uint unknown);

    private static T Get<T>(uint id) where T : class
    {
        var function=FindNvApi<T>(id);
        if(function==null)throw new InvalidOperationException("NVIDIA interface unavailable: " + id.ToString("X8"));
        return function;
    }
    internal static T FindNvApi<T>(uint id) where T : class
    {
        IntPtr address=Query(id);
        return address==IntPtr.Zero?null:Marshal.GetDelegateForFunctionPointer(address,typeof(T)) as T;
    }
    private static void Check(int status, string operation)
    {
        if(status != 0) throw new InvalidOperationException(operation + ": NVIDIA status " + status);
    }
    internal static bool IsTarget(uint device, uint subsystem)
    {
        return device == TargetDevice && subsystem == TargetSubsystem;
    }
    private static byte RegisterTransfer(IntPtr handle, I2cTransfer transfer, byte register, byte value)
    {
        IntPtr registerBuffer=Marshal.AllocHGlobal(1), dataBuffer=Marshal.AllocHGlobal(1);
        try
        {
            Marshal.WriteByte(registerBuffer, register);
            Marshal.WriteByte(dataBuffer, value);
            I2cInfo info=new I2cInfo();
            info.Version=(uint)Marshal.SizeOf(typeof(I2cInfo)) | (3u << 16);
            info.Address=0xD0; // Exact MSI ITE9 RGB address 0x68 on internal GPU port 1.
            info.Register=registerBuffer; info.RegisterSize=1;
            info.Data=dataBuffer; info.Size=1; info.Speed=0xFFFF;
            info.SpeedKhz=6; // MSI NDA_GetI2C/SetI2C use NVAPI 400 kHz and flag 1.
            info.Port=1; info.PortSet=1;
            uint unknown=1;
            Check(transfer(handle, ref info, ref unknown), "RGB register " + register.ToString("X2"));
            return Marshal.ReadByte(dataBuffer);
        }
        finally { Marshal.FreeHGlobal(registerBuffer); Marshal.FreeHGlobal(dataBuffer); }
    }
    private static byte ReadRegister(IntPtr h, I2cTransfer read, byte reg)
    { return RegisterTransfer(h,read,reg,0); }
    private static byte[] TransferBlock(IntPtr handle,I2cTransfer transfer,byte register,byte[] bytes)
    {
        int length = bytes.Length;
        IntPtr reg=Marshal.AllocHGlobal(1),data=Marshal.AllocHGlobal(length);
        try
        {
            Marshal.WriteByte(reg,register);
            Marshal.Copy(bytes,0,data,length);
            I2cInfo info=new I2cInfo();
            info.Version=(uint)Marshal.SizeOf(typeof(I2cInfo))|(3u<<16);
            info.Address=0xD0; info.Register=reg; info.RegisterSize=1;
            info.Data=data; info.Size=(uint)length; info.Speed=0xFFFF; info.SpeedKhz=6; info.Port=1; info.PortSet=1;
            uint flag=1; Check(transfer(handle,ref info,ref flag),"MSI RGB " + register.ToString("X2"));
            byte[] result=new byte[length]; Marshal.Copy(data,result,0,length); return result;
        }
        finally { Marshal.FreeHGlobal(reg); Marshal.FreeHGlobal(data); }
    }
    private static void WriteRegister(IntPtr h, I2cTransfer write, byte reg, byte value)
    { RegisterTransfer(h,write,reg,value); Thread.Sleep(20); }

    internal static bool ProbeGpu(bool apply, bool persist, LightStyle studio = null,List<ExternalDevice> collect=null,ExternalDevice selected=null)
    {
        NoArgs init=Get<NoArgs>(0x0150E828), unload=Get<NoArgs>(0xD22BDD7E);
        Check(init(),"NVIDIA initialize");
        try
        {
            EnumGpus enumerate=Get<EnumGpus>(0xE5AC921F);
            PciInfo pci=Get<PciInfo>(0x2DDFB66E);
            I2cTransfer read=Get<I2cTransfer>(0x4D7B0709);
            IntPtr[] handles=new IntPtr[64]; int count;
            Check(enumerate(handles,out count),"GPU enumeration");
            if(count < 0 || count > handles.Length) throw new InvalidOperationException("Invalid NVIDIA GPU count");
            bool found=false;
            for(int i=0;i<count;i++)
            {
                uint device,subsystem,revision,ext;
                Check(pci(handles[i],out device,out subsystem,out revision,out ext),"PCI identity");
                Console.WriteLine("GPU " + i + ": " + device.ToString("X8") + " / " + subsystem.ToString("X8"));
                bool exact=IsTarget(device,subsystem);
                bool extra=!exact && (collect!=null || selected!=null);
                string model=extra?MsiModels.Name(device,subsystem):null;
                if((!exact && model==null) || (exact && selected!=null)) continue;
                string key=null,location=null;
                if(extra)
                {
                    uint bus,slot;
                    if(Get<GpuLocation>(0x1BE0B8E5)(handles[i],out bus)!=0 || Get<GpuLocation>(0x2A0A350F)(handles[i],out slot)!=0) continue;
                    location=String.Format("{0:X8}/{1:X8}/{2:X2}/{3:X2}",device,subsystem,bus,slot);
                    key=ExternalDevice.Key("pci",location);
                    if(selected!=null && selected.Id!=key) continue;
                }
                byte[] firmware=TransferBlock(handles[i],read,0xEC,new byte[4]);
                byte[] chip=TransferBlock(handles[i],read,0xED,new byte[2]);
                Console.WriteLine("  MSI RGB firmware: "+BitConverter.ToString(firmware)+"; chip: "+BitConverter.ToString(chip));
                string version=BitConverter.ToString(firmware);
                if(extra)
                {
                    if(BitConverter.ToString(chip)!="82-32" || firmware[0]!=0x51) continue;
                    if(collect!=null)
                    {
                        collect.Add(new ExternalDevice { Id=key,Address=location,Name=model,Provider="MSI ITE9",TypeName=version,Position=RigZone.Gpu });
                        continue;
                    }
                    if(selected.TypeName!=version) throw new IOException(Ui.T("Версия контроллера MSI изменилась. Обнови устройства."));
                }
                else if(version!="51-00-00-19" || BitConverter.ToString(chip)!="82-32")
                    throw new InvalidOperationException("MSI RGB identity differs from verified target");
                found=true;
                if(!apply) continue;
                // Verified ITE9 OFF and all-zone-disable operations. Ordinary mode
                // registers do not provide useful state readback on this controller.
                I2cTransfer write=Get<I2cTransfer>(0x283AC65A);
                LightStyle target = studio ?? StudioScene.Preset(3)[RigZone.Gpu];
                foreach (StudioProtocol.GpuCommand command in StudioProtocol.Gpu(target))
                {
                    if(extra && command.Register==0x2D) continue; // The additional zone mask belongs to the confirmed Gaming Slim revision.
                    if (command.Data.Length == 1) WriteRegister(handles[i],write,command.Register,command.Data[0]);
                    else
                    {
                        TransferBlock(handles[i],write,command.Register,command.Data);
                        Thread.Sleep(20);
                    }
                }
                Console.WriteLine("  GPU RGB: " + target.Mode + ", commands accepted by NVIDIA.");
                if(persist)
                {
                    Thread.Sleep(1000); // Same settling interval used by MSI before commit.
                    WriteRegister(handles[i],write,0x3F,0x00);
                    Console.WriteLine("  Controller-save command accepted.");
                }
            }
            return found;
        }
        finally { unload(); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct DeviceInterface
    { public uint Size; public Guid ClassGuid; public uint Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential,Pack=1)] private struct InterfaceDescriptor
    { public byte Length,Type,Number,Alternate,Endpoints,Class,SubClass,Protocol,Index; }
    [StructLayout(LayoutKind.Sequential)] private struct PipeInfo
    { public int Type; public byte Id; public ushort MaxPacket; public byte Interval; }
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern IntPtr SetupDiGetClassDevs(ref Guid guid,IntPtr enumerator,IntPtr parent,uint flags);
    [DllImport("setupapi.dll",SetLastError=true)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set,IntPtr device,ref Guid guid,uint index,ref DeviceInterface data);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set,ref DeviceInterface data,IntPtr detail,uint size,out uint needed,IntPtr device);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern IntPtr CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("winusb.dll",SetLastError=true)] private static extern bool WinUsb_Initialize(IntPtr file,out IntPtr usb);
    [DllImport("winusb.dll")] private static extern bool WinUsb_Free(IntPtr usb);
    [DllImport("winusb.dll",SetLastError=true)] private static extern bool WinUsb_QueryInterfaceSettings(IntPtr usb,byte alternate,out InterfaceDescriptor descriptor);
    [DllImport("winusb.dll",SetLastError=true)] private static extern bool WinUsb_QueryPipe(IntPtr usb,byte alternate,byte index,out PipeInfo info);
    [DllImport("winusb.dll",SetLastError=true)] private static extern bool WinUsb_WritePipe(IntPtr usb,byte pipe,byte[] data,uint length,out uint transferred,IntPtr overlapped);
    [DllImport("winusb.dll",SetLastError=true)] private static extern bool WinUsb_SetPipePolicy(IntPtr usb,byte pipe,uint policy,uint length,ref uint value);

    // P22 1.0.8 frame: 40-byte prefix, then JPEG. The vendor calls prepend,
    // so its byte-building sequence appears in reverse order on the wire.
    // Brightness zero is the same display-only operation as its Screen Off switch.
    // No pump/fan commands, firmware flashing or flash-memory commands are used.
    private static ushort Crc16(byte[] bytes)
    {
        ushort crc=0xFFFF;
        foreach(byte b in bytes)
        {
            crc^=b;
            for(int bit=0;bit<8;bit++) crc=(ushort)(((crc&1)!=0)?(crc>>1)^0xA001:crc>>1);
        }
        return crc;
    }
    private static byte[] P22BlackFrame()
    {
        byte[] jpeg;
        using(Bitmap bitmap=new Bitmap(540,540,PixelFormat.Format24bppRgb))
        using(Graphics graphics=Graphics.FromImage(bitmap))
        using(MemoryStream stream=new MemoryStream())
        {
            graphics.Clear(Color.Black);
            bitmap.Save(stream,ImageFormat.Jpeg);
            jpeg=stream.ToArray();
        }
        return P22Frame(jpeg, 0);
    }

    internal static byte[] P22Frame(byte[] jpeg, int brightness)
    {
        if (brightness < 0 || brightness > 100) throw new ArgumentOutOfRangeException("brightness");
        byte[] packet=new byte[jpeg.Length+40];
        Buffer.BlockCopy(jpeg,0,packet,40,jpeg.Length);
        byte[] bigEndianLength={ (byte)(jpeg.Length>>24),(byte)(jpeg.Length>>16),(byte)(jpeg.Length>>8),(byte)jpeg.Length };
        ushort crc=Crc16(bigEndianLength);
        packet[0]=0x5A;packet[1]=0xA5;
        Buffer.BlockCopy(bigEndianLength,0,packet,2,4);
        packet[6]=(byte)(crc>>8);packet[7]=(byte)crc;
        packet[8] = (byte)brightness;
        // Rotation, display type and reserved bytes remain zero.
        return packet;
    }
    internal static int OffP22()
    {
        SendP22Frame(P22BlackFrame());
        return 0;
    }

    internal static void SendP22Image(byte[] jpeg, int brightness)
    {
        SendP22Frame(P22Frame(jpeg, brightness));
    }

    private static void SendP22Frame(byte[] packet)
    {
        List<string> paths=P22Paths();
        if(paths.Count!=1) throw new InvalidOperationException("Expected exactly one P22 interface, found "+paths.Count);
        IntPtr file=CreateFile(paths[0],0xC0000000,3,IntPtr.Zero,3,0x40000000,IntPtr.Zero);
        if(file==new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error(),"Open P22 display");
        IntPtr usb=IntPtr.Zero;
        try
        {
            if(!WinUsb_Initialize(file,out usb)) throw new Win32Exception(Marshal.GetLastWin32Error(),"Initialize P22 display");
            InterfaceDescriptor descriptor;
            if(!WinUsb_QueryInterfaceSettings(usb,0,out descriptor) || descriptor.Number!=0 || descriptor.Endpoints!=2)
                throw new InvalidOperationException("Unexpected P22 USB interface");
            bool input=false,output=false;
            for(byte i=0;i<descriptor.Endpoints;i++)
            {
                PipeInfo pipe;
                if(!WinUsb_QueryPipe(usb,0,i,out pipe)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if(pipe.Type==2 && pipe.MaxPacket==512 && pipe.Id==0x81) input=true;
                if(pipe.Type==2 && pipe.MaxPacket==512 && pipe.Id==0x02) output=true;
            }
            if(!input || !output) throw new InvalidOperationException("Unexpected P22 endpoints; no display command sent");
            uint timeout=2000;
            if(!WinUsb_SetPipePolicy(usb,0x02,3,4,ref timeout)) throw new Win32Exception(Marshal.GetLastWin32Error(),"Set bounded USB timeout");
            uint written;
            if(!WinUsb_WritePipe(usb,0x02,packet,(uint)packet.Length,out written,IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error(),"Send P22 display-off frame");
            if(written!=packet.Length) throw new IOException("Incomplete P22 display frame transfer");
            Console.WriteLine("P22: 540x540 JPEG and brightness " + packet[8] + " transferred (" + written + " bytes).");
        }
        finally { if(usb!=IntPtr.Zero) WinUsb_Free(usb); CloseHandle(file); }
    }

    internal static List<string> MatchingPaths(Guid guid,string match)
    {
        IntPtr set=SetupDiGetClassDevs(ref guid,IntPtr.Zero,IntPtr.Zero,0x12);
        if(set==new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        List<string> paths=new List<string>();
        try
        {
            for(uint index=0;;index++)
            {
                DeviceInterface info=new DeviceInterface(); info.Size=(uint)Marshal.SizeOf(typeof(DeviceInterface));
                if(!SetupDiEnumDeviceInterfaces(set,IntPtr.Zero,ref guid,index,ref info))
                {
                    int err=Marshal.GetLastWin32Error();
                    if(err==259) break;
                    throw new Win32Exception(err,"USB interface enumeration");
                }
                uint needed;
                SetupDiGetDeviceInterfaceDetail(set,ref info,IntPtr.Zero,0,out needed,IntPtr.Zero);
                if(needed<8 || needed>65536) throw new InvalidOperationException("Invalid USB interface detail size");
                IntPtr detail=Marshal.AllocHGlobal((int)needed);
                try
                {
                    Marshal.WriteInt32(detail,IntPtr.Size==8?8:6);
                    if(!SetupDiGetDeviceInterfaceDetail(set,ref info,detail,needed,out needed,IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    string path=Marshal.PtrToStringUni(IntPtr.Add(detail,4));
                    string upper=path.ToUpperInvariant();
                    if(upper.Contains(match.ToUpperInvariant())) paths.Add(path);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return paths;
    }
    internal static List<string> P22Paths()
    { return MatchingPaths(new Guid("88bae032-5a81-49f0-bc3d-a4ff138216d6"),"VID_0DB0&PID_037F"); }
    internal static bool ProbeP22()
    {
        List<string> paths=P22Paths();
        Console.WriteLine("P22 matching WinUSB interfaces: " + paths.Count);
        if (paths.Count != 1) return false;
        foreach(string path in paths)
        {
            IntPtr file=CreateFile(path,0xC0000000,3,IntPtr.Zero,3,0x40000000,IntPtr.Zero);
            if(file==new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error(),"Open P22 display");
            IntPtr usb=IntPtr.Zero;
            try
            {
                if(!WinUsb_Initialize(file,out usb)) throw new Win32Exception(Marshal.GetLastWin32Error(),"Initialize P22 display");
                InterfaceDescriptor descriptor;
                if(!WinUsb_QueryInterfaceSettings(usb,0,out descriptor)) throw new Win32Exception(Marshal.GetLastWin32Error());
                Console.WriteLine("  Interface " + descriptor.Number + ", endpoints " + descriptor.Endpoints);
                bool input = false, output = false;
                for(byte i=0;i<descriptor.Endpoints;i++)
                {
                    PipeInfo pipe;
                    if(!WinUsb_QueryPipe(usb,0,i,out pipe)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    Console.WriteLine("  Endpoint 0x" + pipe.Id.ToString("X2") + ", type " + pipe.Type + ", packet " + pipe.MaxPacket);
                    if (pipe.Type == 2 && pipe.MaxPacket == 512 && pipe.Id == 0x81) input = true;
                    if (pipe.Type == 2 && pipe.MaxPacket == 512 && pipe.Id == 0x02) output = true;
                }
                if (descriptor.Number != 0 || descriptor.Endpoints != 2 || !input || !output)
                    throw new InvalidOperationException("Unexpected P22 USB interface");
            }
            finally { if(usb!=IntPtr.Zero) WinUsb_Free(usb); CloseHandle(file); }
        }
        Console.WriteLine("  Probe only: no display commands sent.");
        return paths.Count>0;
    }
    private static int SelfTest()
    {
        if(IntPtr.Size!=8 || Marshal.SizeOf(typeof(I2cInfo))!=64) throw new Exception("NVIDIA ABI size mismatch");
        if(!IsTarget(TargetDevice,TargetSubsystem)) throw new Exception("Target allowlist rejected target");
        if(IsTarget(TargetDevice,0xE1321462) || IsTarget(0x270510DE,TargetSubsystem)) throw new Exception("Target allowlist accepted different GPU");
        if(Marshal.OffsetOf(typeof(I2cInfo),"Data").ToInt32()!=32 || Marshal.OffsetOf(typeof(I2cInfo),"PortSet").ToInt32()!=56) throw new Exception("NVIDIA ABI offsets mismatch");
        if(Crc16(Encoding.ASCII.GetBytes("123456789"))!=0x4B37) throw new Exception("MODBUS CRC reference mismatch");
        byte[] packet=P22BlackFrame(); int jpegLength=packet.Length-40;
        if(packet[40]!=0xFF || packet[41]!=0xD8 || packet[packet.Length-2]!=0xFF || packet[packet.Length-1]!=0xD9) throw new Exception("Invalid JPEG boundaries");
        int headerLength=(packet[2]<<24)|(packet[3]<<16)|(packet[4]<<8)|packet[5];
        if(packet[0]!=0x5A || packet[1]!=0xA5 || packet[8]!=0 || headerLength!=jpegLength) throw new Exception("P22 header mismatch");
        using(MemoryStream stream=new MemoryStream(packet,40,jpegLength))
        using(Bitmap decoded=new Bitmap(stream))
        { if(decoded.Width!=540 || decoded.Height!=540 || decoded.GetPixel(270,270).ToArgb()!=Color.Black.ToArgb()) throw new Exception("Black JPEG decode mismatch"); }
        BoardRam.SelfTest();
        StudioChecks.Run();
        Console.WriteLine("PASS: exact-device guard, NVIDIA ABI, reference CRC and decoded black 540x540 P22 packet. No hardware access.");
        return 0;
    }
    internal static int RunCommand(string[] args)
    {
        try
        {
            if(args.Length==1 && args[0]=="--self-test") return SelfTest();
            if(args.Length==1 && args[0]=="--off-p22") return OffP22();
            if(args.Length==1 && args[0]=="--probe-ram") return BoardRam.Ram(false,false);
            if (args.Length >= 1 && args[0] == "--off-ram")
            {
                if (args.Length > 2 || (args.Length == 2 && args[1] != "--persist")) return 64;
                return BoardRam.Ram(true, args.Length == 2);
            }
            if(args.Length==1 && args[0]=="--probe-board") return BoardRam.Board(false,false);
            if(args.Length>=1 && args[0]=="--off-board")
            {
                if(args.Length>2 || (args.Length==2 && args[1]!="--persist")) return 64;
                return BoardRam.Board(true,args.Length==2);
            }
            if(args.Length>=1 && args[0]=="--off-all")
            {
                bool save=false,cleanup=false;
                for(int i=1;i<args.Length;i++)
                {
                    if(args[i]=="--persist" && !save) save=true;
                    else if(args[i]=="--cleanup" && !cleanup) cleanup=true;
                    else throw new ArgumentException("Invalid or repeated option");
                }
                BoardRam.RequireAdmin(); // Never trigger UAC or perform partial writes without privileges.
                BoardRam.Preflight();
                if(cleanup) BoardRam.StopLightingServices();
                BoardRam.Ram(true,save);
                BoardRam.Board(true,save);
                if(!ProbeGpu(true,save)) throw new InvalidOperationException("Target GPU missing");
                OffP22();
                if(cleanup) BoardRam.DisableLightingServices();
                Console.WriteLine("All target commands completed. Reboot/power-loss persistence still requires verification.");
                return 0;
            }
            bool apply=args.Length>=1 && args[0]=="--off-gpu";
            bool persist=args.Length==2 && args[1]=="--persist";
            if(!(args.Length==0 || (args.Length==1 && (args[0]=="--probe" || apply)) || (apply && persist)))
            { Console.Error.WriteLine("Usage: Blackout --probe | --probe-board | --probe-ram | --off-p22 | --off-ram [--persist] | --off-board [--persist] | --off-gpu [--persist] | --off-all [--persist] [--cleanup] | --self-test"); return 64; }
            bool found=ProbeGpu(apply,persist);
            if(!apply) ProbeP22();
            if(!found) { Console.Error.WriteLine("Target GPU not found; no GPU changes made."); return 2; }
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine("ERROR: " + ex.Message); return 1; }
    }
}
