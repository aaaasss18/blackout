// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

internal static class BenchFidelityChecks
{
    internal static byte[][] Photos()
    {
        using(var sample=new System.Drawing.Bitmap(150,75))
        {
            using(var g=System.Drawing.Graphics.FromImage(sample))
            {
                g.Clear(System.Drawing.Color.FromArgb(36,67,121));
                g.FillRectangle(System.Drawing.Brushes.Orange,7,7,31,51);
                g.FillEllipse(System.Drawing.Brushes.Khaki,60,12,35,43);
                g.FillRectangle(System.Drawing.Brushes.Silver,112,15,31,42);
            }
            return new[]{P22Picture.Frame(sample,false),P22Picture.Frame(sample,true)};
        }
    }

    internal static void ImageAndColors()
    {
        var photos=Photos();
        using(var a=new MemoryStream(photos[0]))
        using(var b=new MemoryStream(photos[1]))
        using(var crop=new System.Drawing.Bitmap(a))
        using(var fit=new System.Drawing.Bitmap(b))
        {
            BenchChecks.Assert(crop.Width==540&&fit.Height==540&&crop.GetPixel(270,25).B>50 &&
                fit.GetPixel(270,25).ToArgb()==System.Drawing.Color.Black.ToArgb() && fit.GetPixel(65,260).R>190,
                "reframe the same LCD photo by full height or fit with margins");
        }
        var led=new BenchValue{Rgb=0,Pixels=new List<PixelValue>{new PixelValue {Index=1,Rgb=0xff0000},new PixelValue{Index=7,White=255}}};
        int[] expected={0x800000,0,0,0x808080};
        BenchChecks.Assert(BenchColors.Sections(led,8,4).SequenceEqual(expected),"pixel override contributes its share to the preview, including RGBW");
        led.Pixels.Reverse();
        BenchChecks.Assert(BenchColors.Sections(led,8,4).SequenceEqual(expected),"reordering pixels does not alter the rendered color");
        BenchChecks.Assert(BenchValue.SnapLevel(100,60)==60 && BenchValue.SnapLevel(50,12)==48 &&
            BenchValue.SnapLevel(70,20)==80,"brightness snaps within the controller's supported steps");
        BenchChecks.Pass("LCD fit and crop, visible color for each LED section, and non-divisor brightness steps");
    }

    private sealed class Displays : BenchAdapter
    {
        internal override string Id {get{return "test-display";}}
        internal readonly Dictionary<string,string> Images=new Dictionary<string,string>();
        private BenchDevice Device()
        {
            var d=new BenchDevice {Adapter=Id,Id="panel",Name="Two LCDs"};
            for(int i=0;i<2;i++)
            {
                var zone=new ZoneCaps {Id="lcd"+i,Name="LCD "+i,Format="Display",Role=i==0?"Screen":"",LedCount=1};
                zone.Modes.Add(new ModeCaps{Id="Off"});
                zone.Modes.Add(new ModeCaps{Id="Picture",Brightness=true});
                d.Zones.Add(zone);
            }
            return d;
        }
        internal override AdapterReply Discover(CancellationToken t) {return new AdapterReply{Devices=new List<BenchDevice>{Device()}};}
        internal override AdapterReply GetCapabilities(string id,CancellationToken t) {return Discover(t);}
        internal override AdapterReply ApplyState(AdapterRequest r,CancellationToken t)
        {
            foreach(var z in r.Zones)Images[z.Zone]=r.Image;
            return new AdapterReply();
        }
        internal override AdapterReply Restore(AdapterRequest r,CancellationToken t){return ApplyState(r,t);}
        internal override AdapterReply Stop(AdapterRequest r,CancellationToken t){return ApplyState(r,t);}
        internal override AdapterReply HealthCheck(string id,CancellationToken t){return new AdapterReply();}
    }

    internal static async Task RestorePictures()
    {
        var driver=new Displays();
        using(var hub=new AdapterHub())
        {
            hub.Add(driver);
            var session=new BenchSession();
            session.Inventory(await hub.Scan());
            session.Open(session.Preset(3));
            var lcds=session.Profile.Lights.OrderBy(l=>l.Zone).ToArray();
            var pictures=Photos().Select(Convert.ToBase64String).ToArray();
            for(int i=0;i<lcds.Length;i++)
            {
                session.Profile.Image=pictures[i];lcds[i].Value.Mode="Picture";
                BenchChecks.Assert((await session.SendReport(hub,"apply_state",new[]{lcds[i]},partial:true)).All(r=>r.Ok),"seed each display separately");
            }
            session.Profile.Image=Convert.ToBase64String(P22Picture.DefaultPicture());
            BenchChecks.Assert((await session.SendReport(hub,"apply_state",lcds)).All(r=>r.Ok),"new pictures on both displays");
            var result=await session.SendReport(hub,"restore",lcds);
            BenchChecks.Assert(result.Single().Ok && result[0].Zones==2 && driver.Images["lcd0"]==pictures[0]&&driver.Images["lcd1"]==pictures[1],
                "restore with one acknowledged image per LCD on the same device");
            BenchChecks.Assert(session.SentPreview(lcds[0].Key).Image==pictures[0] && session.Profile.Image!=pictures[0],"sent preview carries the acknowledged picture");
        }
        BenchChecks.Pass("multiple screens restore their own images in serial requests and preview uses the acknowledged image");
    }
}

