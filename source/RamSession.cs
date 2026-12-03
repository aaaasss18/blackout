// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// This is the entire request vocabulary accepted by the memory helper.
// Identity is checked against the installed DIMMs again before each hardware write.
internal sealed class RamLightCommand
{
    internal string Device;
    internal LightStyle First, Second;
    internal bool Persist;

    internal static bool ValidDevice(string id)
    {
        return id != null && id.Length == 71 && id.StartsWith("memory-", StringComparison.Ordinal)
            && id.Substring(7).All(Uri.IsHexDigit);
    }

    internal static RamLightCommand From(BenchDevice device, AdapterRequest request)
    {
        if (device.Adapter != "native" || request.Device != device.Id || !ValidDevice(request.Device)
            || request.Image != null || (request.Op != "apply_state" && request.Op != "restore" && request.Op != "stop"))
            throw new InvalidDataException(Ui.T("Этому подключению доступна только подсветка памяти."));
        BenchAdapter.ValidateWrite(device, request);
        var result = new RamLightCommand { Device = request.Device, Persist = request.Persist };
        foreach (var write in request.Zones)
        {
            var style = write.Value.Native();
            if (write.Zone == "Ram1") result.First = style;
            else if (write.Zone == "Ram2") result.Second = style;
            else throw new InvalidDataException(Ui.T("Неизвестная зона памяти."));
        }
        return result;
    }

    internal void Write(BinaryWriter writer)
    {
        if (!ValidDevice(Device) || (First == null && Second == null)) throw new InvalidDataException();
        writer.Write((byte)((First == null ? 0 : 1) | (Second == null ? 0 : 2) | (Persist ? 4 : 0)));
        writer.Write(Encoding.ASCII.GetBytes(Device.Substring(7)));
        if (First != null) writer.Write(Encoding.ASCII.GetBytes(First.EncodeRam()));
        if (Second != null) writer.Write(Encoding.ASCII.GetBytes(Second.EncodeRam()));
        writer.Flush();
    }

    internal static RamLightCommand Read(BinaryReader reader)
    {
        int flags = reader.ReadByte();
        if ((flags & ~7) != 0 || (flags & 3) == 0) throw new InvalidDataException();
        var c = new RamLightCommand { Device = "memory-" + Ascii(reader, 64), Persist = (flags & 4) != 0 };
        if (!ValidDevice(c.Device)) throw new InvalidDataException();
        if ((flags & 1) != 0) c.First = LightStyle.DecodeRam(Ascii(reader, 11));
        if ((flags & 2) != 0) c.Second = LightStyle.DecodeRam(Ascii(reader, 11));
        return c;
    }

    private static string Ascii(BinaryReader input, int size)
    {
        var bytes = input.ReadBytes(size);
        if (bytes.Length != size) throw new EndOfStreamException();
        return Encoding.ASCII.GetString(bytes);
    }
}

internal interface IRamLightLink : IDisposable
{
    AdapterReply Send(RamLightCommand command, CancellationToken token);
}

internal sealed class RamSession : IDisposable
{
    private readonly Func<CancellationToken, IRamLightLink> open;
    private readonly CancellationTokenSource closing = new CancellationTokenSource();
    private readonly SemaphoreSlim serial = new SemaphoreSlim(1, 1);
    private readonly object gate = new object();
    private IRamLightLink link;
    private bool attempted;
    internal bool Connected { get { lock (gate) return link != null; } }
    internal IntPtr OwnerWindow;

    internal RamSession() { open = token => RamLightPipe.Open(false, OwnerWindow, token); }
    internal RamSession(Func<CancellationToken, IRamLightLink> connect) { open = connect; }

    internal AdapterReply Use(RamLightCommand command, bool explicitUnlock, CancellationToken token)
    {
        using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, closing.Token))
        {
            serial.Wait(cancel.Token);
            try
            {
                IRamLightLink current;
                lock (gate)
                {
                    current = link;
                    if (current == null && attempted && !explicitUnlock) return Locked();
                    attempted = true;
                }
                if (current == null)
                {
                    current = open(cancel.Token);
                    lock (gate)
                    {
                        if (cancel.IsCancellationRequested) { current.Dispose(); cancel.Token.ThrowIfCancellationRequested(); }
                        link = current;
                    }
                }
                return command == null ? new AdapterReply { Detail = Ui.T("Доступ к памяти открыт до закрытия Blackout.") } : current.Send(command, cancel.Token);
            }
            catch (Win32Exception e)
            {
                Disconnect();
                return e.NativeErrorCode == 1223 ? Locked() : AdapterReply.Fail("error", e.Message);
            }
            catch (IOException e) { Disconnect(); return AdapterReply.Fail("error", Ui.T("Связь с памятью прервана. ") + e.Message); }
            catch (OperationCanceledException) { Disconnect(); throw; }
            catch (ObjectDisposedException) { Disconnect(); return Locked(); }
            finally { serial.Release(); }
        }
    }

    private static AdapterReply Locked()
    {
        return AdapterReply.Fail("locked", Ui.T("Память заблокирована. Открой замок в списке устройств."));
    }
    private void Disconnect()
    {
        IRamLightLink prior;
        lock (gate) { prior = link; link = null; }
        if (prior != null) prior.Dispose();
    }
    public void Dispose() { closing.Cancel(); Disconnect(); }
}

