// SPDX-License-Identifier: GPL-2.0-or-later
// Independent HID transport. Corsair command layout follows the liquidctl Commander Pro family.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

internal static class UsbLighting
{
    private static readonly Guid Hid=new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
    private static readonly string[] CorsairIds={"0C10","0C0B","0C1A","1D00"};
    private static readonly string[] CorsairNames={"Commander Pro","Lighting Node Pro","Lighting Node Core","Obsidian 1000D"};
    internal static List<ExternalDevice> List(bool skipPrime)
    {
        var devices=new List<ExternalDevice>();
        foreach(string path in Blackout.MatchingPaths(Hid,"VID_"))
        {
            string upper=path.ToUpperInvariant();
            int family=Array.FindIndex(CorsairIds,id=>upper.Contains("VID_1B1C&PID_"+id));
            bool aura=!skipPrime && upper.Contains("VID_0B05&PID_19AF&MI_02");
            if(!aura && family<0) continue;
            try
            {
                BoardRam.WithHid(path,handle=>
                {
                    if(aura)
                    {
                        int fixedLeds,headers;string version=ReadAura(handle,out fixedLeds,out headers);
                        if(fixedLeds>0) devices.Add(New(path,"ASUS Aura",Ui.T("ASUS Aura · плата"),version,-1,fixedLeds,headers,RigZone.Board));
                        for(int n=0;n<headers;n++) devices.Add(New(path,"ASUS Aura","ASUS Aura · ARGB "+(n+1),version,n,fixedLeds,headers,
                            n<3?(RigZone?)((int)RigZone.Header1+n):null));
                    }
                    else
                    {
                        string version=CorsairVersion(handle);
                        int channels=family==2?1:2;
                        for(int n=0;n<channels;n++) devices.Add(New(path,"Corsair USB",CorsairNames[family]+" · LED "+(n+1),version,n,0,channels,
                            (RigZone)((int)RigZone.Header1+n)));
                    }
                    return true;
                });
            }
            catch(Exception error) {Console.WriteLine("USB lighting: "+error.Message);
                devices.Add(new ExternalDevice {Id=Key(path,-1),Address=path,Name=family<0?Ui.T("ASUS · USB-контроллер"):CorsairNames[family],
                    Channel=-1,Provider=family<0?"ASUS Aura":"Corsair USB",Health=error is UnauthorizedAccessException?"busy":"unknown",Detail=error.Message});}
        }
        return devices;
    }
    private static ExternalDevice New(string path,string family,string label,string version,int channel,int fixedLeds,int headers,RigZone? zone)
    {
        return new ExternalDevice { Id=Key(path,channel),Address=path,Name=label,Provider=family,TypeName=version,Channel=channel,
            FixedCount=fixedLeds,HeaderCount=headers,Position=zone,Count=channel<0?fixedLeds:0 };
    }
    private static string Key(string path,int channel) { return ExternalDevice.Key("usb",path.ToUpperInvariant()+"/"+channel); }
    private static string ReadAura(IntPtr handle,out int fixedLeds,out int headers)
    {
        byte[] id=BoardRam.HidExchange(handle,BoardRam.AsusPacket(0x82,0,false),800);
        if(id.Length<18 || id[1]!=2) throw new InvalidDataException(Ui.T("Неизвестный ответ ASUS Aura."));
        string version=Encoding.ASCII.GetString(id,2,16).TrimEnd('\0');
        if(!version.StartsWith("AULA3-AR32",StringComparison.Ordinal)) throw new InvalidDataException(Ui.T("Другая прошивка ASUS Aura."));
        var config=BoardRam.HidExchange(handle,BoardRam.AsusPacket(0xB0,0,false),800);
        if(config.Length<34 || config[1]!=0x30) throw new IOException(Ui.T("Нет конфигурации ASUS Aura."));
        fixedLeds=config[4+0x1B];headers=config[6];
        if(fixedLeds+headers<1 || fixedLeds+headers>16 || headers>8) throw new InvalidDataException(Ui.T("Неизвестные зоны ASUS Aura."));
        return version;
    }
    private static byte[] Packet(byte command,params byte[] data)
    {
        var bytes=new byte[65];bytes[1]=command;Buffer.BlockCopy(data,0,bytes,2,data.Length);return bytes;
    }
    private static byte[] CorsairReply(IntPtr handle,byte[] request)
    {
        byte[] reply=BoardRam.HidExchange(handle,request,850);
        if(reply.Length<4 || reply[0]!=0) throw new IOException(Ui.T("Контроллер Corsair отклонил команду RGB."));
        return reply;
    }
    private static string CorsairVersion(IntPtr handle)
    {
        byte[] v=CorsairReply(handle,Packet(2));
        if((v[1]|v[2]|v[3])==0 || (v[1]&v[2]&v[3])==255) throw new IOException(Ui.T("Нет версии прошивки Corsair."));
        return v[1]+"."+v[2]+"."+v[3];
    }
    internal static List<byte[]> CorsairPlan(int channel,LightStyle s)
    {
        if(channel<0 || channel>1 || s.Speed<1 || s.Speed>3) throw new InvalidDataException(Ui.T("Недопустимый канал или скорость Corsair."));
        byte c=(byte)channel;
        var frames=new List<byte[]> { Packet(0x37,c),Packet(0x34,c),Packet(0x38,c,1) };
            byte mode;
            switch(s.Mode)
            {
                case LightMode.Solid:case LightMode.Off:mode=4;break;case LightMode.Breath:mode=2;break;case LightMode.Flash:mode=8;break;
                case LightMode.Rainbow:mode=0;break;case LightMode.Chase:mode=7;break;default:throw new InvalidDataException();
            }
            byte[] fx=Packet(0x35,c,0,204,mode,(byte)(3-s.Speed),(byte)(s.Reverse?0:1),(byte)(s.Mode==LightMode.Rainbow?1:0),255);
            if(Rig.Colored(s.Mode)) {fx[10]=s.Dim(s.Red);fx[11]=s.Dim(s.Green);fx[12]=s.Dim(s.Blue);}
            frames.Add(fx);
        frames.Add(Packet(0x33,255));
        return frames;
    }
    internal static void Apply(ExternalDevice d,LightStyle style,bool save,bool off)
    {
        if(Key(d.Address,d.Channel)!=d.Id) throw new InvalidDataException(Ui.T("Адрес контроллера изменился."));
        BoardRam.WithHid(d.Address,h=>
        {
            if(d.Provider=="Corsair USB")
            {
                if(CorsairVersion(h)!=d.TypeName) throw new IOException(Ui.T("Прошивка изменилась. Обнови список устройств."));
                foreach(byte[] command in CorsairPlan(d.Channel,style)) CorsairReply(h,command);
            }
            else if(d.Provider=="ASUS Aura")
            {
                int fixedLeds,headers;
                if(ReadAura(h,out fixedLeds,out headers)!=d.TypeName || fixedLeds!=d.FixedCount || headers!=d.HeaderCount)
                    throw new IOException(Ui.T("Конфигурация ASUS изменилась. Обнови список устройств."));
                int channel=d.Channel<0?headers:d.Channel;
                if(d.Channel>=0 && style.Mode!=LightMode.Off) BoardRam.HidSend(h,BoardRam.AsusPacket(0x52,0x53,true));
                foreach(var packet in StudioProtocol.AuraPackets(channel,d.Channel<0?0:fixedLeds+d.Channel,d.Channel<0?fixedLeds:1,style))
                    BoardRam.HidSend(h,packet);
                if(off) BoardRam.HidSend(h,BoardRam.AsusPacket(0x35,(byte)channel,true));
                if(save) BoardRam.HidSend(h,BoardRam.AsusPacket(0x3F,0x55,false));
            }
            else throw new InvalidDataException(Ui.T("Неизвестное устройство."));
            return true;
        });
    }
}
