// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

internal static class BenchTransferChecks
{
    private sealed class MemoryTestLink : IRamLightLink
    {
        internal int Writes;
        internal bool Closed;
        public AdapterReply Send(RamLightCommand c, CancellationToken t)
        {
            t.ThrowIfCancellationRequested(); Writes++;
            return new AdapterReply();
        }
        public void Dispose() { Closed = true; }
    }

    private static void PermissionSession()
    {
        string id = "memory-" + new string('a',64);
        var desc = new BenchDevice { Id = id, Adapter = "native", Zones = new List<ZoneCaps> { NativeBench.Zone(RigZone.Ram1), NativeBench.Zone(RigZone.Ram2) } };
        var setting = BenchValue.From(StudioScene.Preset(3)[RigZone.Ram1]);
        setting.Fit(desc.Zones[0]);
        var req = new AdapterRequest { Device = id, Op = "stop", Zones = new List<ZoneWrite> { new ZoneWrite { Zone = "Ram1", Value = setting } } };
        var cmd = RamLightCommand.From(desc,req);
        using (var bytes = new MemoryStream())
        {
            cmd.Write(new BinaryWriter(bytes));
            BenchChecks.Assert(bytes.Length == 76, "bounded one-zone message");
            bytes.Position=0;
            var read=RamLightCommand.Read(new BinaryReader(bytes));
            BenchChecks.Assert(read.Device == id && read.First.Mode == LightMode.Off && read.Second == null, "RAM framing");
            bytes.Position=0; bytes.WriteByte(255); bytes.Position=0;
            try { RamLightCommand.Read(new BinaryReader(bytes)); throw new Exception("Accepted invalid flags"); } catch (InvalidDataException) { }
        }
        req.Zones[0].Zone="Board";
        try { RamLightCommand.From(desc,req); throw new Exception("Accepted non-memory zone"); } catch (InvalidDataException) { }
        int opens = 0;
        var fake = new MemoryTestLink();
        using (var session = new RamSession(t => { opens++; if (opens == 1) throw new Win32Exception(1223); return fake; }))
        {
            for (int i=0;i<3;i++) BenchChecks.Assert(session.Use(cmd,false,CancellationToken.None).State == "locked", "decline latch");
            BenchChecks.Assert(opens == 1 && fake.Writes == 0 && !session.Connected, "no recurring prompts or writes after decline");
            BenchChecks.Assert(session.Use(null,true,CancellationToken.None).Ok && fake.Writes==0, "explicit unlock changes no lights");
            for (int i=0;i<4;i++) BenchChecks.Assert(session.Use(cmd,false,CancellationToken.None).Ok, "reuse access");
            BenchChecks.Assert(opens == 2 && fake.Writes == 4 && session.Connected, "one grant serves subsequent transfers");
        }
        BenchChecks.Assert(fake.Closed, "release access");
        using (var channel = (RamLightPipe)RamLightPipe.Open(true,IntPtr.Zero,CancellationToken.None))
        using (var child = Process.GetProcessById(channel.ProcessId))
        using (var deadline = new CancellationTokenSource(6000))
        {
            for (int i=0;i<2;i++) BenchChecks.Assert(channel.Send(cmd,deadline.Token).Detail == "Test acknowledgement", "verified local two-way channel");
            IntPtr processHandle = child.Handle;
            channel.Dispose();
            BenchChecks.Assert(child.WaitForExit(4000) && child.ExitCode == 0, "helper exits with owner pipe");
            GC.KeepAlive(processHandle);
        }
        BenchChecks.Pass("RAM access: one grant per window, decline latch, explicit retry, bounded same-EXE channel, clean helper exit; no elevation or hardware writes in test");
    }

    internal static async Task Run()
    {
        PermissionSession();
        var sim = new Simulator();
        using (var hub = new AdapterHub())
        {
            hub.Add(sim);
            var s = new BenchSession();
            s.Inventory(await hub.Scan()); s.Open(s.Preset(3));
            var memory = s.Profile.Lights.Where(l => l.Source == "sim/memory").ToArray();
            var states = new List<string>();
            s.Transferring += note => states.Add(note.State);
            var first = await s.SendReport(hub,"apply_state",memory);
            BenchChecks.Assert(first.Single().State == "sent" && first[0].Zones == 2 && states.SequenceEqual(new[]{"pending","sent"}), "live pending and accepted receipt");
            var saved = sim.Sent[memory[1].Key];
            memory[1].Value.Rgb ^= 0x33;
            var same = await s.SendReport(hub,"apply_state",memory);
            BenchChecks.Assert(same.Single().State == "same" && Object.ReferenceEquals(sim.Sent[memory[1].Key],saved), "already-off colours do not cause another write");
            memory[0].Value.Mode = "Solid"; memory[0].Value.Fit(s.Resolve(memory[0]).Zone);
            var partial = await s.SendReport(hub,"apply_state",memory);
            BenchChecks.Assert(partial.Single().Zones == 1 && Object.ReferenceEquals(sim.Sent[memory[1].Key],saved), "one changed DIMM is the only zone sent");
            var forced = await s.SendReport(hub,"apply_state",memory,force:true);
            BenchChecks.Assert(forced.Single().Zones==2 && !Object.ReferenceEquals(sim.Sent[memory[1].Key],saved), "manual replay bypasses cache");
            var persisted = await s.SendReport(hub,"apply_state",memory,true);
            BenchChecks.Assert(persisted.Single().State=="sent", "persist always sent");
            s.Inventory(await hub.Scan());
            BenchChecks.Assert(s.Receipt(s.Resolve(memory[0]).Device)==null && (await s.SendReport(hub,"apply_state",memory)).Single().Zones==2, "scan invalidates confidence");
            var strip = s.Profile.Lights.Single(l => l.Source=="sim/strip");
            strip.Value.Mode="Solid"; strip.Value.Fit(s.Resolve(strip).Zone);
            strip.Value.Pixels=new List<PixelValue> {new PixelValue {Index=3,Rgb=22},new PixelValue{Index=7,White=21}};
            await s.SendReport(hub,"apply_state",new[]{strip});
            strip.Value.Pixels.Reverse();
            BenchChecks.Assert((await s.SendReport(hub,"apply_state",new[]{strip})).Single().State=="same", "pixel ordering ignored");
            strip.Value.Pixels[0].White++;
            BenchChecks.Assert((await s.SendReport(hub,"apply_state",new[]{strip})).Single().State=="sent", "RGBW pixel shift sent");
        }
        BenchChecks.Pass("per-zone acknowledgements, edited-only output, explicit replay, persistence, reconnect and RGBW pixel comparison");
    }
}
