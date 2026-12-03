// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

internal static class BenchToolsChecks
{
    internal static void CoolingPresets()
    {
        var model=new CoolingSimulation();
        var initial=model.Sample(new CoolingCommand()).Fans.Take(2).ToArray();
        string left=initial[0].Id,right=initial[1].Id;
        var start=model.Sample(new CoolingCommand{Op="manual",Fan=left,Duty=58});
        var previous=start.Fans.Take(2).ToArray();
        var steps=new List<CoolingCommand>();
        Func<CoolingCommand,Task<ThermalFrame>> failRight=command=>
        {
            steps.Add(command);
            return Task.FromResult(model.Sample(command.Fan==right && command.Preset=="cool"?new CoolingCommand():command));
        };
        var result=CoolingBatch.Apply("cool",previous,failRight,()=>true).GetAwaiter().GetResult();
        var after=model.Sample(new CoolingCommand());
        BenchChecks.Assert(result==CoolingBatchResult.Restored && after.Fans[0].Mode=="manual" && after.Fans[0].FixedDuty==58 &&
            after.Fans[1].Mode=="auto" && steps.Count==3 && steps.Last().Op=="manual","batch refusal rolls back to previous owned settings");
        steps.Clear();
        result=CoolingBatch.Apply("balanced",previous,command=>{steps.Add(command);return Task.FromResult(model.Sample(command));},
            ()=>true,()=>steps.Count==1).GetAwaiter().GetResult();
        BenchChecks.Assert(result==CoolingBatchResult.Restored && steps.Count==2 && steps.All(c=>c.Fan==left),
            "cancelling a batch restores the first channel and skips every remaining channel");
        var wentAway=false;
        result=CoolingBatch.Apply("quiet",previous,command=>{wentAway=true;return Task.FromResult(model.Sample(command));},
            ()=>!wentAway).GetAwaiter().GetResult();
        BenchChecks.Assert(result==CoolingBatchResult.Interrupted,"a disconnected cooling session stops the batch");
        BenchChecks.Pass("grouped presets, cancellation, earlier manual mode restoration, and disconnected-session stop");
    }

    internal static void LibraryFiles()
    {
        var first=new BenchProfile{Name="Desk"};
        var different=new BenchProfile{Name="Desk"};
        different.Ignored.Add("sim/memory/example");
        var library=new SceneLibrary{Scenes=new List<BenchProfile>{first,different}};
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".blackout-reel");
        try
        {
            library.Save(path);
            var loaded=SceneLibrary.Load(path);
            var plan=loaded.Plan(new[]{first});
            BenchChecks.Assert(plan.Duplicates==1 && plan.Add.Count==1 && plan.Add[0].Name=="Desk (2)","library import keeps conflicting names and skips exact duplicates");
            var repeated=loaded.Plan(new[]{first,plan.Add[0]});
            BenchChecks.Assert(repeated.Add.Count==0 && repeated.Duplicates==2,"repeat import also recognizes the previous renamed entry");
            loaded.Version=8;
            bool rejected=false;
            try {loaded.Save(path);}
            catch(InvalidDataException){rejected=true;}
            BenchChecks.Assert(rejected && SceneLibrary.Load(path).Scenes.Count==2,"invalid version cannot replace a saved library");
        }
        finally {if(File.Exists(path))File.Delete(path);}
        BenchChecks.Pass("portable scene library validation, identical duplicates, conflicts and repeated imports");
    }
}

internal sealed partial class BenchWindow
{
    private void ToolClick(string name)
    {
        var button=OnScreen<Button>(sheet).Single(k=>AutomationProperties.GetName(k)==Ui.T(name));
        BenchChecks.Assert(button.IsEnabled && button.ActualHeight>=37,"available input target: "+name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        root.UpdateLayout();
    }

    private void CheckNewTools(Action<int,int,double,string> render)
    {
        SwitchLanguage(true);
        OpenFans();render(1200,770,96,"Tools-fans-en");
        ToolClick("Режимы для группы вентиляторов");
        render(1366,768,240,"Tools-presets-250");
        CheckEnglishControls();
        ToolClick("Видеокарта");
        UpdateCooling(new CoolingCommand());root.UpdateLayout();
        ToolClick(Ui.T("Включить режим ")+PresetLabel("quiet"));
        BenchChecks.Assert(heat.Fans.Where(GraphicsChannel).All(f=>f.Preset=="quiet") &&
            heat.Fans.Where(f=>!GraphicsChannel(f)).All(f=>f.Mode=="auto"),"preset is limited to the selected graphics channels");
        ToolClick("Выключить кривые и проверки Blackout");
        BenchChecks.Assert(!heat.Managed,"group page restores firmware control in one click");

        OpenFans();root.UpdateLayout();
        ToolClick("Привязки роторов к датчикам");render(1200,770,96,"Tools-fan-assignments-en");
        CheckEnglishControls();
        var rotor=new FanPart(FanBank.Graphics,2);
        BenchChecks.Assert(rotorRows.Count==10 && rotorRows[rotor].Mark=="route","all model rotors have source rows and GPU sharing is visible");
        rotorRows[rotor].Button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));root.UpdateLayout();
        ToolClick("Отключить показания для этой модели");
        BenchChecks.Assert(sheetKind=="fan-layout" && rotorRows[rotor].Mark=="offline","per-rotor override returns to the assignment list");
        SetRotorSource(rotor,null,true);
        CheckEnglishControls();

