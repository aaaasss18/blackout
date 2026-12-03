// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

[DataContract]
internal sealed class ZoneWrite
{
    [DataMember]
    public string Zone;
    [DataMember]
    public BenchValue Value;
}

[DataContract]
internal sealed class AdapterRequest
{
    [DataMember]
    public int Version = 1;
    [DataMember]
    public string Op, Device, Image;
    [DataMember]
    public List<ZoneWrite> Zones;
    [DataMember]
    public bool Persist;
}

[DataContract]
internal sealed class AdapterReply
{
    [DataMember]
    public int Version = 1;
    [DataMember]
    public string State = "ready", Detail = "";
    [DataMember(EmitDefaultValue = false)]
    public List<BenchDevice> Devices;
    internal bool OperationInProgress;
    internal bool Ok
    {
        get
        {
            return State == "ready";
        }
    }

    internal static AdapterReply Fail(string state, string message)
    {
        return new AdapterReply
        {
            State = state,
            Detail = message
        };
    }
}

internal abstract class BenchAdapter
{
    internal abstract string Id { get; }

    internal virtual int Deadline(string operation)
    {
        return 6000;
    }

    internal abstract AdapterReply Discover(CancellationToken token);
    internal abstract AdapterReply GetCapabilities(string id, CancellationToken token);
    internal abstract AdapterReply ApplyState(AdapterRequest r, CancellationToken token);
    internal abstract AdapterReply Stop(AdapterRequest r, CancellationToken token);
    internal abstract AdapterReply Restore(AdapterRequest r, CancellationToken token);
    internal abstract AdapterReply HealthCheck(string id, CancellationToken token);
    internal AdapterReply Dispatch(AdapterRequest r, CancellationToken token)
    {
        if (r == null || r.Version != 1)
            return AdapterReply.Fail("error", Ui.T("Неподдерживаемая версия протокола."));
        if (r.Op != "discover" && !BenchJson.Identifier(r.Device))
            return AdapterReply.Fail("error", Ui.T("Нет идентификатора устройства."));
        token.ThrowIfCancellationRequested();
        switch (r.Op)
        {
            case "discover":
                return Discover(token);
            case "get_capabilities":
                return GetCapabilities(r.Device, token);
            case "apply_state":
                return ApplyState(r, token);
            case "stop":
                return Stop(r, token);
            case "restore":
                return Restore(r, token);
            case "health_check":
                return HealthCheck(r.Device, token);
            default:
                return AdapterReply.Fail("error", Ui.T("Неизвестная операция адаптера."));
        }
    }

    internal static void ValidateWrite(BenchDevice d, AdapterRequest r)
    {
        if (!d.Ready)
            throw new IOException(BenchNames.State(d.Health));
        if (r.Zones == null || r.Zones.Count == 0 || r.Zones.Count > d.Zones.Count || r.Zones.Select(z => z.Zone).Distinct().Count() != r.Zones.Count)
            throw new InvalidDataException(Ui.T("Устройству передан неверный набор зон."));
        foreach (var write in r.Zones)
        {
            var zone = d.Zones.FirstOrDefault(x => x.Id == write.Zone);
            if (zone == null || write.Value == null)
                throw new InvalidDataException(Ui.T("Зона отсутствует."));
            write.Value.Validate();
            string reason = write.Value.Incompatible(zone);
            if (reason != null)
                throw new InvalidDataException(zone.Name + " — " + reason);
            if (r.Op == "stop" && write.Value.Mode != "Off")
                throw new InvalidDataException(Ui.T("Для остановки требуется режим выключения."));
        }
    }
}

internal sealed class AdapterHub : IDisposable
{
    internal readonly Dictionary<string, BenchAdapter> Drivers = new Dictionary<string, BenchAdapter>();
    internal readonly Dictionary<string, string> Diagnostics = new Dictionary<string, string>();
    private readonly ConcurrentDictionary<string, byte> active = new ConcurrentDictionary<string, byte>();
    private readonly CancellationTokenSource closing = new CancellationTokenSource();
    internal void Add(BenchAdapter a)
    {
        if (!BenchJson.Identifier(a.Id))
            throw new InvalidDataException(Ui.T("Недопустимое имя адаптера."));
        Drivers.Add(a.Id, a);
    }

