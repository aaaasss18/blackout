// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

internal sealed partial class BenchWindow
{
    private void CheckOrbitViews(Action<int,int,double,string> render, bool capture)
    {
        var original = rig.Pose;
        var selected = Selected;
        var scene = BenchJson.Bytes(Session.Profile);
        CloseLens();
        double[,] angles = { {0,0}, {90,0}, {180,0}, {-90,0}, {0,90}, {0,-90}, {29,17}, {-131,22}, {-35,-28}, {135,-23} };
        string[] views = { "open", "intake", "closed", "rear", "roof", "base", "front-angle", "rear-angle", "low-angle", "cable-angle" };
        for (int exploded = 0; exploded <= 1; exploded++)
        {
            rig.Separate(exploded == 1);
            for (int i=0; i<views.Length; i++)
            {
                rig.RestorePose(new RigView.CameraPose { Yaw=angles[i,0], Pitch=angles[i,1], Scale=1 });
                if (capture) render(960,680,96,"Case-"+(exploded==0?"built-":"parts-")+views[i]);
                foreach (RigZone z in Rig.Zones)
                {
                    var p=rig.Project(z);
                    BenchChecks.Assert(!Double.IsNaN(p.X) && !Double.IsNaN(p.Y), "camera projection "+views[i]+" "+z);
                }
            }
        }
        rig.Separate(false); rig.RestorePose(original);
        angleKey.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        root.UpdateLayout();
        var roof=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Вид на крышку корпуса"));
        roof.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(sheetKind==null && rig.Pose.Pitch==90,"top view available by mouse");
        rig.RestorePose(original);
        if (selected != null) Select(selected);
        BenchChecks.Assert(scene.SequenceEqual(BenchJson.Bytes(Session.Profile)),"inspection must preserve the draft");
        BenchChecks.Pass("360-degree views with roof, underside, radiator and graphics cable visible; assembled and separated");
    }

