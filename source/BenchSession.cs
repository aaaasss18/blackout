// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

internal sealed class Endpoint
{
    internal BenchDevice Device;
    internal ZoneCaps Zone;
    internal string Key
    {
        get
        {
            return Device.Key + "/" + Zone.Id;
        }
    }
}

internal sealed class MapIssue
{
    internal string Source, Message, Target;
    internal bool New;
}

internal sealed class TransferReceipt
{
    internal string DeviceKey, State, Detail;
    internal BenchDevice Device;
    internal string DisplayDetail { get { return Device == null || Device.Adapter == "native" || Device.Adapter == "sim" ? Ui.Diagnostic(Detail) : Detail; } }
    internal int Zones;
    internal DateTime Time = DateTime.Now;
    internal bool Ok { get { return State == "sent" || State == "same"; } }
    internal string Describe()
    {
        string state = State == "sent" ? Ui.T("передано") : State == "same" ? Ui.T("без изменений") : State == "pending" ? Ui.T("идёт передача") : BenchNames.State(State);
        return Device == null ? DisplayDetail : Device.DisplayName + " · " + state + (Ok || String.IsNullOrEmpty(Detail) ? "" : " · " + DisplayDetail);
    }
}

internal sealed class BenchSession
{
    internal BenchProfile Profile;
    internal List<BenchDevice> Devices = new List<BenchDevice>();
    internal readonly Dictionary<string, Endpoint> Endpoints = new Dictionary<string, Endpoint>();
    private readonly List<BenchProfile> undo = new List<BenchProfile>(), redo = new List<BenchProfile>();
    private readonly Dictionary<string, BenchValue> last = new Dictionary<string, BenchValue>(), previous = new Dictionary<string, BenchValue>();
    private readonly Dictionary<string, string> images = new Dictionary<string, string>(), previousImages = new Dictionary<string, string>();
    private readonly SemaphoreSlim applying = new SemaphoreSlim(1, 1);
    private readonly HashSet<string> trusted = new HashSet<string>();
    private readonly Dictionary<string, TransferReceipt> receipts = new Dictionary<string, TransferReceipt>();
    internal event Action<TransferReceipt> Transferring;
    internal TransferReceipt Receipt(BenchDevice d)
    {
        lock (last) { TransferReceipt v; return receipts.TryGetValue(d.Key, out v) ? v : null; }
    }
    private TransferReceipt Report(BenchDevice d, string state, string detail, int count)
    {
        var receipt = new TransferReceipt { DeviceKey = d.Key, Device = d, State = state, Detail = detail, Zones = count };
        lock (last) receipts[d.Key] = receipt;
        if (Transferring != null) Transferring(receipt);
        return receipt;
    }
    internal bool Matches(Endpoint e, BenchValue value, string image)
    {
        lock (last)
            return trusted.Contains(e.Key) && value.SameOutput(last[e.Key], e.Zone, image, images[e.Key]);
    }
    internal bool EditedSinceSend(BenchDevice device)
    {
        lock (last)
            return Profile.Lights.Any(l => {
                var e = Resolve(l);
                return e != null && e.Device.Key == device.Key && trusted.Contains(e.Key)
                    && !l.Value.SameOutput(last[e.Key], e.Zone, Profile.Image, images[e.Key]);
            });
    }
    private string loadedImage;
    private byte[] imageBytes;
    internal bool CanUndo
    {
        get
        {
            return undo.Count > 0;
        }
    }
    internal bool CanRestore { get { lock(last) return Endpoints.Values.Any(e => e.Device.Ready && previous.ContainsKey(e.Key)); } }

    internal bool CanRedo
    {
        get
        {
            return redo.Count > 0;
        }
    }

    internal List<BenchDevice> ActiveEffects()
    {
        lock (last)
            return Endpoints.Values.Where(e => e.Device.Ready && trusted.Contains(e.Key) && last[e.Key].Mode != "Off" && last[e.Key].Mode != "Solid" && last[e.Key].Mode != "Picture").Select(e => e.Device).Distinct().ToList();
    }