internal sealed class RamLightPipe : IRamLightLink
{
    private const byte Hello = 0xB2;
    private const string Prefix = "Blackout.Memory.";
    private readonly NamedPipeServerStream pipe;
    private readonly Process child;
    internal int ProcessId { get { return child.Id; } }
    private readonly BinaryReader reader;
    private readonly BinaryWriter writer;
    private static readonly string[] States = { "ready", "busy", "offline", "error", "locked" };

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    private RamLightPipe(NamedPipeServerStream channel, Process process)
    {
        pipe = channel; child = process; reader = new BinaryReader(pipe); writer = new BinaryWriter(pipe);
    }

    internal static IRamLightLink Open(bool testOnly, IntPtr owner, CancellationToken token)
    {
        string id = Guid.NewGuid().ToString("N");
        var acl = new PipeSecurity();
        using (var me = WindowsIdentity.GetCurrent())
            acl.AddAccessRule(new PipeAccessRule(me.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        var channel = new NamedPipeServerStream(Prefix + id, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 2048, 2048, acl);
        Process process = null;
        try
        {
            var waiting = channel.BeginWaitForConnection(null, null);
            int parent;
            using (var current = Process.GetCurrentProcess()) parent = current.Id;
            var info = new ProcessStartInfo(LocalState.Executable, (testOnly ? "--ram-channel-check " : "--ram-light-session ") + id + " " + parent)
            {
                WorkingDirectory = Environment.SystemDirectory, UseShellExecute = !testOnly,
                WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true,
                Verb = testOnly ? "" : "runas", ErrorDialog = false, ErrorDialogParentHandle = owner
            };
            token.ThrowIfCancellationRequested();
            process = Process.Start(info);
            if (process == null) throw new IOException(Ui.T("Windows не открыла подключение к памяти."));
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (deadline.Token.Register(() => channel.Dispose()))
            using (var signal = waiting.AsyncWaitHandle)
            {
                deadline.CancelAfter(10000);
                if (WaitHandle.WaitAny(new[] { signal, deadline.Token.WaitHandle }) != 0) throw new IOException(Ui.T("Истекло время подключения."));
                channel.EndWaitForConnection(waiting);
                uint peer;
                if (!GetNamedPipeClientProcessId(channel.SafePipeHandle, out peer) || peer != process.Id || channel.ReadByte() != Hello)
                    throw new IOException(Ui.T("Windows не подтвердила подключение к памяти."));
            }
            return new RamLightPipe(channel, process);
        }
        catch { channel.Dispose(); if (process != null) process.Dispose(); throw; }
    }

    public AdapterReply Send(RamLightCommand command, CancellationToken token)
    {
        using (token.Register(() => pipe.Dispose()))
        {
            token.ThrowIfCancellationRequested();
            command.Write(writer);
            int state = reader.ReadByte(), size = reader.ReadUInt16();
            if (state >= States.Length || size > 4096) throw new IOException(Ui.T("Некорректный ответ памяти."));
            byte[] detail = reader.ReadBytes(size);
            if (detail.Length != size) throw new EndOfStreamException();
            return new AdapterReply { State = States[state], Detail = Encoding.UTF8.GetString(detail) };
        }
    }

    public void Dispose() { pipe.Dispose(); child.Dispose(); }

    internal static int Serve(string[] args, bool testOnly)
    {
        Guid id; int pid;
        if (args.Length != 3 || !Guid.TryParseExact(args[1], "N", out id) || !Int32.TryParse(args[2], out pid)
            || pid <= 0 || (!testOnly && !Lighting.IsAdministrator)) return 64;
        using (var parent = Process.GetProcessById(pid))
        using (var client = new NamedPipeClientStream(".", Prefix + id.ToString("N"), PipeDirection.InOut,
            PipeOptions.None, TokenImpersonationLevel.Identification))
        {
            if (!String.Equals(Path.GetFullPath(parent.MainModule.FileName), Path.GetFullPath(LocalState.Executable), StringComparison.OrdinalIgnoreCase)) return 64;
            client.Connect(6000);
            uint server;
            if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out server) || server != pid || parent.HasExited) return 64;
            client.WriteByte(Hello); client.Flush();
            var input = new BinaryReader(client); var output = new BinaryWriter(client);
            try
            {
                while (!parent.HasExited)
                {
                    var command = RamLightCommand.Read(input);
                    AdapterReply reply;
                    try { reply = testOnly ? new AdapterReply { Detail = "Test acknowledgement" } : NativeBench.WriteMemory(command); }
                    catch (Exception e) { reply = AdapterReply.Fail("error", e.GetBaseException().Message); }
                    int state = Array.IndexOf(States, reply.State);
                    byte[] detail = Encoding.UTF8.GetBytes(reply.Detail ?? "");
                    int size = Math.Min(4096, detail.Length);
                    output.Write((byte)(state < 0 ? 3 : state)); output.Write((ushort)size); output.Write(detail, 0, size); output.Flush();
                }
            }
            catch (IOException) { /* Closing the owning window closes the session. */ }
        }
        return 0;
    }
}