    internal async Task<AdapterReply> Call(BenchAdapter a, AdapterRequest r)
    {
        string key = a.Id + "/" + (r.Device ?? "*");
        if (!active.TryAdd(key, 0))
            return new AdapterReply { State = "busy", OperationInProgress = true, Detail = Ui.T("Предыдущая операция ещё выполняется.") };
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        int limit = a.Deadline(r.Op);
        var job = Task.Run(() =>
        {
            try
            {
                var result = a.Dispatch(r, cancel.Token);
                if (result == null || result.Version != 1 || !new[]
                {
                    "ready",
                    "busy",
                    "unknown",
                    "offline",
                    "timeout",
                    "locked",
                    "error"
                }.Contains(result.State))
                    throw new InvalidDataException(Ui.T("Неверный ответ адаптера."));
                if (result.Devices != null)
                {
                    if (result.Devices.Count > 512 || result.Devices.Select(d => d.Id).Distinct().Count() != result.Devices.Count)
                        throw new InvalidDataException(Ui.T("Повтор идентификатора устройства."));
                    foreach (var d in result.Devices)
                    {
                        if (d.Adapter != a.Id)
                            throw new InvalidDataException(Ui.T("Чужой идентификатор адаптера."));
                        d.Validate(r.Op == "discover");
                    }
                }

                return result;
            }
            catch (OperationCanceledException)
            {
                return AdapterReply.Fail("timeout", Ui.T("Время ответа истекло."));
            }
            catch (Exception e)
            {
                return AdapterReply.Fail("error", e.GetBaseException().Message);
            }
            finally
            {
                byte unused;
                active.TryRemove(key, out unused);
            }
        });
        if (await Task.WhenAny(job, Task.Delay(limit, closing.Token)).ConfigureAwait(false) == job)
        {
            cancel.Dispose();
            return await job.ConfigureAwait(false);
        }

        cancel.Cancel();
        var cleanup = job.ContinueWith(t => cancel.Dispose(), TaskScheduler.Default);
        GC.KeepAlive(cleanup);
        return AdapterReply.Fail("timeout", Ui.T("Адаптер не ответил за ") + (limit / 1000.0).ToString("0.#") + Ui.T(" с."));
    }

    internal async Task<List<BenchDevice>> Scan()
    {
        var scans = Drivers.Values.Select(async a =>
        {
            var result = await Call(a, new AdapterRequest { Op = "discover" }).ConfigureAwait(false);
            lock (Diagnostics)
                Diagnostics[a.Id] = result.Ok ? (result.Detail == "" ? Ui.T("Готов") : result.Detail) : BenchNames.State(result.State) + " · " + result.Detail;
            if (!result.Ok || result.Devices == null)
                return new BenchDevice[0];
            var records = await Task.WhenAll(result.Devices.Select(async found =>
            {
                if (!found.Ready)
                    return found;
                var caps = await Call(a, new AdapterRequest { Op = "get_capabilities", Device = found.Id }).ConfigureAwait(false);
                var d = caps.Devices == null ? null : caps.Devices.SingleOrDefault(v => v.Id == found.Id);
                if (caps.Ok && d != null)
                    return d;
                found.Health = caps.State == "busy" ? "busy" : "error";
                found.Detail = caps.Detail;
                found.Zones.Clear();
                return found;
            })).ConfigureAwait(false);
            return records;
        }).ToArray();
        return (await Task.WhenAll(scans).ConfigureAwait(false)).SelectMany(group => group).ToList();
    }

    public void Dispose()
    {
        closing.Cancel();
    }
}