    internal async Task<List<string>> CheckEffects(AdapterHub hub)
    {
        var changes = new List<string>();
        var jobs = ActiveEffects().Select(async d =>
        {
            BenchAdapter a;
            if (!hub.Drivers.TryGetValue(d.Adapter, out a))
                return;
            var r = await hub.Call(a, new AdapterRequest { Op = "health_check", Device = d.Id });
            if (r.Ok || r.OperationInProgress)
                return;
            d.Health = r.State == "offline" ? "offline" : r.State == "busy" ? "busy" : "error";
            d.Detail = r.Detail;
            lock (last) foreach (var zone in d.Zones) trusted.Remove(d.Key + "/" + zone.Id);
            lock (changes)
                changes.Add(d.DisplayName + " · " + BenchNames.State(r.State) + " · " + r.Detail);
        }).ToArray();
        await Task.WhenAll(jobs);
        return changes;
    }

    internal void Inventory(List<BenchDevice> devices)
    {
        lock (last) { trusted.Clear(); receipts.Clear(); }
        Devices = devices;
        Endpoints.Clear();
        foreach (var d in devices)
            foreach (var z in d.Zones)
            {
                var e = new Endpoint
                {
                    Device = d,
                    Zone = z
                };
                Endpoints.Add(e.Key, e);
            }
    }

    internal BenchProfile Preset(int n)
    {
        var template = StudioScene.Preset(n);
        var p = new BenchProfile
        {
            Name = template.Name, StockName = template.Name
        };
        foreach (var e in Endpoints.Values.Where(e => e.Device.Ready))
        {
            var l = Link(e);
            RigZone role;
            var v = BenchValue.From(template[BenchNames.Role(l.Role, out role) ? role : RigZone.Header1]);
            v.Fit(e.Zone);
            l.Value = v;
            p.Lights.Add(l);
        }

        return p;
    }

    internal static BenchLink Link(Endpoint e)
    {
        var v = new BenchValue
        {
            Mode = "Off",
            Level = 100
        };
        v.Fit(e.Zone);
        return new BenchLink
        {
            Source = e.Device.Key,
            Zone = e.Zone.Id,
            Label = e.Zone.Name,
            Role = e.Zone.Role ?? "External",
            Value = v,
            Capabilities = e.Zone
        };
    }

    internal void Open(BenchProfile p, bool remember = true)
    {
        p.Validate();
        if (remember && Profile != null)
            Checkpoint();
        else
        {
            undo.Clear();
            redo.Clear();
        }

        Profile = p.Copy();
    }

    internal void Checkpoint()
    {
        if (Profile == null)
            return;
        if (undo.Count == 48)
            undo.RemoveAt(0);
        undo.Add(Profile.Copy());
        redo.Clear();
    }

    internal void ForgetSceneHistory(string name)
    {
        undo.RemoveAll(p=>p.Name==name);
        redo.RemoveAll(p=>p.Name==name);
    }

    internal bool Travel(bool forward)
    {
        var from = forward ? redo : undo;
        var to = forward ? undo : redo;
        if (from.Count == 0)
            return false;
        to.Add(Profile.Copy());
        Profile = from[from.Count - 1];
        from.RemoveAt(from.Count - 1);
        return true;
    }

    internal Endpoint Resolve(BenchLink l)
    {
        Endpoint e;
        if (l == null || l.Binding == "skip" || !Endpoints.TryGetValue(l.Binding ?? l.Key, out e) || !e.Device.Ready)
            return null;
        return e;
    }

    internal List<MapIssue> Issues()
    {
        var issues = new List<MapIssue>();
        var used = new HashSet<string>();
        foreach (var l in Profile.Lights)
        {
            if (l.Binding == "skip")
                continue;
            var e = Resolve(l);
            string reason = e == null ? Ui.T("Устройство отсутствует или недоступно") : Compatibility(l, e);
            if (e != null && !used.Add(e.Key))
                reason = Ui.T("Зона уже сопоставлена с другой записью");
            if (reason != null)
                issues.Add(new MapIssue { Source = l.Key, Message = l.DisplayLabel + " · " + reason });
        }

        foreach (var e in Endpoints.Values.Where(x => x.Device.Ready && !used.Contains(x.Key) && !Profile.Ignored.Contains(x.Key)))
            issues.Add(new MapIssue { Target = e.Key, Message = Ui.T("Новое устройство · ") + e.Device.DisplayName + " / " + e.Device.DisplayZone(e.Zone), New = true });
        return issues;
    }