        UpdateCooling(new CoolingCommand());
        var fan=heat.Fans.First(GraphicsChannel);
        UpdateCooling(new CoolingCommand{Op="test",Fan=fan.Id});
        UpdateCooling(new CoolingCommand());
        UpdateCooling(new CoolingCommand{Op="end-test",Fan=fan.Id});
        FanPage(fan.Id);render(1200,770,96,"Tools-spin-result-en");
        var captured=spinTests[fan.Id];
        BenchChecks.Assert(!captured.Running && captured.Before.HasValue && captured.Peak>captured.Before && !heat.Managed,
            "spin check keeps a measured baseline and peak after firmware control returns");
        CheckEnglishControls();

        OpenSensors();render(1366,768,192,"Tools-sensors-en");
        ToolClick("Температура GPU");render(1366,768,240,"Tools-sensor-detail-250");
        CheckEnglishControls();
        BenchChecks.Assert(sensorTrace.TranslatePoint(new Point(0,sensorTrace.ActualHeight),page).Y<=page.ViewportHeight+1,
            "sensor timeline fits alongside the min/max readings at 250 percent");
        ToolClick("Переключить 1 и 5 минут истории");
        BenchChecks.Assert(sensorPeriod==300,"sensor history can use the full five-minute window");
        ToolClick("Закрепить показание на стенде");
        var reading=FindMeter("sim/gpu/temp");
        TrackMeter(new Meter{Id=reading.Id,Name=reading.Name,Unit=reading.Unit,Value=reading.Value+10});
        BenchChecks.Assert(meterSpans[reading.Id].High==reading.Value+10,"sensor peak records observed data");
        ToolClick("Начать новый отсчёт минимума и пика");
        BenchChecks.Assert(meterSpans[reading.Id].High==reading.Value,"reset starts at the current sensor value");
        CloseSheet();render(1200,770,96,"Tools-pinned-sensors");
        BenchChecks.Assert(sensorDock.Visibility==Visibility.Visible && sensorReadouts.Count==1 && localSensorPins.Count==0,
            "pinned simulator sensor appears on the workbench and is scoped separately from hardware");
        sensorReadouts[reading.Id].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));root.UpdateLayout();
        ToolClick("Снять показание со стенда");
        CloseSheet();
        BenchChecks.Assert(SensorPins.Count==0,"sensor can be released from the dock");

        SceneLibraryPage();render(1200,770,96,"Tools-scene-library");CheckEnglishControls();
        var draft=BenchJson.Bytes(Session.Profile);
        var names=reels.Select(p=>p.Name).OrderBy(n=>n).ToArray();
        int old=filmIndex;
        ToolClick(old==0?"Переместить сцену вправо":"Переместить сцену влево");
        BenchChecks.Assert(filmIndex!=old && draft.SequenceEqual(BenchJson.Bytes(Session.Profile)),"moving a scene keeps its active draft");
        ToolClick("Убрать текущую сцену из ленты");
        BenchChecks.Assert(reels.Count==names.Length-1 && removedScene!=null,"a removed scene can be restored");
        ToolClick("Вернуть убранную сцену");
        BenchChecks.Assert(reels.Select(p=>p.Name).OrderBy(n=>n).SequenceEqual(names),"restore puts the scene back in the reel");
        var import=new SceneLibrary{Scenes=new List<BenchProfile>{new BenchProfile{Name="Studio workshop"}}};
        PreviewSceneMerge(import);render(1366,768,240,"Tools-library-import-250");CheckEnglishControls();
        var selection=BenchJson.Bytes(Session.Profile);
        ToolClick("Добавить все сцены из предпросмотра");
        BenchChecks.Assert(selection.SequenceEqual(BenchJson.Bytes(Session.Profile)) && reels.Last().Name=="Studio workshop",
            "adding a library leaves the selected draft and hardware untouched");
        SwitchLanguage(false);CloseSheet();
        BenchChecks.Pass("mouse workflows for group cooling, rotor assignments, test results, pinned min/max sensors and scene library at 250 percent");
    }
}
