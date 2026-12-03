// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.IO;
using System.Linq;

internal static class StudioChecks
{
    private static void Check(bool valid,string name)
    { if(!valid) throw new InvalidDataException("Studio self-test: "+name); }

    internal static void Run()
    {
        for(int n=0;n<4;n++) StudioScene.Preset(n).Validate();
        var scene=StudioScene.Preset(0);
        var gpu=scene[RigZone.Gpu];gpu.Rgb=0x127BDE;gpu.Level=80;gpu.Mode=LightMode.Breath;
        var commands=StudioProtocol.Gpu(gpu);
        Check(commands.Single(c=>c.Register==0x27).Data.SequenceEqual(new byte[]{0xDE,0x7B,0x12}),"GPU colour block BGR");
        Check(commands.Last().Register==0x22 && commands.Last().Data[0]==4 && commands.Single(c=>c.Register==0x36).Data[0]==80,"GPU effect and brightness");
        var ram=scene[RigZone.Ram1];ram.Rgb=0xE08040;ram.Level=50;ram.Mode=LightMode.Chase;ram.Speed=5;ram.Reverse=true;
        var values=StudioProtocol.Ram(ram,10).ToDictionary(kv=>kv.Key,kv=>kv.Value);
        Check(values[0x8160]==0x70 && values[0x8161]==0x20 && values[0x8162]==0x40 && values[0x817D]==0x40,"ENE scaled RBG and bounds");
        Check(values[0x8021]==9 && values[0x8022]==0 && values[0x8023]==1 && values[0x80A0]==1,"ENE chase");
        Check(LightStyle.DecodeRam(ram.EncodeRam()).EncodeRam()==ram.EncodeRam() && LightStyle.DecodeRam("-")==null,"RAM IPC");
        try { LightStyle.DecodeRam("6E080403250");throw new Exception("Invalid RAM command accepted"); } catch(InvalidDataException) {}
        var board=scene[RigZone.Board];board.Rgb=0xE08040;board.Level=50;
        var main=StudioProtocol.Board(RigZone.Board,board,4,3);var header=StudioProtocol.Board(RigZone.Header3,board,4,3);
        Check(main[0][2]==3 && main[1][3]==15 && main[1][5]==0x70 && main[1][16]==0x20,"Aura main mask");
        Check(header[0][2]==2 && header[1][3]==64 && header[1][23]==0x70 && header[1][25]==0x20 && header[1][5]==0,"Aura third header");
        var corsair=ram.Copy();corsair.Speed=2;
        var fx=UsbLighting.CorsairPlan(1,corsair);
        Check(fx.Select(p=>p[1]).SequenceEqual(new byte[]{0x37,0x34,0x38,0x35,0x33}) && fx.All(p=>p.Length==65 && p[0]==0),"Corsair lighting-only sequence");
        Check(fx[3].Skip(2).Take(11).SequenceEqual(new byte[]{1,0,204,7,1,0,0,255,112,64,32}),"Corsair hardware RGB");
        corsair.Mode=LightMode.Off;var off=UsbLighting.CorsairPlan(0,corsair);
        Check(off[3][5]==4 && off[3].Skip(10).All(n=>n==0) && off[4][2]==255,"Corsair hardware black");
        Check(MsiModels.Name(0x278610DE,0x51361462)!=null && MsiModels.Name(0x278610DE,0x51361043)==null,"GPU family PCI filters");
        var foreign=new ExternalDevice { Provider="Windows",Id=ExternalDevice.Key("win","fixture"),Name="Lampe" };
        scene.For(foreign,true).Mode=LightMode.Flash;
        var clone=scene.Copy();clone.For(foreign,true).Rgb=0xFA9781;
        Check(clone.For(foreign,false).Rgb!=scene.For(foreign,false).Rgb && foreign.Available.Contains(LightMode.Flash),"portable device scene isolation");
        scene.Validate();
        Console.WriteLine("PASS: Studio profiles, MSI colour packets, ASUS masks, ENE byte order and IPC, Corsair hardware effects, Windows device profiles. No hardware writes.");
    }
}