    internal void Bind(BenchLink source, Endpoint target)
    {
        if (target != null)
        {
            if (!target.Device.Ready || Compatibility(source, target) != null)
                throw new InvalidDataException(Ui.T("Возможности зоны не совпадают с профилем."));
            if (Profile.Lights.Any(l => l != source && Resolve(l) != null && Resolve(l).Key == target.Key))
                throw new InvalidDataException(Ui.T("Зона уже используется."));
        }

        Checkpoint();
        source.Binding = target == null ? "skip" : target.Key;
    }

    internal static string Compatibility(BenchLink source, Endpoint e)
    {
        string problem = source.Value.Incompatible(e.Zone);
        if (problem != null)
            return problem;
        if (source.Capabilities != null)
        {
            var prev = source.Capabilities.Mode(source.Value.Mode);
            var current = e.Zone.Mode(source.Value.Mode);
            if (prev != null && prev.Color && !current.Color)
                return Ui.T("нет управления цветом");
            if (source.Capabilities.Format == "Display" && e.Zone.Format != "Display")
                return Ui.T("требуется экран");
        }

        return null;
    }

    internal void UseKnownBindings(BenchProfile p, IDictionary<string, string> known)
    {
        var taken = new HashSet<string>(p.Lights.Where(l => l.Binding != "skip" && Endpoints.ContainsKey(l.Binding ?? l.Key)).Select(l => l.Binding ?? l.Key));
        foreach (var l in p.Lights)
        {
            string target;
            Endpoint ep;
            if (l.Binding != null || Endpoints.ContainsKey(l.Key) || !known.TryGetValue(l.Key, out target) || !Endpoints.TryGetValue(target, out ep) || !ep.Device.Ready || taken.Contains(target) || Compatibility(l, ep) != null)
                continue;
            l.Binding = target;
            taken.Add(target);
        }
    }

    internal void AcceptNew(Endpoint e, bool add)
    {
        Checkpoint();
        if (add)
        {
            var old = Profile.Get(e.Key);
            if (old == null)
                Profile.Lights.Add(Link(e));
            else
                old.Binding = null;
            Profile.Ignored.Remove(e.Key);
        }
        else if (!Profile.Ignored.Contains(e.Key))
            Profile.Ignored.Add(e.Key);
    }

    internal BenchProfile SentPreview(string selected)
    {
        var snapshot=new BenchProfile {Name=Profile.Name,StockName=Profile.StockName};
        lock(last)
        {
            foreach(var link in Profile.Lights)
            {
                var e=Resolve(link);
                if(e==null || !trusted.Contains(e.Key))continue;
                var copy=link.Copy();
                copy.Value=last[e.Key].Copy();
                snapshot.Lights.Add(copy);
            }
            var screen=snapshot.Lights.Where(l=>l.Role=="Screen").OrderBy(l=>l.Key==selected?1:0).LastOrDefault();
            if(screen!=null && screen.Value.Mode=="Picture")snapshot.Image=images[Resolve(screen).Key];
        }
        return snapshot;
    }

