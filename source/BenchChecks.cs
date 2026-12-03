// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

internal static class BenchChecks
{
    internal static void Assert(bool yes, string why)
    {
        if (!yes)
            throw new InvalidOperationException("FAIL " + why);
    }

    internal static void Pass(string why)
    {
        Console.WriteLine("PASS " + why);
    }

    internal static int Run(string path)
    {
        Task.Run((Func<Task>)ModelTests).GetAwaiter().GetResult();
        if (Application.Current == null)
            new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
        CheckCaseClearance();
        BenchFidelityChecks.ImageAndColors();
        CoolingChecks.Run();
        BenchToolsChecks.CoolingPresets();
        BenchToolsChecks.LibraryFiles();
        var sim = new Simulator();
        using (var hub = new AdapterHub())
        {
            hub.Add(sim);
            var data = Task.Run(() => hub.Scan()).GetAwaiter().GetResult();
            var window = new BenchWindow(true);
            window.Hub = hub;
            window.Initialize(data, true);
            window.CheckLayout(path);
            window.Close();
        }

        return 0;
    }

    private static double DeckAt(RigMesh mesh, double x, double z, double ceiling = -1.3)
    {
        double top = Double.NegativeInfinity;
        foreach (var part in mesh.Model.Children.OfType<GeometryModel3D>().Where(m => !mesh.Picking.ContainsKey(m)))
        {
            var surface = (MeshGeometry3D)part.Geometry;
            var indices = surface.TriangleIndices;
            for (int i = 0; i < indices.Count; i += 3)
            {
                var a = part.Transform.Transform(surface.Positions[indices[i]]);
                var b = part.Transform.Transform(surface.Positions[indices[i+1]]);
                var c = part.Transform.Transform(surface.Positions[indices[i+2]]);
                if (a.Y > ceiling || a.Y <= top || Math.Abs(a.Y-b.Y) > .0001 || Math.Abs(a.Y-c.Y) > .0001) continue;
                Func<Point3D,Point3D,double> side = (p,q) => (q.X-p.X)*(z-p.Z)-(q.Z-p.Z)*(x-p.X);
                double u=side(a,b), v=side(b,c), w=side(c,a);
                if (Math.Abs(u+v+w) > .0001 && (Math.Min(u,Math.Min(v,w)) >= -.00001 || Math.Max(u,Math.Max(v,w)) <= .00001)) top=a.Y;
            }
        }
        return top;
    }

    private static void CheckCaseClearance()
    {
        for (int quality=0; quality<3; quality++)
        {
            var mesh = new RigMesh(quality);
            double deck=DeckAt(mesh,-1.06,-.59);
            double pcb=mesh.Bounds(RigZone.Board).Y, header=mesh.Bounds(RigZone.Header3).Y;
            Assert(!Double.IsInfinity(deck) && Math.Min(pcb,header)-deck >= .07,
                String.Format(System.Globalization.CultureInfo.InvariantCulture,"motherboard and bottom header above PSU shroud (PCB {0:F3}, header {1:F3}, deck {2:F3})",pcb,header,deck));
            Assert(DeckAt(mesh,1.24,.59)<deck-.10, "GPU power cable passes through an opening in the deck");
            Assert(DeckAt(mesh,1.45,.68,2.019)>1.99, "top I/O must sit on sheet metal");
            Assert(DeckAt(mesh,1.46,.72,-2.28)>RigMesh.FloorY+.15, "chassis floor must support the feet");
            Assert(mesh.Bounds(RigZone.Gpu).X < -1.98, "graphics bracket must reach the rear I/O opening");
            var firstDimm=mesh.Bounds(RigZone.Ram1);
            var secondDimm=mesh.Bounds(RigZone.Ram2);
            Assert(firstDimm.X+firstDimm.SizeX<secondDimm.X && firstDimm.SizeY==secondDimm.SizeY,"two seated DIMMs do not intersect");
            foreach (var zone in new[]{RigZone.Header1,RigZone.Header2,RigZone.Header3})
                Assert(mesh.Bounds(zone).Z<=-.724, "ARGB header socket must contact the PCB: "+zone);
            var rear=new FanPart(FanBank.Exhaust,0);
            mesh.MoveFan(rear,30,.2);
            double phase=mesh.FanAngle(rear);
            var near=mesh.Model.Children.OfType<GeometryModel3D>().Sum(m=>((MeshGeometry3D)m.Geometry).TriangleIndices.Count);
            mesh.SetFanScale(40);
            var far=mesh.Model.Children.OfType<GeometryModel3D>().Sum(m=>((MeshGeometry3D)m.Geometry).TriangleIndices.Count);
            mesh.SetFanScale(110);
            Assert(far<near && phase==mesh.FanAngle(rear) && near==mesh.Model.Children.OfType<GeometryModel3D>().Sum(m=>((MeshGeometry3D)m.Geometry).TriangleIndices.Count),
                "reversible rotor detail keeps the current rotation phase");
        }
        Assert(RigView.FrameRate(1,false,false)==30 && RigView.FrameRate(1,false,true)==60 && RigView.FrameRate(0,false,true)==30,
            "balanced live rotor animation uses display-rate frames and economy caps it at 30");
        Pass("clearance of the textured PCB, bottom header and cable entry, RPM cadence and reversible rotor detail");
    }

