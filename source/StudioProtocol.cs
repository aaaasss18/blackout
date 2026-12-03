// SPDX-License-Identifier: GPL-2.0-or-later
// Firmware effect registers from the OpenRGB MSI ITE9, ENE E6K5 and Aura mainboard drivers.
using System;
using System.Collections.Generic;
using System.IO;

internal static class StudioProtocol
{
    internal sealed class GpuCommand
    {
        internal readonly byte Register;
        internal readonly byte[] Data;
        internal GpuCommand(byte register, params byte[] data) { Register = register; Data = data; }
    }

    internal static List<GpuCommand> Gpu(LightStyle style)
    {
        style.Validate(RigZone.Gpu);
        var plan = new List<GpuCommand>();
        if (style.Mode == LightMode.Rainbow) plan.Add(new GpuCommand(0x46, style.Reverse ? (byte)2 : (byte)0));
        plan.Add(new GpuCommand(0x2E, 0));
        plan.Add(new GpuCommand(0x22, 0x1C));
        if (style.Mode == LightMode.Off)
        {
            plan.Add(new GpuCommand(0x22, 1));
            plan.Add(new GpuCommand(0x2D, 7));
            return plan;
        }
        byte mode;
        switch (style.Mode)
        {
            case LightMode.Solid: mode = 0x13; break;
            case LightMode.Breath: mode = 0x04; break;
            case LightMode.Flash: mode = 0x02; break;
            case LightMode.Chase: mode = 0x05; break;
            case LightMode.Rainbow: mode = 0x08; break;
            default: throw new ArgumentOutOfRangeException("style");
        }
        if (style.Mode == LightMode.Breath)
        {
            plan.Add(new GpuCommand(0x27, style.Blue, style.Green, style.Red));
            plan.Add(new GpuCommand(0x28, 0, 0, 0));
        }
        else if (Rig.Colored(style.Mode))
        {
            plan.Add(new GpuCommand(0x30, style.Red));
            plan.Add(new GpuCommand(0x31, style.Green));
            plan.Add(new GpuCommand(0x32, style.Blue));
        }
        plan.Add(new GpuCommand(0x36, (byte)style.Level));
        if (Rig.HasSpeed(RigZone.Gpu, style.Mode))
            plan.Add(new GpuCommand(0x38, new byte[] { 4, 2, 1 }[style.Speed - 1]));
        plan.Add(new GpuCommand(0x2D, 0)); // Clear the three-bit disabled-zone mask set by blackout.
        plan.Add(new GpuCommand(0x22, mode));
        return plan;
    }

    internal static byte AuraMode(LightMode mode)
    {
        switch (mode)
        {
            case LightMode.Off: return 0;
            case LightMode.Solid: return 1;
            case LightMode.Breath: return 2;
            case LightMode.Flash: return 3;
            case LightMode.Rainbow: return 5;
            case LightMode.Chase: return 9;
            default: throw new ArgumentOutOfRangeException("mode");
        }
    }
    internal static List<byte[]> Board(RigZone zone, LightStyle style, int fixedLeds, int headers)
    {
        if (Rig.Part(zone) != DevicePart.Board || fixedLeds < 1 || headers != 3 || fixedLeds + headers > 16)
            throw new InvalidDataException(Ui.T("Неизвестная конфигурация каналов ASUS Aura."));
        style.Validate(zone);
        bool main = zone == RigZone.Board;
        int channel = main ? headers : (int)zone - (int)RigZone.Header1;
        int start = main ? 0 : fixedLeds + channel;
        int count = main ? fixedLeds : 1;
        return AuraPackets(channel,start,count,style);
    }
    internal static List<byte[]> AuraPackets(int channel,int start,int count,LightStyle style)
    {
        if(channel<0 || channel>8 || start<0 || count<1 || start+count>16) throw new InvalidDataException(Ui.T("Неизвестная топология Aura."));
        byte[] effect = BoardRam.AsusPacket(0x35, (byte)channel, false);
        effect[5] = AuraMode(style.Mode);
        var packets = new List<byte[]> { effect };
        if (Rig.Colored(style.Mode))
        {
            int mask = ((1 << count) - 1) << start;
            byte[] color = BoardRam.AsusPacket(0x36, (byte)(mask >> 8), false);
            color[3] = (byte)mask;
            for (int led = start; led < start + count; led++)
            {
                color[5 + 3*led] = style.Dim(style.Red);
                color[6 + 3*led] = style.Dim(style.Green);
                color[7 + 3*led] = style.Dim(style.Blue);
            }
            packets.Add(color);
        }
        return packets;
    }

    internal static List<KeyValuePair<ushort, byte>> Ram(LightStyle style, int count)
    {
        style.Validate(RigZone.Ram1);
        if (count < 1 || count > 16) throw new InvalidDataException(Ui.T("Неизвестное число светодиодов модуля памяти."));
        var writes = new List<KeyValuePair<ushort, byte>>();
        Action<int, byte> write = (address, value) => writes.Add(new KeyValuePair<ushort, byte>((ushort)address, value));
        write(0x8020, 0);
        if (Rig.Colored(style.Mode))
        {
            for (int led = 0; led < count; led++)
            {
                int start = 0x8160 + 3 * led;
                write(start, style.Dim(style.Red));
                write(start + 1, style.Dim(style.Blue));
                write(start + 2, style.Dim(style.Green));
            }
        }
        write(0x8021, AuraMode(style.Mode));
        if (Rig.Dynamic(style.Mode))
        {
            write(0x8022, (byte)(5 - style.Speed));
            write(0x8023, (byte)(Rig.CanReverse(RigZone.Ram1, style.Mode) && style.Reverse ? 1 : 0));
        }
        write(0x80A0, 1);
        return writes;
    }
}