    internal StudioScene View(string selected = null,BenchProfile displayed=null)
    {
        var profile=displayed??Profile;
        var scene = StudioScene.Preset(3);
        scene.Name = profile.Name;
        if (profile.Image != loadedImage)
        {
            loadedImage = profile.Image;
            imageBytes = loadedImage == null ? null : Convert.FromBase64String(loadedImage);
        }

        scene.Image = imageBytes;
        foreach (var l in profile.Lights.OrderBy(l => l.Key == selected ? 1 : 0))
        {
            RigZone z;
            if (!BenchNames.Role(l.Role, out z))
            {
                if (l.Key != selected)
                    continue;
                z = RigZone.Header1;
            }

            LightMode mode;
            if (!Enum.TryParse(l.Value.Mode, out mode))
                mode = LightMode.Solid;
            var v = l.Value;
            int rgb = BenchColors.Rgbw(v.Rgb,v.White);
            scene.Styles[(int)z] = new LightStyle
            {
                Mode = v.Level == 0 ? LightMode.Off : mode,
                Rgb = rgb,
                Level = v.Level,
                Speed = v.Speed,
                Reverse = v.Reverse,
                Rotation = v.Rotation
            };
        }

        return scene;
    }

    internal async Task<List<string>> Send(AdapterHub hub, string op, IEnumerable<BenchLink> selection, bool persist = false, CancellationToken token = default(CancellationToken), bool partial = false)
    {
        var results = await SendReport(hub, op, selection, persist, token, partial);
        return results.Select(r => r.Describe()).ToList();
    }

    internal async Task<List<TransferReceipt>> SendReport(AdapterHub hub, string op, IEnumerable<BenchLink> selection, bool persist = false, CancellationToken token = default(CancellationToken), bool partial = false, bool force = false)
    {
        var notes = new List<TransferReceipt>();
        if (!await applying.WaitAsync(0))
        {
            notes.Add(new TransferReceipt { State = "busy", Detail = Ui.T("Предыдущая передача ещё выполняется.") });
            return notes;
        }
        try
        {
            var chosen = selection.ToArray();
            if (op != "stop" && Issues().Any(i => !partial || chosen.Any(l => i.Source == l.Key)))
            {
                notes.Add(new TransferReceipt { State = "error", Detail = Ui.T("Проверь сопоставление устройств перед передачей.") });
                return notes;
            }
            var jobs = new List<Task<List<TransferReceipt>>>();
            foreach (var group in chosen.Select(l => new { Link = l, Target = Resolve(l) }).Where(x => x.Target != null).GroupBy(x => x.Target.Device.Key))
            {
                token.ThrowIfCancellationRequested();
                var d = group.First().Target.Device;
                var writes = new List<Tuple<ZoneWrite,string>>();
                bool skipUnchanged = !persist && !force && op == "apply_state" && (d.Adapter == "native" || d.Adapter == "sim");
                int unchanged = 0;
                foreach (var item in group)
                {
                    var e = item.Target;
                    var v = item.Link.Value.Copy();
                    string image=Profile.Image;
                    if (op == "stop")
                    {
                        if (e.Zone.Mode("Off") == null)
                        {
                            notes.Add(Report(d, "error", e.Device.DisplayZone(e.Zone) + Ui.T(" · выключение недоступно"), 1));
                            continue;
                        }
                        v.Mode = "Off";
                        v.Fit(e.Zone);
                    }
                    if (op == "restore")
                    {
                        BenchValue prior;
                        lock (last)
                        {
                            previous.TryGetValue(e.Key, out prior);
                            if (prior != null && prior.Mode == "Picture") previousImages.TryGetValue(e.Key, out image);
                        }
                        if (prior == null)
                        {
                            notes.Add(Report(d, "error", e.Device.DisplayZone(e.Zone) + Ui.T(" · нет предыдущей передачи"), 1));
                            continue;
                        }
                        v = prior.Copy();
                    }
                    if (skipUnchanged && Matches(e, v, image)) { unchanged++; continue; }
                    writes.Add(Tuple.Create(new ZoneWrite { Zone = e.Zone.Id, Value = v },v.Mode=="Picture"?image:null));
                }
                if (writes.Count == 0)
                {
                    if (unchanged > 0) notes.Add(Report(d, "same", Ui.T("Эти настройки уже переданы в текущем сеансе."), unchanged));
                    continue;
                }
                jobs.Add(SendDevice(hub,d,op,writes,persist,token));
            }
            foreach(var result in await Task.WhenAll(jobs))notes.AddRange(result);
            foreach(var accepted in notes.Where(n=>n.Ok && n.DeviceKey!=null).GroupBy(n=>n.DeviceKey).Where(g=>g.Count()>1).ToArray())
            {
                var d=accepted.First().Device;
                var all=accepted.ToArray();
                notes.RemoveAll(n=>all.Contains(n));
                notes.Add(Report(d,all.Any(n=>n.State=="sent")?"sent":"same",all.Last().Detail,all.Sum(n=>n.Zones)));
            }
            foreach (var mixed in notes.Where(n => n.DeviceKey != null).GroupBy(n => n.DeviceKey).Where(g => g.Count() > 1 && g.Any(n => !n.Ok)).ToArray())
            {
                var d = Devices.First(dev => dev.Key == mixed.Key);
                var firstError = mixed.First(n => !n.Ok);
                int accepted = mixed.Where(n => n.Ok).Sum(n => n.Zones);
                string reason = String.Join(" / ", mixed.Where(n => !n.Ok).Select(n => n.Detail));
                notes.RemoveAll(n => n.DeviceKey == mixed.Key);
                notes.Add(Report(d, firstError.State, (accepted > 0 ? Ui.T("Принято зон: ") + accepted + ". " : "") + reason, mixed.Sum(n => n.Zones)));
            }
            if (notes.Count == 0) notes.Add(new TransferReceipt { State = "offline", Detail = Ui.T("Нет доступных устройств.") });
            return notes;
        }
        finally { applying.Release(); }
    }