    private static async Task ModelTests()
    {
        var sim = new Simulator();
        using (var hub = new AdapterHub())
        {
            hub.Add(sim);
            var s = new BenchSession();
            var items = await hub.Scan();
            s.Inventory(items);
            s.Open(s.Preset(2));
            var bar = s.Profile.Lights.Single(l => l.Source == "sim/bar");
            var strip = s.Profile.Lights.Single(l => l.Source == "sim/strip");
            Assert(s.Resolve(bar).Zone.LedCount == 1 && !s.Resolve(bar).Zone.Individual, "whole-color only");
            Pass("single whole-device colour");
            var ram = s.Profile.Lights.Where(l => l.Source == "sim/memory").ToArray();
            Assert(ram.Length == 2, "two independent zones");
            ram[0].Value.Rgb = 0x123456;
            ram[1].Value.Rgb = 0x654321;
            Assert(s.Resolve(bar).Zone.Mode("Solid").Brightness == false && bar.Value.Level == 100, "fixed level");
            Pass("multiple zones and fixed brightness");
            strip.Value.Mode = "Solid";
            strip.Value.White = 17;
            strip.Value.Pixels = new List<PixelValue>
            {
                new PixelValue
                {
                    Index = 11,
                    Rgb = 0x123ABC,
                    White = 92
                }
            };
            var sent = await s.Send(hub, "apply_state", s.Profile.Lights);
            Assert(sent.Count == 5 && sim.Sent.Count == 6 && sim.Sent[strip.Key].Pixels[0].Index == 11 && sim.Sent[strip.Key].Pixels[0].White == 92 && sim.Sent[ram[0].Key].Rgb != sim.Sent[ram[1].Key].Rgb, "RGBW and multi apply");
            Pass("individual LED index, independent RGBW channels and simultaneous devices");
            ram[0].Value.Mode = "Breath";
            ram[0].Value.Fit(s.Resolve(ram[0]).Zone);
            await s.Send(hub, "apply_state", new[] { ram[0] });
            sim.Devices.Single(d => d.Id == "memory").Health = "offline";
            var alerts = await s.CheckEffects(hub);
            Assert(alerts.Any(m => m.Contains("Отключено")) && s.Resolve(ram[0]) == null, "disconnect after effect acknowledgement");
            sim.Devices.Single(d => d.Id == "memory").Health = "ready";
            s.Inventory(await hub.Scan());
            ram[0].Value.Mode = "Solid";
            ram[0].Value.Fit(s.Resolve(ram[0]).Zone);
            var unknown = items.Single(d => d.Health == "unknown");
            Assert(!s.Profile.Lights.Any(l => l.Source == unknown.Key) && !(await hub.Call(sim, new AdapterRequest { Op = "apply_state", Device = unknown.Id })).Ok, "unknown writes");
            Pass("unknown device is visible and never receives light commands");
            var high = bar.Copy();
            high.Value.Level = 60;
            Assert(high.Value.Incompatible(s.Resolve(bar).Zone) != null, "no brightness acceptance");
            var prior = ram[0].Value.Rgb;
            ram[0].Value.Rgb = 0xFFFF40;
            await s.Send(hub, "apply_state", new[] { ram[0] });
            await s.Send(hub, "restore", new[] { ram[0] });
            Assert(sim.Sent[ram[0].Key].Rgb == prior, "adapter restore");
            await s.Send(hub, "stop", new[] { bar, strip });
            Assert(sim.Sent[bar.Key].Mode == "Off" && sim.Sent[strip.Key].Pixels == null, "stop");
            Pass("adapter stop and restore");
            sim.Limit = 140;
            sim.Hung = "bar";
            var timer = Stopwatch.StartNew();
            var result = await s.Send(hub, "apply_state", new[] { bar, ram[1] });
            Assert(result.Any(n => n.Contains("истекло")) && result.Any(n => n.EndsWith("передано")) && timer.ElapsedMilliseconds < 1750, "adapter timeout isolation");
            sim.Hung = null;
            Pass("unresponsive adapter times out while an independent device completes");
            ram[0].Value.Mode = "Chase";
            ram[0].Value.Fit(s.Resolve(ram[0]).Zone);
            sim.Unplug = "memory";
            result = await s.Send(hub, "apply_state", new[] { ram[0] }, partial: true);
            Assert(result.Single().Contains("Отключено") && s.Resolve(ram[0]) == null, "disconnect");
            Pass("disconnect during an effect is visible");
            var bdev = sim.Devices.Single(x => x.Id == "bar");
            bdev.Health = "busy";
            var blocked = await hub.Call(sim, new AdapterRequest { Op = "apply_state", Device = "bar" });
            Assert(blocked.State == "busy", "ownership");
            Pass("busy controller declines writes");
            sim.Unplug = null;
            sim.Limit = 1200;
            sim.Devices.Single(x => x.Id == "memory").Health = "ready";
            bdev.Health = "ready";
            var refreshed = await hub.Scan();
            if (refreshed.Any(d => d.Id == "bar" && !d.Ready))
            {
                await Task.Delay(80);
                refreshed = await hub.Scan();
            }

            Assert(refreshed.Count(d => d.Ready) == 5, "health recovery " + String.Join(",", refreshed.Select(d => d.Id + "=" + d.Health + " " + d.Detail)));
            s.Inventory(refreshed);
            s.Open(s.Preset(0));
            var memory = s.Profile.Lights.First(l => l.Source == "sim/memory");
            var old = s.Resolve(memory);
            var key = old.Key;
            s.Inventory(refreshed.Where(d => d.Id != "memory").Reverse().ToList());
            Assert(s.Issues().Any(i => i.Source == memory.Key), "missing map");
            int before = sim.Sent.Count;
            result = await s.Send(hub, "apply_state", s.Profile.Lights);
            Assert(result.Count == 1 && result[0].Contains("сопоставление") && sim.Sent.Count == before, "no unsafe writes");
            var alt = BenchJson.Read<BenchDevice>(BenchJson.Bytes(old.Device));
            alt.Id = "other-memory";
            s.Inventory(s.Devices.Concat(new[] { alt }).ToList());
            foreach (var l in s.Profile.Lights.Where(l => l.Source == "sim/memory"))
                s.Bind(l, s.Endpoints[alt.Key + "/" + l.Zone]);
            Assert(s.Issues().Count == 0 && s.Resolve(memory).Key != key, "manual mapping: " + String.Join(" | ", s.Issues().Select(i => i.Message)));
            s.Profile.Route.Add(memory.Key);
            var encoded = BenchJson.Read<BenchProfile>(BenchJson.Bytes(s.Profile));
            encoded.Validate();
            s.Open(encoded);
            Assert(s.Profile.Route.Count == 1 && s.Profile.Lights.Any(l => l.Binding != null) && s.Issues().Count == 0, "mapping persistence");
            Pass("portable profile, missing devices, reversed discovery, explicit compatible remapping");
            s.Inventory(new List<BenchDevice>());
            s.Open(s.Preset(3));
            Assert(s.Profile.Lights.Count == 0 && s.View() != null && (await s.Send(hub, "apply_state", s.Profile.Lights)).Count == 1, "empty desktop");
            Pass("no hardware: editor, profile and simulator remain available");
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var absent = new OpenRgbAdapter(port);
            hub.Add(absent);
            var mixed = await hub.Scan();
            Assert(mixed.Any(x => x.Adapter == "sim") && hub.Diagnostics["openrgb"].Contains("недоступен"), "OpenRGB absent");
            Pass("OpenRGB absent; other adapters remain operational");
            await OpenRgbChecks.Run();
            await BenchTransferChecks.Run();
            await BenchFidelityChecks.RestorePictures();
        }
    }
}