// An explicitly selected executable receives one bounded JSON request on stdin. It exits after its reply.
internal class ProcessBench : BenchAdapter
{
    private readonly string id, path, arguments;
    private readonly bool builtin;
    private readonly RamSession memory;
    private readonly ConcurrentDictionary<string, BenchDevice> cache = new ConcurrentDictionary<string, BenchDevice>();
    internal override string Id
    {
        get
        {
            return id;
        }
    }

    internal ProcessBench(string key, string exe, bool native = false, RamSession ram = null)
    {
        id = key;
        path = Path.GetFullPath(exe);
        builtin = native;
        memory = ram;
        arguments = native ? "--native-adapter" : "--blackout-adapter-v1";
        if (!native && (new Uri(path).IsUnc || new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network || !String.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)))
            throw new IOException(Ui.T("Для адаптера требуется EXE на локальном диске."));
    }

    internal override int Deadline(string op)
    {
        return builtin && op != "discover" && op != "get_capabilities" ? 60000 : builtin ? 18000 : 6000;
    }

    internal override AdapterReply Discover(CancellationToken t)
    {
        var r = Run(new AdapterRequest { Op = "discover" }, t);
        if (builtin && r.Ok && r.Devices != null)
        {
            cache.Clear();
            foreach (var d in r.Devices)
                cache[d.Id] = d;
        }

        return r;
    }

    internal override AdapterReply GetCapabilities(string key, CancellationToken t)
    {
        BenchDevice d;
        if (builtin && cache.TryGetValue(key, out d))
            return new AdapterReply
            {
                Devices = new List<BenchDevice>
                {
                    d
                }
            };
        return Run(new AdapterRequest { Op = "get_capabilities", Device = key }, t);
    }

    private AdapterReply Write(AdapterRequest r, CancellationToken t)
    {
        BenchDevice d;
        if (builtin && cache.TryGetValue(r.Device, out d) && d.RequiresMemoryAccess)
            return memory == null ? AdapterReply.Fail("locked", Ui.T("Для записи на эти модули требуется доступ к памяти."))
                : memory.Use(RamLightCommand.From(d, r), false, t);
        return Run(r, t);
    }
    internal override AdapterReply ApplyState(AdapterRequest r, CancellationToken t) { return Write(r, t); }
    internal override AdapterReply Stop(AdapterRequest r, CancellationToken t)
    {
        return Write(r, t);
    }

    internal override AdapterReply Restore(AdapterRequest r, CancellationToken t)
    {
        return Write(r, t);
    }

    internal override AdapterReply HealthCheck(string key, CancellationToken t)
    {
        return Run(new AdapterRequest { Op = "health_check", Device = key }, t);
    }

    private AdapterReply Run(AdapterRequest r, CancellationToken token)
    {
        var info = new ProcessStartInfo(path, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            WorkingDirectory = Path.GetDirectoryName(path)
        };
        using (var process = Process.Start(info))
        using (token.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }))
        {
            try
            {
                var input = BenchJson.Bytes(r);
                if (input.Length > 6 * 1024 * 1024)
                    throw new IOException(Ui.T("Запрос превышает 6 МБ."));
                var output = Task.Run(() => Bounded(process.StandardOutput.BaseStream, 4 * 1024 * 1024));
                process.StandardInput.BaseStream.Write(input, 0, input.Length);
                process.StandardInput.Close();
                byte[] bytes = output.GetAwaiter().GetResult();
                process.WaitForExit();
                token.ThrowIfCancellationRequested();
                if (bytes.Length == 0)
                    throw new IOException(Ui.T("Адаптер завершился без ответа."));
                return BenchJson.Read<AdapterReply>(bytes);
            }
            finally
            {
                if (!process.HasExited)
                    try
                    {
                        process.Kill();
                    }
                    catch (InvalidOperationException)
                    {
                    }
            }
        }
    }

    internal static byte[] Bounded(Stream input, int limit)
    {
        var buffer = new byte[8192];
        int count;
        using (var result = new MemoryStream())
        {
            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (result.Length + count > limit)
                    throw new InvalidDataException(Ui.T("Слишком большой ответ."));
                result.Write(buffer, 0, count);
            }

            return result.ToArray();
        }
    }
}