    private async Task<List<TransferReceipt>> SendDevice(AdapterHub hub,BenchDevice device,string op,List<Tuple<ZoneWrite,string>> writes,bool persist,CancellationToken token)
    {
        var results=new List<TransferReceipt>();
        // A request holds one image. Restore may contain different files for different LCD zones.
        var pictures=writes.Where(w=>w.Item1.Value.Mode=="Picture").Select(w=>w.Item2).Distinct(StringComparer.Ordinal).ToArray();
        if(pictures.Length==0)pictures=new string[]{null};
        for(int i=0;i<pictures.Length;i++)
        {
            string image=pictures[i];
            var zones=writes.Where(w=>w.Item1.Value.Mode=="Picture"?w.Item2==image:i==0).Select(w=>w.Item1).ToList();
            var reply=await SendGroup(hub,device,new AdapterRequest {Op=op,Device=device.Id,Zones=zones,Image=image,Persist=persist},token);
            results.Add(reply);
            if(!reply.Ok)break;
        }
        return results;
    }

    private async Task<TransferReceipt> SendGroup(AdapterHub hub, BenchDevice d, AdapterRequest r, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Report(d, "pending", Ui.T("Ожидание ответа контроллера"), r.Zones.Count);
        AdapterReply reply;
        try
        {
            BenchAdapter.ValidateWrite(d, r);
            reply = await hub.Call(hub.Drivers[d.Adapter], r);
        }
        catch (Exception ex) { reply = AdapterReply.Fail("error", ex.Message); }
        if (!reply.Ok)
        {
            if (reply.State != "locked") d.Detail = reply.Detail;
            if (reply.State == "offline" || reply.State == "busy") d.Health = reply.State;
            if (reply.State == "timeout") d.Health = "error";
            lock (last) foreach (var z in d.Zones) trusted.Remove(d.Key + "/" + z.Id);
        }
        else lock (last)
            foreach (var w in r.Zones)
            {
                string key = d.Key + "/" + w.Zone;
                var zone = d.Zones.First(z => z.Id == w.Zone);
                BenchValue prior;
                if (last.TryGetValue(key, out prior) && !w.Value.SameOutput(prior, zone, r.Image, images[key]))
                {
                    previous[key] = prior;
                    previousImages[key] = images[key];
                }
                last[key] = w.Value.Copy();
                images[key] = r.Image;
                trusted.Add(key);
            }
        return Report(d, reply.Ok ? "sent" : reply.State, reply.Detail, r.Zones.Count);
    }
}
