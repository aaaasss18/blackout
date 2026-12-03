// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class OpenRgbChecks
{
    private static void Str(BinaryWriter w, string value)
    {
        var b = Encoding.UTF8.GetBytes(value + "\0");
        w.Write((ushort)b.Length);
        w.Write(b);
    }

    private static byte[] Description(string serial)
    {
        using (var s = new MemoryStream())
        using (var b = new BinaryWriter(s))
        {
            b.Write(0);
            b.Write(3);
            foreach (var v in new[]
            {
                "Fixture",
                "Test",
                "Light",
                "1",
                serial,
                "USB test"
            }

            )
                Str(b, v);
            b.Write((ushort)1);
            b.Write(0);
            Str(b, "Direct");
            foreach (int n in new[]
            {
                1,
                32,
                0,
                0,
                0,
                100,
                0,
                0,
                0,
                100,
                0,
                1
            }

            )
                b.Write(n);
            b.Write((ushort)0);
            b.Write((ushort)2);
            foreach (var zone in new[]
            {
                "Front",
                "Back"
            }

            )
            {
                Str(b, zone);
                b.Write(1);
                b.Write(2);
                b.Write(2);
                b.Write(2);
                b.Write((ushort)0);
            }

            b.Write((ushort)4);
            for (int i = 0; i < 4; i++)
            {
                Str(b, "LED " + i);
                b.Write(i);
            }

            b.Write((ushort)4);
            for (int i = 0; i < 4; i++)
                b.Write(0);
            s.Position = 0;
            b.Write((int)s.Length);
            return s.ToArray();
        }
    }

    internal static async Task Run()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string serial = "known";
        var writes = new List<byte[]>();
        var change = new object ();
        int stopping = 0;
        var server = Task.Run(() =>
        {
            try
            {
                while (true)
                    using (var c = listener.AcceptTcpClient())
                    using (var stream = c.GetStream())
                    using (var r = new BinaryReader(stream))
                    using (var w = new BinaryWriter(stream))
                    {
                        while (true)
                        {
                            uint magic;
                            try
                            {
                                magic = r.ReadUInt32();
                            }
                            catch (EndOfStreamException)
                            {
                                break;
                            }

                            if (magic != 0x4247524f)
                                throw new InvalidDataException("SDK test header");
                            int dev = r.ReadInt32(), op = r.ReadInt32(), size = r.ReadInt32();
                            byte[] data = r.ReadBytes(size);
                            if (op == 1051)
                            {
                                lock (change)
                                    writes.Add(data);
                                continue;
                            }

                            byte[] answer;
                            if (op == 40)
                                answer = BitConverter.GetBytes(3);
                            else if (op == 0)
                                answer = BitConverter.GetBytes(1);
                            else if (op == 1)
                            {
                                lock (change)
                                    answer = Description(serial);
                            }
                            else
                                throw new InvalidDataException("Unexpected SDK packet");
                            w.Write(magic);
                            w.Write(dev);
                            w.Write(op);
                            w.Write(answer.Length);
                            w.Write(answer);
                            w.Flush();
                        }
                    }
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
                if (System.Threading.Volatile.Read(ref stopping) == 0) throw;
            }
        });
        try
        {
            using (var h = new AdapterHub())
            {
                var a = new OpenRgbAdapter(port);
                h.Add(a);
                var devices = await h.Scan();
                BenchChecks.Assert(devices.Count == 1 && devices[0].Zones.Count == 2, "SDK zones");
                var s = new BenchSession();
                s.Inventory(devices);
                s.Open(s.Preset(0));
                var l = s.Profile.Lights[1];
                l.Value = new BenchValue
                {
                    Mode = "Solid",
                    Level = 100,
                    Rgb = 0xFF0000,
                    Speed = 1,
                    Pixels = new List<PixelValue>
                    {
                        new PixelValue
                        {
                            Index = 1,
                            Rgb = 0x102030
                        }
                    }
                };
                await s.Send(h, "apply_state", new[] { l });
                var until = DateTime.UtcNow.AddMilliseconds(1000);
                while (DateTime.UtcNow < until)
                {
                    lock (change)
                        if (writes.Count > 0)
                            break;
                    await Task.Delay(5);
                }

                lock (change)
                {
                    BenchChecks.Assert(writes.Count == 1 && BitConverter.ToInt32(writes[0], 0) == 18 && BitConverter.ToInt32(writes[0], 4) == 1 && BitConverter.ToUInt16(writes[0], 8) == 2 && BitConverter.ToInt32(writes[0], 10) == 255 && BitConverter.ToInt32(writes[0], 14) == 0x302010, "SDK zone and LED order");
                    serial = "replacement";
                }

                var reply = await s.Send(h, "apply_state", new[] { l });
                lock (change)
                    BenchChecks.Assert(writes.Count == 1 && reply[0].Contains("Отключено"), "SDK reordered device guard");
            }

            BenchChecks.Pass("OpenRGB SDK v3 loopback fixture: capabilities, exact zone, LED colours and re-identification before write");
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref stopping, 1);
            listener.Stop();
            server.GetAwaiter().GetResult();
        }
    }
}