internal sealed partial class BenchWindow
{
    private void CheckInspection(Action<int,int,double,string> render)
    {
        var center=rig.Pose;
        var spot=rig.Project(RigZone.Screen);
        rig.ZoomAt(spot,1.6);
        var planned=rig.Pose;
        BenchChecks.Assert((rig.Project(RigZone.Screen)-spot).Length<.01,"wheel sticks to the surface under the cursor");
        BenchmarkCameraRoundTrip(planned);
        rig.Face(180,0);
        BenchChecks.Assert(!rig.IsPartVisible(RigZone.Screen),"a closed panel hides component callouts");
        rig.FocusPart(RigZone.Screen);
        BenchChecks.Assert((rig.Project(RigZone.Screen)-new Point(rig.ActualWidth/2,rig.ActualHeight/2)).Length<.1,
            "component focus centers the physical anchor");
        rig.RestorePose(center);
        CloseLens();
        var selected=Session.Profile.Lights.First(l=>l.Role=="Ram1");
        int seen=selected.Value.Rgb;
        var applied=Task.Run(()=>Session.SendReport(Hub,"apply_state",new[]{selected},partial:true)).GetAwaiter().GetResult();
        BenchChecks.Assert(applied.All(r=>r.Ok),"simulated transfer for comparison");
        Session.Checkpoint();
        selected.Value.Rgb=0x135e62;
        var draft=BenchJson.Bytes(Session.Profile);
        moreSend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));root.UpdateLayout();
        var compare=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Сравнить черновик с последней подтверждённой передачей"));
        compare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        render(1200,770,96,"Inspection-sent");
        BenchChecks.Assert(viewingSent&&compareBadge.Visibility==Visibility.Visible&&!transfer.IsEnabled&&
            plan==null && field.Profile.Get(selected.Key).Value.Rgb==seen && BenchJson.Bytes(Session.Profile).SequenceEqual(draft),
            "comparison renders the receipt without writing to hardware or changing the draft");
        SwitchView(true);
        BenchChecks.Assert(plan.Profile.Get(selected.Key).Value.Rgb==seen,"2D also renders the confirmed state");
        exitCompare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(!viewingSent&&plan.Profile.Get(selected.Key).Value.Rgb==0x135e62,"back to draft with one click");
        SwitchView(false);Undo(false);
        // Select the existing colors and the picture alternatives through the normal mouse targets.
        Select(selected.Key);
        render(1200,770,96,"Inspection-lens");
        var swatch=OnScreen<Button>(Lens).First(b=>AutomationProperties.GetName(b).StartsWith(Ui.T("Цвет из сцены #"))&&
            !AutomationProperties.GetName(b).EndsWith(seen.ToString("X6"),StringComparison.Ordinal));
        swatch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(Session.Profile.Get(selected.Key).Value.Rgb!=seen,"scene swatches apply to the selected zone");
        Undo(false);
        PictureFit(BenchFidelityChecks.Photos());render(1200,770,96,"Inspection-picture");
        var fit=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Вписать целиком"));
        fit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(Session.Profile.Image!=null,"chosen photo becomes part of the draft");
        Undo(false);CloseLens();
        BenchChecks.Pass("mouse-based camera focus and bookmarks, confirmed-output comparison, reusable color swatches and LCD crop choice");
    }
    private void BenchmarkCameraRoundTrip(RigView.CameraPose pose)
    {
        CameraAngles();root.UpdateLayout();
        var pin=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Сохранить положение и масштаб камеры"));
        pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var restored=BenchJson.Read<ViewBookmark>(BenchJson.Bytes(bookmark));
        BenchChecks.Assert(restored.Valid&&restored.Pose.Pan==pose.Pan,"camera bookmark survives local serialization");
        rig.Reset();root.UpdateLayout();
        var recall=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Открыть сохранённый ракурс"));
        recall.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(rig.Pose.Pan==pose.Pan && rig.Pose.Scale==pose.Scale,"camera bookmark restores the chosen crop");
    }
}