    private void CheckCoolingPage(Action<int,int,double,string> render)
    {
        sensorsKey.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        render(1200,770,96,"Cooling-sensors");
        BenchChecks.Assert(heat!=null && heat.Meters.Any(m=>m.Id=="ram") && heat.Fans.Count==5 && strips.Count>=6,"simulator provides live heat, load and tachometers");
        coolingKey.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        render(1366,768,240,"Cooling-fans-250");
        var channel=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Датчик вентилятора")+" · GPU 1");
        channel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        render(1200,770,96,"Cooling-modes");
        string selectedId=fanPageId;
        manualFanKey.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        render(1366,768,240,"Cooling-manual-250");
        var manualNumber=OnScreen<TextBox>(sheet).Single(t=>AutomationProperties.GetName(t)==Ui.T("Скорость вентилятора в процентах"));
        BenchChecks.Assert(manualNumber.ActualHeight>=38 && !heat.Managed,"opening the speed regulator does not alter fan duty");
        var link=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Регулировать каналы этого устройства вместе"));
        link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        manualNumber.Text="60";
        OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Передать введённую скорость"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(CurrentFan().Mode=="manual" && CurrentFan().FixedDuty==60 &&
            heat.Fans.Count(f=>f.DeviceId=="sim/Graphics" && f.Mode=="manual")==2,"linked speed applies to both GPU channels through the visible regulator");
        OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Вернуть управление драйверу"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(!heat.Managed,"one click returns both channels to Auto");
        FanPage(selectedId);render(1200,770,96,"Cooling-modes");
        fanPresets["quiet"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(CurrentFan().Preset=="quiet" && CurrentFan().Mode=="curve","quiet preset applies directly");
        testFanKey.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(CurrentFan().Mode=="test" && heat.Managed && CurrentFan().TestMilliseconds>0,"the test starts on the selected channel");
        render(1200,770,96,"Cooling-test");
        testFanKey.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(CurrentFan().Preset=="quiet" && CurrentFan().Mode=="curve","the test returns to its preset");
        editFanCurve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        render(1200,770,96,"Cooling-curve");
        var apply=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Управлять скоростью до закрытия окна"));
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(CurrentFan().Mode=="curve" && CurrentFan().Preset==null && heat.Managed,"a custom curve applies to the simulator");
        root.UpdateLayout();
        var auto=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Вернуть управление драйверу"));
        auto.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); root.UpdateLayout();
        BenchChecks.Assert(!heat.Managed && heat.Fans.Single(f=>f.Name=="GPU 1").Mode=="auto","Auto restores the controller");
        SwitchLanguage(true);
        FanPage(fanPageId);render(1366,768,240,"Cooling-modes-en-250");
        CheckEnglishControls();
        BenchChecks.Assert(fanPresets.Count==4 && fanPresets.Values.All(k=>k.ActualHeight>=38 &&
            k.TranslatePoint(new Point(0,k.ActualHeight),sheet).Y<=sheet.ActualHeight),"four presets visible at 250 percent");
        testFanKey.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        render(1366,768,240,"Cooling-test-en-250");
        BenchChecks.Assert(sheetKind==null && stageTest.Visibility==Visibility.Visible && stageTest.ActualHeight>=38,
            "compact windows show the model and stop control during a spin test");
        stageTest.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(!heat.Managed && stageTest.Visibility==Visibility.Collapsed,"stop control restores auto from the stage");
        FanPage(fanPageId);
        render(1366,768,192,"Cooling-watch-source");
        var watch=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Показать обороты на стенде"));
        BenchChecks.Assert(watch.ActualHeight>=38 && fanPlot!=null && rpmHistory[fanPageId].Count>0,"the pin and recent RPM graph are available");
        watch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        render(1366,768,240,"Cooling-watched-en-250");
        BenchChecks.Assert(sheetKind==null && watchDisplay.Visibility==Visibility.Visible && watchReadout.ActualHeight>=38
            && AutomationProperties.GetName(watchReadout).Contains("RPM"),"a readable RPM indicator stays on the compact stage");
        BenchChecks.Assert(watchDisplay.ActualWidth+watchDisplay.Margin.Left<stage.ActualWidth &&
            watchSlower.ActualHeight>=38 && watchFaster.ActualHeight>=38,"stage controls fit at 250 percent");
        watchFaster.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(WatchedFan().Mode=="manual" && sheetKind==null,"the live model remains visible while adjusting speed on stage");
        watchAuto.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(!heat.Managed && WatchedFan().Mode=="auto","the stage returns control to Auto");
        watchReadout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(sheetKind=="fan" && watchDisplay.Visibility==Visibility.Collapsed,"the pinned RPM indicator opens the selected channel");
        FanCurvePage(fanPageId);render(1366,768,240,"Cooling-curve-en-250");
        CheckEnglishControls();
        var fixedButton=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)=="Use this curve while Blackout is open");
        BenchChecks.Assert(fixedButton.ActualHeight>=38 && fixedButton.TranslatePoint(new Point(0,fixedButton.ActualHeight),sheet).Y<=sheet.ActualHeight,"English apply button remains visible");
        BenchChecks.Assert(OnScreen<TextBox>(sheet).Count(t=>t.ActualHeight>=38 &&
            t.TranslatePoint(new Point(0,t.ActualHeight),page).Y<=page.ActualHeight+1)==2,"both curve fields fit above the graph at 250 percent");
        SwitchLanguage(false);
        SettingsPage();render(1200,770,96,"Settings");
        InterfaceOptions();render(1366,768,240,"Settings-interface-250");
        var lessMotion=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Статические переходы и предпросмотр эффектов"));
        BenchChecks.Assert(lessMotion.TranslatePoint(new Point(0,lessMotion.ActualHeight),page).Y<=page.ActualHeight+1,
            "language, scaling and reduced motion remain visible at 250 percent");
        lightsKey.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(!fanWorkspace&&sheetKind==null&&lensOpen,"colour and effects opens the selected zone from cooling");
        CloseLens();
        var remembered=rememberedCurves[LocalFanKey(fanPageId)];
        BenchChecks.Assert(remembered.Fan==fanPageId && remembered.Preset==null,"custom curve is remembered without re-enabling it");
        var pose=rig.Pose;
        rig.FanTool=true;rig.Face(0,90);
        var target=new FanPart(FanBank.Radiator,1);
        var hit=rig.FanAt(rig.ProjectFan(target));
        BenchChecks.Assert(hit.HasValue&&hit.Value.Equals(target),"a rotor under the pointer is identified precisely");
        rig.PickAt(rig.ProjectFan(target));
        root.UpdateLayout();
        BenchChecks.Assert(sheetKind=="fan" && MappedBank(CurrentFan())=="Radiator" && !heat.Managed,"model fan selection opens the right channel without changing it");
        CheckRotorSources();
        var assign=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b).StartsWith(Ui.T("Датчик этого вентилятора")));
        assign.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        render(1200,770,96,"Cooling-source");
        var gpu2=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b).StartsWith("GPU 2 ·"));
        gpu2.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(CurrentFan().Name=="GPU 2" && RotorReadings()[(int)FanBank.Radiator][1].Name=="GPU 2"
            && RotorReadings()[(int)FanBank.Radiator][0].Name!="GPU 2","a rotor links to one discovered channel without modifying the others");
        SetRotorSource(target,null);
        root.UpdateLayout();
        var visual=OnScreen<Button>(sheet).Single(b=>AutomationProperties.GetName(b)==Ui.T("Вращение только в предпросмотре"));
        visual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        BenchChecks.Assert(sheetKind==null && fanWorkspace && !heat.Managed,"visual test keeps the physical fan mode untouched");
        SwitchLanguage(true);
        lightsKey.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        render(1366,768,192,"Colour-effects-en-200");
        var click=lightsKey.TranslatePoint(new Point(lightsKey.ActualWidth/2,lightsKey.ActualHeight/2),root);
        var buttonHit=System.Windows.Media.VisualTreeHelper.HitTest(root,click);
        var hitKey=buttonHit==null?null:buttonHit.VisualHit;
        while(hitKey!=null && hitKey!=lightsKey)hitKey=System.Windows.Media.VisualTreeHelper.GetParent(hitKey);
        BenchChecks.Assert(lensOpen && hitKey==lightsKey && AutomationProperties.GetName(lightsKey)=="Open colour and effects for the selected zone",
            "the RGB button remains clickable with the editor open and has an accessible English label");
        SwitchLanguage(false);
        CloseLens();
        rig.RestorePose(pose);
        BenchChecks.Pass("fan profiles, timed test, manual curve, per-rotor assignment, live history, pinned RPM and visible settings");
    }

    private void CheckRotorSources()
    {
        var rear=new FanPart(FanBank.Exhaust,0);
        var third=new FanPart(FanBank.Graphics,2);
        var gpu=FansInBank("Graphics");
        var exhaust=FansInBank("Exhaust").Single();
        var chassis=FansInBank("Intake").Single();
        BenchChecks.Assert(LinkedFan(rear,FanSources(rear.Bank))==exhaust,"a dedicated rear tachometer takes priority");
        BenchChecks.Assert(LinkedFan(third,gpu)==gpu[1] && SharedFanSource(gpu[1]),"three graphics rotors share two tachometers from one GPU");
        string device=gpu[1].DeviceId;
        gpu[1].DeviceId+="/another-card";
        BenchChecks.Assert(LinkedFan(third,gpu)==null,"different graphics cards cannot be combined into a shared source");
        gpu[1].DeviceId=device;
        heat.Fans.Remove(exhaust);
        chassis.BoardChannel=true;
        BenchChecks.Assert(LinkedFan(rear,FanSources(rear.Bank))==chassis && SharedFanSource(chassis),
            "rear rotor uses the only available chassis tachometer");
        var other=chassis.Copy();other.Id+="/other";heat.Fans.Add(other);
        BenchChecks.Assert(LinkedFan(rear,FanSources(rear.Bank))==null,"rear stays unassigned when more than one chassis channel is possible");
        heat.Fans.Remove(other);
        fanBindings[RotorKey(rear)]="";
        fanBindings[RotorKey(third)]=gpu[0].Id;
        BenchChecks.Assert(LinkedFan(rear,FanSources(rear.Bank))==null && LinkedFan(third,gpu)==gpu[0],"both explicit off and sensor links override defaults");
        fanBindings.Remove(RotorKey(rear));
        fanBindings.Remove(RotorKey(third));
        chassis.BoardChannel=false;
        heat.Fans.Add(exhaust);
        BenchChecks.Pass("rear and third GPU rotor sources, shared labels, and explicit or ambiguous mappings");
    }
}