internal sealed partial class BenchWindow
{
    private static IEnumerable<T> OnScreen<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is T) yield return (T)child;
            foreach (var nested in OnScreen<T>(child)) yield return nested;
        }
    }
    internal void CheckLayout(string path)
    {
        if (path != null)
            Directory.CreateDirectory(path);
        ChooseScene(2);
        Select(Session.Profile.Lights.First(l => l.Role == "Ram1").Key);
        Action<int, int, double, string> render = (w, h, dpi, file) =>
        {
            double u = w * 96 / dpi, v = h * 96 / dpi;
            root.Measure(new Size(u, v));
            root.Arrange(new Rect(0, 0, u, v));
            root.UpdateLayout();
            LayoutStage();
            root.UpdateLayout();
            BenchChecks.Assert(stage.ActualHeight > 48 && command.ActualWidth > 25 && transfer.ActualWidth > 15, "main controls fit " + file);
            var hint = command.TransformToAncestor(root).Transform(new Point());
            BenchChecks.Assert(hint.X >= 0 && hint.X + command.ActualWidth <= u + 1, "command hint fits " + file);
            if (lensOpen && sheetKind == null)
            {
                var origin = Lens.TranslatePoint(new Point(), floating);
                double left = origin.X, top = origin.Y;
                BenchChecks.Assert(left >= 0 && top >= 0 && left + Lens.ActualWidth <= stage.ActualWidth + 1 && top + Lens.ActualHeight <= stage.ActualHeight + 1, "lens fits " + file);
                RigZone role;
                var link = Session.Profile.Get(Selected);
                if (link != null && BenchNames.Role(link.Role, out role))
                {
                    Point p = field.Project(role);
                    BenchChecks.Assert(!new Rect(left, top, Lens.ActualWidth, Lens.ActualHeight).Contains(p), "lens covers optical target " + file);
                }
            }

            if (path != null)
            {
                var bm = new RenderTargetBitmap(w, h, dpi, dpi, PixelFormats.Pbgra32);
                bm.Render(root);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bm));
                using (var f = File.Create(Path.Combine(path, file + ".png")))
                    encoder.Save(f);
            }
        };
        render(1200, 770, 96, "Optical-bench");
        var lensControls = OnScreen<Button>(Lens).Where(key => new[]{"Закрыть линзу","Закрепить линзу","Предыдущий режим","Следующий режим"}.Any(t => AutomationProperties.GetName(key).StartsWith(t))).ToArray();
        BenchChecks.Assert(lensControls.Length == 4 && lensControls.All(key => key.ActualWidth >= 38 && key.ActualHeight >= 38), "lens buttons have 38 DIP hit targets");
        BenchChecks.Assert(new[]{command,transfer,undoKey,redoKey,activity}.All(key => key.ActualHeight >= 38 && AutomationProperties.GetName(key).Length>0), "toolbar and status hit targets and accessible names");
        render(1366, 768, 192, "Optical-200");
        render(1366, 768, 240, "Optical-250");
        var compactInputs=OnScreen<TextBox>(Lens).ToArray();
        BenchChecks.Assert(compactInputs.Length==2 && compactInputs.All(t=>new Rect(0,0,Lens.ActualWidth-12,Lens.ActualHeight)
            .Contains(t.TranslatePoint(new Point(t.ActualWidth,t.ActualHeight),Lens))),
            "HEX and brightness remain visible at 250 percent");
        render(1366, 768, 96, "Optical-1366");
        render(3840, 2160, 240, "Optical-4K");
        render(520, 330, 96, "Optical-small");
        CheckOrbitViews(render, path != null);
        CheckCoolingPage(render);
        BenchChecks.Pass("small window, 1366x768 at 100% and 200%, and 3840x2160 at 250%; target and commands accessible");
        var old = BenchJson.Bytes(Session.Profile);
        var oldColor = Session.Profile.Get(Selected).Value.Rgb;
        PasteZoneColor("#102938");
        BenchChecks.Assert(Session.Profile.Get(Selected).Value.Rgb == 0x102938, "paste HEX into selected zone");
        PasteZoneColor("#108877 W=EE");
        BenchChecks.Assert(Session.Profile.Get(Selected).Value.Rgb == 0x102938, "incompatible white refused");
        PasteZoneColor("bad");
        Undo(false);
        BenchChecks.Assert(Session.Profile.Get(Selected).Value.Rgb == oldColor && BenchJson.Bytes(Session.Profile).SequenceEqual(old), "undo paste as one operation");
        if (rig != null)
        {
            rig.Zoom(.01); BenchChecks.Assert(rig.ZoomPercent == 62, "zoom-out limit");
            rig.Zoom(10); BenchChecks.Assert(rig.ZoomPercent == 235, "zoom-in limit");
            rig.Reset();
        }
        BenchChecks.Pass("accessible control targets, HEX paste and undo, white channel guard and optical zoom range");
        SwitchView(true);
        render(1200, 770, 96, "Optical-schematic");
        BenchChecks.Assert(BenchJson.Bytes(Session.Profile).SequenceEqual(old), "2D mutates scene");
        SwitchView(false);
        BenchChecks.Assert(BenchJson.Bytes(Session.Profile).SequenceEqual(old), "3D mutates scene");
        BenchChecks.Pass("2D and 3D use the same selection, colours, bindings, routes and profile");
        Commands();
        search.Text = "яркость 40";
        BenchChecks.Assert(choices.Count > 0, "typed command absent");
        choices[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(Session.Profile.Get(Selected).Value.Level == 40, "typed command not applied");
        Undo(false);
        BenchChecks.Assert(BenchJson.Bytes(Session.Profile).SequenceEqual(old), "undo");
        Undo(true);
        BenchChecks.Assert(Session.Profile.Get(Selected).Value.Level == 40, "redo");
        var a = Session.Profile.Lights.First(l => l.Role == "Ram1");
        var b = Session.Profile.Lights.First(l => l.Role == "Gpu");
        ToggleRoute();
        Pick(RigZone.Ram1);
        Pick(RigZone.Gpu);
        ToggleRoute();
        BenchChecks.Assert(Session.Profile.Route.SequenceEqual(new[] { a.Key, b.Key }), "on-model route");
        Select(a.Key);
        Lens.TogglePin();
        BenchChecks.Assert(Lens.Pinned, "pin");
        Lens.TogglePin();
        SwitchView(true);
        Select(b.Key);
        BenchChecks.Assert(Session.Profile.Get(Selected) == b, "selection");
        Commands();
        search.Text = "профиль Янтарь";
        BenchChecks.Assert(choices.Count > 0, "profile palette");
        render(683, 384, 96, "Optical-command");
        CloseSheet();
        CloseLens();
        var report = Task.Run(() => Session.SendReport(Hub,"apply_state",new[]{Session.Profile.Lights.First(l=>l.Role=="Gpu"),Session.Profile.Lights.First(l=>l.Role=="Ram1")},partial:true)).GetAwaiter().GetResult();
        BenchChecks.Assert(report.All(r=>r.State=="sent"),"simulator receipt in device picker");
        Diagnostics();
        render(1200,770,96,"Optical-devices");
        var indicator = deviceIndicators["sim/bar"];
        BenchChecks.Assert(AutomationProperties.GetName(indicator).Contains("Команда принята") && indicator.Tag is Button, "accessible acknowledgement");
        var deviceRow = (Button)indicator.Tag;
        BenchChecks.Assert(deviceRow.ActualHeight >= 48,"device row hit area");
        render(1366,768,192,"Optical-devices-200");
        deviceRow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(lensOpen && sheetKind==null && Session.Profile.Get(Selected).Source=="sim/bar","single-zone row goes straight to lens");
        CloseLens();
        BenchChecks.Assert(!lensOpen && !filmTime.IsEnabled && !planTime.IsEnabled, "hidden studio should be idle");
        BenchChecks.Assert(!RigView.WantsFrames(true, true, true, false, false) && !RigView.WantsFrames(false, true, true, true, true) && !RigView.WantsFrames(true, true, false, false, true) && !RigView.WantsFrames(true, false, true, true, true) && RigView.WantsFrames(true, true, true, false, true), "render scheduling");
        SwitchView(false);
        Session.Open(Session.Preset(2), false);
        reels[filmIndex] = Session.Profile.Copy();
        Refresh(false);
        foreach(var note in report) Record(note.Describe);
        ShowTransferResult(report);
        CheckLanguageAndNavigation(render);
        CheckInspection(render);
        CheckNewTools(render);
        var before = BenchJson.Bytes(Session.Profile);
        Fallback("Проверка резервной схемы");
        BenchChecks.Assert(plan != null && rig == null && before.SequenceEqual(BenchJson.Bytes(Session.Profile)), "renderer failure fallback");
        Initialize(new List<BenchDevice>(), false);
        BenchChecks.Assert(Session.Devices.Count == 0 && Session.Profile != null && !transfer.IsEnabled && command.IsEnabled, "startup without physical equipment");
        BenchChecks.Pass("palette, undo/redo, model routes, pin/close, hidden and idle render gating, graphics fallback and empty equipment window");
    }

    private void CheckEnglishControls()
    {
        foreach(var element in OnScreen<FrameworkElement>(root))
        {
            DependencyObject parent=element;
            while(parent!=root && parent!=null)
            {
                var ui=parent as UIElement;
                if(ui!=null && ui.Visibility!=Visibility.Visible) break;
                parent=VisualTreeHelper.GetParent(parent);
            }
            if(parent!=root) continue;
            var label=element as TextBlock;
            var key=element as Button;
            foreach(var t in new[]{label==null?null:label.Text,key==null?null:key.Content as string,
                element.ToolTip as string,AutomationProperties.GetName(element),AutomationProperties.GetHelpText(element)})
                if(t!=null && t!=Ui.RussianName)
                    BenchChecks.Assert(!t.Any(c=>c>='А'&&c<='я' || c=='Ё'||c=='ё'),"Russian text on English screen "+sheetKind+": "+t);
        }
    }

    private void CheckLanguageAndNavigation(Action<int,int,double,string> render)
    {
        var link=Session.Profile.Lights.First(l=>l.Role=="Ram1");
        Select(link.Key);
        var hub=Hub;
        var saved=BenchJson.Bytes(Session.Profile);
        var selected=Selected;
        Commands(); render(1200,770,96,"Optical-menu-ru");
        BenchChecks.Assert(choices.Count==4,"four mouse destinations on opening the menu");
        var english=OnScreen<Button>(sheet).Single(k=>Equals(k.Content,"English"));
        english.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        render(1200,770,96,"Optical-menu-en");
        CheckEnglishControls();
        BenchChecks.Assert(Ui.English && Title.Contains("Optical") && Hub==hub && Selected==selected && BenchJson.Bytes(Session.Profile).SequenceEqual(saved),"hot language switch preserves live session");
        BenchChecks.Assert(feedbackShape=="sent" && status.Text=="2 devices","transfer acknowledgement survives language switch");
        var own=new BenchProfile {Name="Янтарь"};
        BenchChecks.Assert(own.DisplayName==own.Name && Session.Preset(2).DisplayName=="Amber","user titles preserved, stock titles translated");
        search.Text="profile Amber"; BenchChecks.Assert(choices.Count>0,"English preset search");
        search.Text="brightness 40"; BenchChecks.Assert(choices.Count==1,"English brightness");
        search.Text="color #102938"; BenchChecks.Assert(choices.Count==1,"American colour spelling");
        CloseSheet(); render(1200,770,96,"Optical-bench-en"); CheckEnglishControls();
        var effects=OnScreen<Button>(Lens).Single(k=>AutomationProperties.GetName(k)=="Choose effect");
        effects.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); root.UpdateLayout();
        var breathe=OnScreen<Button>(Lens).Single(k=>AutomationProperties.GetName(k)=="Breathing");
        breathe.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); root.UpdateLayout();
        BenchChecks.Assert(Session.Profile.Get(Selected).Value.Mode=="Breath","direct effect choice by mouse");
        Undo(false); CloseLens();
        CheckEnglishPages(render);
        moreSend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); render(683,384,96,"Optical-send-en"); CheckEnglishControls();
        BenchChecks.Assert(sheetKind=="send" && OnScreen<Button>(sheet).Any(k=>AutomationProperties.GetName(k)=="Send the entire scene again"),"mouse access to resend");
        CloseSheet(); format.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); render(1200,770,96,"Optical-view-en"); CheckEnglishControls();
        var side=OnScreen<Button>(sheet).Single(k=>AutomationProperties.GetName(k)=="Look into the open side of the case");
        side.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); render(1366,768,96,"Optical-side");
        RigZone? picked=null; Action<RigZone> watch=z=>picked=z;
        rig.Pick+=watch;
        rig.PickAt(rig.Project(RigZone.Screen)); BenchChecks.Assert(picked==RigZone.Screen,"front of pump is selectable");
        picked=null; rig.SetAzimuth(180); root.UpdateLayout();
        rig.PickAt(rig.Project(RigZone.Screen)); BenchChecks.Assert(!picked.HasValue,"opaque rear panel blocks picking");
        rig.Pick-=watch;
        rig.Zoom(1.25);
        var camera=rig.Pose;
        SwitchView(true); SwitchView(false);
        BenchChecks.Assert(rig.Pose.Yaw==camera.Yaw && rig.Pose.Scale==camera.Scale && rig.Pose.Pitch==camera.Pitch,"view changes preserve camera");
        rig.Reset();
        Commands(); render(1366,768,192,"Optical-menu-en-200"); CheckEnglishControls();
        render(1366,768,240,"Optical-menu-en-250");
        var russian=OnScreen<Button>(sheet).Single(k=>Equals(k.Content,Ui.RussianName));
        var last=choices[choices.Count-1];
        BenchChecks.Assert(russian.TranslatePoint(new Point(),sheet).Y>=0 && last.TranslatePoint(new Point(0,last.ActualHeight),page).Y<=page.ActualHeight+1 && last.ActualHeight>=38,"language and all four mouse destinations fit at 250 percent");
        BenchChecks.Assert(redoKey.IsVisible || redoKey.Visibility==Visibility.Visible,"redo remains available by mouse in compact layout");
        var thumb=(Button)film.Children[filmIndex];
        double activeLeft=thumb.TranslatePoint(new Point(),filmScroll).X;
        BenchChecks.Assert(activeLeft>=-1 && activeLeft+thumb.ActualWidth<=filmScroll.ViewportWidth+1,"active scene is fully visible on the compact filmstrip");
        russian.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); CloseSheet();
        BenchChecks.Assert(!Ui.English && saved.SequenceEqual(BenchJson.Bytes(Session.Profile)),"round-trip locale, effect undo, camera and menus do not change profile");
        BenchChecks.Pass("English and Russian UI, stock and custom titles, menu search, direct effects, transfer and camera controls, picking and camera persistence");
    }

    private void CheckEnglishPages(Action<int,int,double,string> render)
    {
        Diagnostics(); render(1200,770,96,"Optical-devices-en"); CheckEnglishControls();
        DevicePage(Session.Devices.First(d=>d.Id=="memory")); root.UpdateLayout(); CheckEnglishControls();
        Journal(); root.UpdateLayout(); CheckEnglishControls();
        AdvancedMenu(); root.UpdateLayout(); CheckEnglishControls();
        RouteMenu(); root.UpdateLayout(); CheckEnglishControls();
        ScenesMenu(); root.UpdateLayout(); CheckEnglishControls();
        Mapping(); root.UpdateLayout(); CheckEnglishControls();
        Roles(); root.UpdateLayout(); CheckEnglishControls();
        Adapters(); root.UpdateLayout(); CheckEnglishControls();
        CloseSheet();
    }
}
