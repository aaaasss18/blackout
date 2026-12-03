// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

// Optional localhost SDK v3. No discovery broadcast, installation, service or external process launch.
internal sealed class OpenRgbAdapter : BenchAdapter
{
    internal override string Id
    {
        get
        {
            return "openrgb";
        }
    }

    private readonly int port;
    internal OpenRgbAdapter(int p = 6742)
    {
        port = p;
    }

    private sealed class Mode
    {
        internal string Name, Id;
        internal uint[] Data, Colors;
        internal int Index;
    }

    private sealed class Part
    {
        internal string Label, Id;
        internal int Count, Index;
    }

    private sealed class Device
    {
        internal int Index, Active;
        internal List<Mode> Modes = new List<Mode>();
        internal List<Part> Parts = new List<Part>();
        internal BenchDevice Descriptor;
        internal Mode Direct;
    }

    private sealed class Wire : IDisposable
    {
        private readonly TcpClient client = new TcpClient();
        private BinaryReader read;
        private BinaryWriter write;
        private CancellationTokenRegistration cancel;
        internal Wire(int port, CancellationToken token)
        {
            try
            {
                cancel = token.Register(() => client.Close());
                client.ReceiveTimeout = 2100;
                client.SendTimeout = 2100;
                var task = client.ConnectAsync(IPAddress.Loopback, port);
                if (!task.Wait(1400))
                    throw new IOException(Ui.T("Локальный OpenRGB не ответил."));
                read = new BinaryReader(client.GetStream());
                write = new BinaryWriter(client.GetStream());
                Send(0, 40, BitConverter.GetBytes(3));
                var v = Reply(0, 40);
                if (v.Length != 4 || BitConverter.ToInt32(v, 0) < 3)
                    throw new InvalidDataException(Ui.T("Для этого адаптера нужен протокол OpenRGB SDK 3 или новее."));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void Send(int dev, int type, byte[] data)
        {
            write.Write(0x4247524f);
            write.Write(dev);
            write.Write(type);
            write.Write(data.Length);
            write.Write(data);
            write.Flush();
        }

        internal byte[] Reply(int dev, int type)
        {
            for (int n = 0; n < 12; n++)
            {
                if (read.ReadUInt32() != 0x4247524f)
                    throw new InvalidDataException(Ui.T("Неверная подпись OpenRGB."));
                int d = read.ReadInt32(), op = read.ReadInt32(), len = read.ReadInt32();
                if (len < 0 || len > 4 * 1024 * 1024)
                    throw new InvalidDataException(Ui.T("Неверная длина ответа."));
                byte[] data = read.ReadBytes(len);
                if (data.Length != len)
                    throw new EndOfStreamException();
                if (d == dev && op == type)
                    return data;
                if (op != 100)
                    throw new InvalidDataException(Ui.T("Неожиданный ответ OpenRGB."));
            }

            throw new IOException(Ui.T("Состав устройств меняется. Обнови список."));
        }

        internal List<Device> List()
        {
            Send(0, 0, new byte[0]);
            byte[] count = Reply(0, 0);
            if (count.Length != 4)
                throw new InvalidDataException();
            int total = BitConverter.ToInt32(count, 0);
            if (total < 0 || total > 128)
                throw new InvalidDataException(Ui.T("Неожиданное число устройств OpenRGB."));
            var result = new List<Device>();
            for (int i = 0; i < total; i++)
            {
                Send(i, 1, BitConverter.GetBytes(3));
                result.Add(Parse(i, Reply(i, 1)));
            }

            foreach (var duplicates in result.GroupBy(d => d.Descriptor.Id).Where(g => g.Count() > 1))
            {
                foreach (var d in duplicates)
                {
                    d.Descriptor.Id += "-ambiguous-" + d.Index;
                    d.Descriptor.Health = "unknown";
                    d.Descriptor.Detail = Ui.T("Несколько устройств имеют один идентификатор. Запись отключена.");
                }
            }

            return result;
        }

        public void Dispose()
        {
            client.Close();
            cancel.Dispose();
        }
    }

    private static string Str(BinaryReader r)
    {
        int n = r.ReadUInt16();
        if (n > 10000)
            throw new InvalidDataException();
        byte[] b = r.ReadBytes(n);
        if (b.Length != n)
            throw new EndOfStreamException();
        return Encoding.UTF8.GetString(b).TrimEnd('\0');
    }

    private static string Hash(string value)
    {
        return ExternalDevice.Key("id", value).Substring(3, 24);
    }

    private static Device Parse(int index, byte[] data)
    {
        using (var r = new BinaryReader(new MemoryStream(data)))
        {
            if (r.ReadInt32() != data.Length)
                throw new InvalidDataException(Ui.T("Неверное описание контроллера."));
            r.ReadUInt32();
            string name = Str(r), vendor = Str(r);
            Str(r);
            Str(r);
            string serial = Str(r), location = Str(r);
            string identity = vendor + "|" + name + "|" + (NativeBench.Serial(serial) ? serial : NativeBench.Machine + "|" + location);
            var d = new Device
            {
                Index = index,
                Descriptor = new BenchDevice
                {
                    Adapter = "openrgb",
                    Id = Hash(identity),
                    Name = name,
                    HardwareKey = identity,
                    Detail = Ui.T("Локальный OpenRGB SDK")
                }
            };
            int modes = r.ReadUInt16();
            d.Active = r.ReadInt32();
            if (modes > 128)
                throw new InvalidDataException();
            for (int i = 0; i < modes; i++)
            {
                var m = new Mode
                {
                    Name = Str(r),
                    Index = i
                };
                m.Id = "fx-" + Hash(m.Name);
                m.Data = Enumerable.Range(0, 12).Select(_ => r.ReadUInt32()).ToArray();
                int size = r.ReadUInt16();
                if (size > 8192)
                    throw new InvalidDataException();
                m.Colors = Enumerable.Range(0, size).Select(_ => r.ReadUInt32()).ToArray();
                d.Modes.Add(m);
            }

            int zones = r.ReadUInt16();
            if (zones > 256)
                throw new InvalidDataException();
            for (int i = 0; i < zones; i++)
            {
                string label = Str(r);
                uint type = r.ReadUInt32();
                r.ReadUInt32();
                r.ReadUInt32();
                int count = r.ReadInt32();
                if (count < 0 || count > 8192)
                    throw new InvalidDataException();
                int matrix = r.ReadUInt16();
                if (r.ReadBytes(matrix).Length != matrix)
                    throw new EndOfStreamException();
                if (count > 0)
                    d.Parts.Add(new Part { Label = label, Index = i, Id = "z-" + Hash(label + "|" + type), Count = count });
            }

            int leds = r.ReadUInt16();
            if (leds > 8192)
                throw new InvalidDataException();
            for (int i = 0; i < leds; i++)
            {
                Str(r);
                r.ReadUInt32();
            }

            int colors = r.ReadUInt16();
            if (colors > 8192 || r.ReadBytes(colors * 4).Length != colors * 4)
                throw new InvalidDataException();
            d.Direct = d.Modes.FirstOrDefault(m => m.Index == d.Active && (m.Data[1] & 32) != 0) ?? d.Modes.FirstOrDefault(m => (m.Data[1] & 32) != 0);
            if (d.Parts.Count == 0 || d.Direct == null)
                d.Parts = new List<Part>
                {
                    new Part
                    {
                        Label = name,
                        Id = "main",
                        Count = leds,
                        Index = -1
                    }
                };
            foreach (var p in d.Parts)
            {
                var z = new ZoneCaps
                {
                    Id = p.Id,
                    Name = p.Label,
                    Role = "External",
                    LedCount = p.Count,
                    Individual = d.Direct != null && p.Count > 1,
                    SoftwareUpdates = d.Direct != null,
                    HardwareEffects = d.Parts.Count == 1 && d.Modes.Any(m => m != d.Direct)
                };
                if (d.Direct != null && p.Count > 0)
                {
                    z.Modes.Add(new ModeCaps { Id = "Off" });
                    z.Modes.Add(new ModeCaps { Id = "Solid", Color = true, Brightness = true });
                }

                if (d.Parts.Count == 1)
                    foreach (var m in d.Modes.Where(m => m != d.Direct).GroupBy(m => m.Id).Where(g => g.Count() == 1).Select(g => g.First()).Take(90))
                    {
                        uint flags = m.Data[1];
                        z.Modes.Add(new ModeCaps { Id = m.Id, Name = m.Name, Color = (flags & 64) != 0 && m.Colors.Length > 0, Brightness = (flags & 16) != 0, Speed = (flags & 1) != 0, SpeedSteps = 100, Direction = (flags & 14) != 0 });
                    }

                d.Descriptor.Zones.Add(z);
            }

            if ((String.IsNullOrWhiteSpace(location) && !NativeBench.Serial(serial)) || d.Descriptor.Zones.Any(z => z.Modes.Count == 0) || d.Parts.GroupBy(p => p.Id).Any(g => g.Count() > 1))
            {
                d.Descriptor.Health = "unknown";
                d.Descriptor.Detail = Ui.T("Не подтверждена устойчивая идентификация или адресация зон.");
                d.Descriptor.Zones.Clear();
            }

            return d;
        }
    }

    internal override AdapterReply Discover(CancellationToken t)
    {
        try
        {
            using (var w = new Wire(port, t))
                return new AdapterReply
                {
                    Devices = w.List().Select(x => x.Descriptor).ToList(),
                    Detail = Ui.T("Локальное подключение · SDK 3")
                };
        }
        catch (Exception e)
        {
            return AdapterReply.Fail("offline", Ui.T("OpenRGB недоступен на этом ПК. ") + e.GetBaseException().Message);
        }
    }

    internal override AdapterReply GetCapabilities(string id, CancellationToken t)
    {
        using (var w = new Wire(port, t))
        {
            var d = w.List().FirstOrDefault(x => x.Descriptor.Id == id);
            return d == null ? AdapterReply.Fail("offline", Ui.T("Устройство исчезло.")) : new AdapterReply
            {
                Devices = new List<BenchDevice>
                {
                    d.Descriptor
                },
                State = d.Descriptor.Health
            };
        }
    }

    internal override AdapterReply HealthCheck(string id, CancellationToken t)
    {
        return GetCapabilities(id, t);
    }

    private static uint ColorWord(int rgb, int level)
    {
        return (uint)((((rgb >> 16) & 255) * level / 100) | ((((rgb >> 8) & 255) * level / 100) << 8) | (((rgb & 255) * level / 100) << 16));
    }

    private static void SetMode(Wire w, Device d, Mode m, BenchValue v)
    {
        var a = (uint[])m.Data.Clone();
        var shades = (uint[])m.Colors.Clone();
        if (v != null)
        {
            uint flags = a[1];
            if ((flags & 1) != 0)
                a[8] = (uint)Math.Round(a[2] + ((double)a[3] - a[2]) * (v.Speed - 1) / 99);
            if ((flags & 16) != 0)
                a[9] = (uint)Math.Round(a[4] + ((double)a[5] - a[4]) * v.Level / 100);
            if ((flags & 14) != 0)
                a[10] = (uint)(((flags & 2) != 0 ? 0 : (flags & 4) != 0 ? 2 : 4) + (v.Reverse ? 1 : 0));
            if ((flags & 64) != 0 && shades.Length > 0)
            {
                a[11] = 2;
                for (int i = 0; i < shades.Length; i++)
                    shades[i] = ColorWord(v.Rgb, 100);
            }
        }

        using (var ms = new MemoryStream())
        using (var b = new BinaryWriter(ms))
        {
            b.Write(0);
            b.Write(m.Index);
            byte[] name = Encoding.UTF8.GetBytes(m.Name + "\0");
            b.Write((ushort)name.Length);
            b.Write(name);
            foreach (uint n in a)
                b.Write(n);
            b.Write((ushort)shades.Length);
            foreach (uint n in shades)
                b.Write(n);
            ms.Position = 0;
            b.Write((int)ms.Length);
            w.Send(d.Index, 1101, ms.ToArray());
        }
    }

    internal override AdapterReply ApplyState(AdapterRequest r, CancellationToken t)
    {
        using (var w = new Wire(port, t))
        {
            var d = w.List().FirstOrDefault(x => x.Descriptor.Id == r.Device);
            if (d == null)
                return AdapterReply.Fail("offline", Ui.T("Идентификатор устройства изменился."));
            ValidateWrite(d.Descriptor, r);
            if (d.Direct != null && d.Direct.Index != d.Active && r.Zones.Count < d.Parts.Count)
                return AdapterReply.Fail("error", Ui.T("Для смены общего режима передай все зоны этого устройства вместе."));
            foreach (var z in r.Zones)
            {
                t.ThrowIfCancellationRequested();
                var v = z.Value;
                var p = d.Parts.Single(x => x.Id == z.Zone);
                if (v.Mode != "Solid" && v.Mode != "Off")
                {
                    SetMode(w, d, d.Modes.Single(m => m.Id == v.Mode), v);
                    continue;
                }

                if (d.Direct == null)
                    throw new InvalidDataException(Ui.T("Нет адресного режима."));
                if (d.Direct.Index != d.Active)
                {
                    SetMode(w, d, d.Direct, null);
                    d.Active = d.Direct.Index;
                }

                int level = v.Mode == "Off" ? 0 : v.Level;
                var colors = Enumerable.Repeat(ColorWord(v.Rgb, level), p.Count).ToArray();
                if (v.Pixels != null)
                    foreach (var px in v.Pixels)
                        colors[px.Index] = ColorWord(px.Rgb, level);
                using (var ms = new MemoryStream())
                using (var b = new BinaryWriter(ms))
                {
                    b.Write(6 + 4 * p.Count + (p.Index < 0 ? 0 : 4));
                    if (p.Index >= 0)
                        b.Write(p.Index);
                    b.Write((ushort)p.Count);
                    foreach (uint c in colors)
                        b.Write(c);
                    w.Send(d.Index, p.Index < 0 ? 1050 : 1051, ms.ToArray());
                }
            }

            return new AdapterReply
            {
                Detail = Ui.T("Передано локальному OpenRGB, оптического подтверждения нет.")
            };
        }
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
