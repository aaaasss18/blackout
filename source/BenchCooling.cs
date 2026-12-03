// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

internal sealed partial class BenchWindow
{
    private static readonly FanBank[] ModelFanBanks=(FanBank[])Enum.GetValues(typeof(FanBank));
    private Button coolingKey, sensorsKey, lightsKey, angleKey;
    private readonly DispatcherTimer thermalTimer=new DispatcherTimer();
    private CoolingPipe coolingPipe;
    private CoolingSimulation coolingSimulation;
    private ThermalFrame heat;
    private int coolingGeneration;
    private bool thermalBusy, fanCommandBusy, compactTools, showFans, fanWorkspace;
    private string fanPageId, fanFilter, thermalNotice, watchedFanId;
    private Action queuedCooling;
    private TextBlock currentFan, currentFanMode, fanNotice;
    private Button curveApply, testFanKey, editFanCurve, manualFanKey, grantFanKey, autoAll, stageTest, watchReadout, watchClose;
    private Button watchSlower, watchFaster, watchAuto;
    private bool watchTogether;
    private FanSpeedPanel speedPanel;
    private DockPanel watchDisplay;
    private FanHistoryPlot fanPlot;
    private FanCurvePanel fanCurvePanel;
    private FanPart? focusedRotor;
    private FanPart? hoveredRotor;
    private TextBlock fanHint;
    private readonly Dictionary<string,Button> fanPresets=new Dictionary<string,Button>();
    private StackPanel thermalLive;
    private readonly Dictionary<string,Queue<double>> trends=new Dictionary<string,Queue<double>>();
    private readonly Dictionary<string,Queue<FanReading>> rpmHistory=new Dictionary<string,Queue<FanReading>>();
    private readonly Queue<Tuple<DateTime,ThermalFrame,long>> thermalHistory=new Queue<Tuple<DateTime,ThermalFrame,long>>();
    private readonly Dictionary<string,ThermalStrip> strips=new Dictionary<string,ThermalStrip>();
    private readonly Dictionary<string,TextBlock> fanValues=new Dictionary<string,TextBlock>();
    private readonly Dictionary<string,string> fanBindings=new Dictionary<string,string>();
    private Dictionary<string,CoolingCommand> rememberedCurves=new Dictionary<string,CoolingCommand>();
    private string CurvePath {get{return Path.Combine(LocalState.Folder,"cooling-curves.json");}}

    private void SetupCooling()
    {
        if(!proof)
        {
            fanAccessReady=CoolingAccess.Installed();
            boardProfile=BoardCoolingProfile.Current();
            boardAccessReady=boardProfile!=null&&CoolingAccess.BoardInstalled();
        }
        lightsKey=Tool("rgb","",Ui.T("Открыть цвет и эффекты выбранной зоны"),OpenLights);
        coolingKey=Tool("fan","",Ui.T("Открыть вентиляторы"),OpenFans);
        sensorsKey=Tool("pulse","",Ui.T("Открыть датчики компьютера"),OpenSensors);
        angleKey=Tool("orbit","",Ui.T("Ракурс корпуса"),()=>TogglePage("angles",CameraAngles));
        tools.Children.Insert(1,angleKey);
        tools.Children.Insert(2,lightsKey);
        tools.Children.Insert(3,coolingKey);
        tools.Children.Insert(4,sensorsKey);
        fanHint=Ink.Label("",11,Ink.Soft);
        fanHint.HorizontalAlignment=HorizontalAlignment.Left;fanHint.VerticalAlignment=VerticalAlignment.Top;
        fanHint.Margin=new Thickness(34,54,0,0);fanHint.Visibility=Visibility.Collapsed;fanHint.IsHitTestVisible=false;
        stage.Children.Add(fanHint);
        stageTest=Tool("stop","",Ui.T("Завершить проверку вентилятора"),()=>
        {
            var running=RunningFanTest();
            if(running!=null)ChangeCooling(new CoolingCommand{Op="end-test",Fan=running.Id});
        });
        stageTest.Background=Ink.Panel;stageTest.BorderBrush=Ink.Mark;
        stageTest.HorizontalAlignment=HorizontalAlignment.Left;stageTest.VerticalAlignment=VerticalAlignment.Bottom;
        stageTest.Margin=new Thickness(26,0,0,16);stageTest.Visibility=Visibility.Collapsed;
        stage.Children.Add(stageTest);
        watchDisplay=new DockPanel{Background=Ink.Panel,HorizontalAlignment=HorizontalAlignment.Left,
            VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(26,0,0,16),Visibility=Visibility.Collapsed};
        watchClose=Tool("close","",Ui.T("Снять индикатор оборотов"),()=>
        {watchedFanId=null;CoolingCaption();CoolingAnimation();});
        watchReadout=Tool("pulse","",Ui.T("Открыть наблюдаемый вентилятор"),()=>
        {
            if(WatchedFan()!=null)FanPage(watchedFanId);
            else OpenFans();
        });
        watchSlower=Tool("minus","",Ui.T("Уменьшить скорость на 5%"),()=>StepWatchedFan(-5));
        watchFaster=Tool("plus","",Ui.T("Увеличить скорость на 5%"),()=>StepWatchedFan(5));
        watchAuto=Tool("resetview","",Ui.T("Вернуть управление драйверу"),()=>
        {
            var watched=WatchedFan();
            if(IsOwned(watched))ChangeCooling(new CoolingCommand{Op="auto",Fan=watched.Id,Together=watchTogether});
        });
        DockPanel.SetDock(watchClose,Dock.Right);watchDisplay.Children.Add(watchClose);
        foreach(var button in new[]{watchAuto,watchFaster,watchSlower})
        {DockPanel.SetDock(button,Dock.Right);watchDisplay.Children.Add(button);}
        watchDisplay.Children.Add(watchReadout);stage.Children.Add(watchDisplay);
        SetupSensorDock();
        thermalTimer.Tick+=(s,e)=>UpdateCooling(new CoolingCommand());
        if(!proof)
        {
            var path=Path.Combine(LocalState.Folder,"fan-layout.json");
            try
            {
                if(File.Exists(path) && new FileInfo(path).Length<65536)
                    foreach(var binding in BenchJson.Read<Dictionary<string,string>>(File.ReadAllBytes(path)))fanBindings[binding.Key]=binding.Value;
            }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
            catch(System.Runtime.Serialization.SerializationException) { }
            try
            {
                if(File.Exists(CurvePath)&&new FileInfo(CurvePath).Length<=65536)
                    rememberedCurves=BenchJson.Read<Dictionary<string,CoolingCommand>>(File.ReadAllBytes(CurvePath))??rememberedCurves;
            }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
            catch(System.Runtime.Serialization.SerializationException) { }
        }
    }

    private void ResetCooling()
    {
        coolingGeneration++;
        thermalBusy=false;fanCommandBusy=false;heat=null;coolingSimulation=null;thermalNotice=null;queuedCooling=null;watchedFanId=null;watchTogether=false;hoveredRotor=null;
        if(coolingPipe!=null){coolingPipe.Dispose();coolingPipe=null;}
        thermalTimer.Stop();
        trends.Clear();rpmHistory.Clear();strips.Clear();fanValues.Clear();thermalHistory.Clear();
        ResetCoolingTools();
        if(rig!=null){rig.CancelFanPreview();rig.FanReadings(new FanReading[4][]);}
        CoolingCaption();
    }

    private void CoolingAnimation()
    {
        bool visible=IsVisible && WindowState!=WindowState.Minimized;
        bool open=sheetKind=="cooling" || sheetKind=="fan" || sheetKind=="fan-curve" || sheetKind=="fan-source" || sheetKind=="fan-speed" ||
            sheetKind=="fan-layout" || sheetKind=="cooling-modes" || sheetKind=="sensor";
        bool sample=visible && (open || sheetKind==null && (watchedFanId!=null || SensorPins.Count>0 || rig!=null && !reduce));
        if(!closed && !proof && ready && (heat!=null && heat.Managed || sample))
        {
            bool live=visible && (fanWorkspace || watchedFanId!=null || heat!=null && heat.Fans.Any(f=>f.Mode=="test"));
            var interval=TimeSpan.FromMilliseconds(live?220:sample&&rig!=null?400:920);
            if(thermalTimer.Interval!=interval)thermalTimer.Interval=interval;
            if(!thermalTimer.IsEnabled)thermalTimer.Start();
        }
        else thermalTimer.Stop();
    }

    private async void UpdateCooling(CoolingCommand command)
    {
        if(closed || !ready || fanAccessBusy)return;
        if(thermalBusy)
        {
            if(command.Op!="read")queuedCooling=()=>UpdateCooling(command);
            return;
        }
        int ticket=coolingGeneration;
        thermalBusy=true;
        fanCommandBusy=command.Op!="read";
        if(fanCommandBusy)RefreshThermalPage();
        try
        {
            var frame=await ExchangeCooling(command);
            if(closed || ticket!=coolingGeneration)return;
            AcceptCooling(frame);
            if(command.TakesControl && !frame.Applied && frame.Notice!=null && sheetKind==null)Message(Ui.T(frame.Notice),true);
            if(command.Op=="curve" && command.Preset==null && frame.Applied &&
                frame.Fans.Any(f=>f.Id==command.Fan&&f.Mode=="curve"))
                RememberCurve(command);
            if(command.Op=="curve" && frame.Applied && sheetKind=="fan-curve" && fanPageId==command.Fan)FanPage(command.Fan);
            if(command.Op=="test" && frame.Applied && rig!=null && sheetKind=="fan" && fanPageId==command.Fan
                && sheet.HorizontalAlignment==HorizontalAlignment.Center
                && frame.Fans.Any(f=>f.Id==command.Fan&&f.Mode=="test"&&RotorFor(f).HasValue))
                CloseSheet();
        }
        catch(Exception e)
        {
            if(!closed && ticket==coolingGeneration)CoolingFailed(e,command.Op=="read");
        }
        finally
        {
            FinishCooling(ticket,command.Op!="read");
        }
    }

    private Task<ThermalFrame> ExchangeCooling(CoolingCommand command)
    {
        if(simulation || proof)
        {
            if(coolingSimulation==null)coolingSimulation=new CoolingSimulation();
            return Task.FromResult(coolingSimulation.Sample(command));
        }
        if(coolingPipe==null)coolingPipe=new CoolingPipe();
        command.BoardTelemetry=boardAccessReady && (IsVisible && WindowState!=WindowState.Minimized || command.TakesControl);
        return coolingPipe.Exchange(command);
    }

    private void CoolingFailed(Exception error,bool read)
    {
        if(coolingPipe!=null){coolingPipe.Dispose();coolingPipe=null;}
        AcceptCooling(new ThermalFrame { Notice=read?"Связь с датчиками прервалась. Показания будут запрошены заново.":
            "Связь с регулятором потеряна. Управление возвращается драйверу." });
        Record(error.GetBaseException().Message);
    }

    private void FinishCooling(int ticket,bool wrote)
    {
        if(ticket!=coolingGeneration)return;
        thermalBusy=false;fanCommandBusy=false;CoolingAnimation();
        if(wrote){CoolingCaption();RefreshThermalPage();}
        var next=queuedCooling;queuedCooling=null;
        if(next!=null)next();
    }

    private string LocalFanKey(string id){return (simulation?"sim/":"local/")+id;}

    private void RememberCurve(CoolingCommand curve)
    {
        rememberedCurves[LocalFanKey(curve.Fan)]=curve;
        if(proof)return;
        try {BenchJson.WriteFile(CurvePath,rememberedCurves);}
        catch(IOException e){Record(e.Message);}
        catch(UnauthorizedAccessException e){Record(e.Message);}
    }

    private void AcceptCooling(ThermalFrame frame)
    {
        long timestamp=Stopwatch.GetTimestamp();
        CaptureSpinTests(heat,frame,timestamp);
        heat=frame;
        if(frame.Notice!=null)thermalNotice=frame.Notice;
        else if(frame.Applied)thermalNotice=null;
        else if(frame.Meters.Count>0 && thermalNotice=="Связь с датчиками прервалась. Показания будут запрошены заново.")thermalNotice=null;
        if(frame.Meters.Count>0 || frame.Fans.Count>0)
        {
            while(thermalHistory.Count>0 && timestamp-thermalHistory.Peek().Item3>300*Stopwatch.Frequency)thermalHistory.Dequeue();
            if(thermalHistory.Count==0 || timestamp-thermalHistory.Last().Item3>=Stopwatch.Frequency)
            {
                if(thermalHistory.Count>=300)thermalHistory.Dequeue();
                thermalHistory.Enqueue(Tuple.Create(DateTime.UtcNow,frame,timestamp));
            }
        }
        foreach(var meter in frame.Meters)
        {
            Queue<double> history;
            if(!trends.TryGetValue(meter.Id,out history)){history=new Queue<double>();trends[meter.Id]=history;}
            if(history.Count>=42)history.Dequeue();
            history.Enqueue(meter.Value);
            TrackMeter(meter);
        }
        CaptureFanSamples(frame.Fans);
        UpdateModelFans();
        CoolingCaption();
        RefreshThermalPage();
    }

    private void CaptureFanSamples(IEnumerable<FanReading> readings)
    {
        long oldest=Stopwatch.GetTimestamp()-30*Stopwatch.Frequency;
        foreach(var history in rpmHistory.Values)
            while(history.Count>0 && history.Peek().SampledAt<oldest)history.Dequeue();
        foreach(var fan in readings)
        {
            if(fan.SampledAt<=0 || fan.SampledAt<oldest)continue;
            Queue<FanReading> history;
            if(!rpmHistory.TryGetValue(fan.Id,out history))
            {history=new Queue<FanReading>();rpmHistory.Add(fan.Id,history);}
            if(history.Count>0 && history.Last().SampledAt>=fan.SampledAt)continue;
            if(history.Count==180)history.Dequeue();
            history.Enqueue(fan);
        }
        foreach(var id in rpmHistory.Where(x=>x.Value.Count==0).Select(x=>x.Key).ToArray())rpmHistory.Remove(id);
    }

    private string MappedBank(FanReading fan)
    {
        string group;
        return fanBindings.TryGetValue(LocalFanKey(fan.Id),out group)?group:fan.Group;
    }

    private void UpdateModelFans()
    {
        if(rig!=null)rig.FanReadings(RotorReadings());
    }

    private FanReading[][] RotorReadings()
    {
        var readings=new FanReading[ModelFanBanks.Length][];
        foreach(var bank in ModelFanBanks)
        {
            var group=FanSources(bank);
            var channels=new FanReading[FanPart.Count(bank)];
            for(int i=0;i<channels.Length;i++)channels[i]=LinkedFan(new FanPart(bank,i),group);
            readings[(int)bank]=channels;
        }
        return readings;
    }

    private string RotorKey(FanPart rotor){return "rotor/"+LocalFanKey(rotor.ToString());}

    private FanReading[] FanSources(FanBank bank)
    {
        var sources=FansInBank(bank.ToString());
        if(bank!=FanBank.Exhaust || sources.Length!=0)return sources;
        var chassis=FansInBank("Intake");
        return chassis.Length==1 && chassis[0].BoardChannel && !chassis[0].Pump ? chassis : sources;
    }

    private FanReading LinkedFan(FanPart rotor,FanReading[] group)
    {
        string source;
        if(fanBindings.TryGetValue(RotorKey(rotor),out source))
            return heat==null || String.IsNullOrEmpty(source)?null:heat.Fans.FirstOrDefault(f=>f.Id==source);
        if(group.Length==1)return group[0];
        if(rotor.Bank==FanBank.Graphics && rotor.Index==2 && group.Length==2 &&
            !String.IsNullOrEmpty(group[0].DeviceId) && group[0].DeviceId==group[1].DeviceId)return group[1];
        return rotor.Index<group.Length?group[rotor.Index]:null;
    }

    private bool SharedFanSource(FanReading fan)
    {
        return fan!=null && RotorReadings().SelectMany(bank=>bank).Count(source=>source==fan)>1;
    }

    private FanReading RunningFanTest()
    {
        return heat==null?null:heat.Fans.FirstOrDefault(f=>f.Mode=="test");
    }

    private FanReading WatchedFan()
    {
        return watchedFanId==null || heat==null?null:heat.Fans.FirstOrDefault(f=>f.Id==watchedFanId);
    }

    private void CoolingCaption()
    {
        if(coolingKey==null)return;
        var temp=heat==null?null:heat.Meters.FirstOrDefault(m=>m.Id.EndsWith("/temp")&&m.Unit=="°C");
        bool sensors=sheetKind=="cooling"&&!showFans;
        bool editingLight=lensOpen && !fanWorkspace && !sensors && sheetKind==null;
        BenchGlyph.On(lightsKey,"rgb",compactTools?"RGB":Ui.T("Цвет и эффекты"),editingLight?Ink.Mark:Ink.Soft);
        BenchGlyph.Describe(lightsKey,Ui.T("Открыть цвет и эффекты выбранной зоны"));
        BenchGlyph.On(coolingKey,"fan",compactTools?"":Ui.T("Вентиляторы"),thermalNotice!=null?Ink.Error:fanWorkspace?Ink.Mark:Ink.Soft);
        BenchGlyph.On(sensorsKey,"pulse",compactTools?"":Ui.T("Датчики"),sensors?Ink.Mark:Ink.Soft);
        BenchGlyph.Describe(coolingKey,Ui.T("Открыть вентиляторы")+
            (thermalNotice==null?"":" · "+Ui.T(thermalNotice)));
        BenchGlyph.Describe(sensorsKey,Ui.T("Открыть датчики компьютера")+(temp==null?"":" · "+temp.Value.ToString("0")+" °C"));
        lightsKey.BorderBrush=editingLight?Ink.Mark:Brushes.Transparent;
        coolingKey.BorderBrush=fanWorkspace?Ink.Mark:Brushes.Transparent;
        sensorsKey.BorderBrush=sensors?Ink.Mark:Brushes.Transparent;
        if(rig!=null)rig.FanTool=fanWorkspace;
        if(fanHint!=null)
        {
            fanHint.Visibility=fanWorkspace && sheetKind==null && rig!=null && stage.ActualWidth>=470 ? Visibility.Visible : Visibility.Collapsed;
            UpdateFanHint();
        }
        var running=sheetKind==null?RunningFanTest():null;
        if(stageTest!=null)
        {
            stageTest.Visibility=running==null?Visibility.Collapsed:Visibility.Visible;
            if(running!=null)
            {
                BenchGlyph.On(stageTest,"stop",Ui.Stock(running.Name)+"  ·  "+FanMode(running));
                BenchGlyph.Describe(stageTest,Ui.T("Завершить проверку вентилятора")+" · "+FanText(running));
                stageTest.IsEnabled=!fanCommandBusy;
            }
        }
        if(watchDisplay!=null)
        {
            BenchGlyph.Describe(watchClose,Ui.T("Снять индикатор оборотов"));
            BenchGlyph.Describe(watchSlower,Ui.T("Уменьшить скорость на 5%"));
            BenchGlyph.Describe(watchFaster,Ui.T("Увеличить скорость на 5%"));
            BenchGlyph.Describe(watchAuto,Ui.T("Вернуть управление драйверу"));
            bool shown=sheetKind==null && running==null && watchedFanId!=null;
            watchDisplay.Visibility=shown?Visibility.Visible:Visibility.Collapsed;
            if(shown)
            {
                var watched=WatchedFan();
                string value=FanRpmText(watched);
                string name=watched==null?Ui.T("Вентилятор"):Ui.Stock(watched.Name);
                string caption=stage.ActualWidth<500?value:name+"  ·  "+value;
                BenchGlyph.On(watchReadout,"pulse",caption,watched!=null && watched.Fresh(Stopwatch.GetTimestamp())?Ink.Mark:Ink.Soft);
                BenchGlyph.Describe(watchReadout,Ui.T("Открыть наблюдаемый вентилятор")+" · "+name+" · "+value+" · "+FanSignal(watched));
                bool can=CanTune(watched)&&!watched.Pump;
                watchSlower.Visibility=watchFaster.Visibility=can?Visibility.Visible:Visibility.Collapsed;
                watchAuto.Visibility=IsOwned(watched)?Visibility.Visible:Visibility.Collapsed;
                watchAuto.IsEnabled=!fanCommandBusy;
                if(can)
                {
                    watchSlower.IsEnabled=!fanCommandBusy&&WatchedDuty(watched)>Math.Max(CoolingGovernor.MinimumDuty,watched.Min.Value);
                    watchFaster.IsEnabled=!fanCommandBusy&&WatchedDuty(watched)<watched.Max.Value;
                }
            }
        }
        if(angleKey!=null)angleKey.Visibility=flat?Visibility.Collapsed:Visibility.Visible;
        RefreshSensorDock();
    }

    private void FanHoverCaption(FanPart? rotor)
    {
        hoveredRotor=rotor;
        UpdateFanHint();
    }
    private void UpdateFanHint()
    {
        if(fanHint==null || fanHint.Visibility!=Visibility.Visible)return;
        if(!hoveredRotor.HasValue)
        {
            fanHint.Text=Ui.T("Потяни за лопасть, чтобы прокрутить вентилятор");
            return;
        }
        var rotor=hoveredRotor.Value;
        var fan=LinkedFan(rotor,FanSources(rotor.Bank));
        fanHint.Text=BankText(rotor.Bank.ToString())+" "+(rotor.Index+1)+" · "+
            (fan==null?Ui.T("Датчик не привязан"):FanRpmText(fan))+
            (SharedFanSource(fan)?" · "+Ui.T("Общий тахометр"):"");
    }

    private void OpenLights()
    {
        fanWorkspace=false;showFans=false;CloseSheet();
        if(rig!=null)rig.CancelFanPreview();
        if(routeEdit)ToggleRoute();
        var link=Session.Profile.Get(Selected)??Session.Profile.Lights.FirstOrDefault();
        if(link==null)Diagnostics();
        else Select(link.Key);
    }

    private void OpenFans()
    {
        if(sheetKind=="cooling" && showFans){CloseSheet();return;}
        fanWorkspace=showFans=true;fanFilter=null;focusedRotor=null;
        CloseLens();Refresh(false);CoolingPage();
    }

    private void OpenSensors()
    {
        if(sheetKind=="cooling" && !showFans){CloseSheet();return;}
        fanWorkspace=false;showFans=false;fanFilter=null;
        CloseLens();CoolingPage();
    }

    private void ModelFan(FanPart rotor)
    {
        if(routeEdit){if(rotor.Bank==FanBank.Graphics)Pick(RigZone.Gpu);return;}
        Hover(null);CloseLens();
        fanWorkspace=showFans=true;focusedRotor=rotor;fanFilter=rotor.Bank.ToString();
        var reading=LinkedFan(rotor,FanSources(rotor.Bank));
        if(reading!=null)FanPage(reading.Id);
        else CoolingPage(rotor.Bank);
    }

    private FanReading[] FansInBank(string group)
    {
        return heat==null?new FanReading[0]:heat.Fans.Where(f=>group==null||MappedBank(f)==group)
            .OrderBy(f=>f.Id,StringComparer.Ordinal).ToArray();
    }

    private FanPart? RotorFor(FanReading fan)
    {
        var readings=RotorReadings();
        if(focusedRotor.HasValue)
        {
            var chosen=focusedRotor.Value;
            if(readings[(int)chosen.Bank][chosen.Index]==fan)return chosen;
        }
        foreach(var bank in ModelFanBanks)
        {
            int index=Array.IndexOf(readings[(int)bank],fan);
            if(index>=0)return new FanPart(bank,index);
        }
        return null;
    }

    private void PreviewRotor(FanPart rotor)
    {
        if(rig==null)return;
        fanWorkspace=true;CloseSheet();
        rig.ShowFan(rotor);rig.PreviewFan(rotor);
        CoolingCaption();
        Message(Ui.T("Предпросмотр вентилятора"),false,"draft");
    }

    private void WatchFan(string id,bool together=false)
    {
        var fan=CurrentFan();
        var rotor=fan==null?null:RotorFor(fan);
        watchedFanId=id;watchTogether=together;fanWorkspace=true;CloseSheet();
        if(rig!=null && rotor.HasValue)rig.ShowFan(rotor.Value);
        else if(rig!=null && fan!=null && fan.Pump)rig.FocusPart(RigZone.Screen);
        CoolingCaption();CoolingAnimation();
    }

    private static int WatchedDuty(FanReading fan)
    {
        return Math.Max(Math.Max(fan.Min.GetValueOrDefault(),CoolingGovernor.MinimumDuty),
            fan.FixedDuty??fan.Target??fan.Duty??0);
    }

    private void StepWatchedFan(int change)
    {
        var watched=WatchedFan();
        if(!CanTune(watched))return;
        int duty=Math.Max(Math.Max(watched.Min.Value,CoolingGovernor.MinimumDuty),Math.Min(watched.Max.Value,WatchedDuty(watched)+change));
        ChangeCooling(new CoolingCommand{Op="manual",Fan=watched.Id,Duty=duty,Together=watchTogether});
    }

    private void CameraAngles()
    {
        ShowSheet("angles",Ui.T("Ракурс корпуса"));
        var view=rig;
        if(view==null)return;
        var angles=new UniformGrid {Columns=2};
        rows.Children.Add(angles);
        MenuRow("open-side",Ui.T("Открытая сторона"),Ui.T("Вид с открытой стороны"),()=>{CloseSheet();view.Face(0,0);},false,angles);
        MenuRow("fan",Ui.T("Спереди"),Ui.T("Передние вентиляторы"),()=>{CloseSheet();view.Face(90,0);},false,angles);
        MenuRow("case-side",Ui.T("Закрытая сторона"),Ui.T("Боковая панель"),()=>{CloseSheet();view.Face(180,0);},false,angles);
        MenuRow("rear",Ui.T("Сзади"),Ui.T("Задняя панель и разъёмы"),()=>{CloseSheet();view.Face(-90,0);},false,angles);
        MenuRow("up",Ui.T("Сверху"),Ui.T("Вид на крышку корпуса"),()=>{CloseSheet();view.Face(0,90);},false,angles);
        MenuRow("down",Ui.T("Снизу"),Ui.T("Вид на дно корпуса"),()=>{CloseSheet();view.Face(0,-90);},false,angles);
        MenuRow("resetview",Ui.T("Исходный вид"),Ui.T("Вернуть положение камеры и масштаб"),()=>{CloseSheet();view.Reset();},false);
        InspectionAngles();
    }

    private void CoolingPage(FanBank? filter=null)
    {
        if(filter.HasValue){fanWorkspace=showFans=true;fanFilter=filter.Value.ToString();}
        ShowSheet("cooling",showFans?(fanFilter==null?Ui.T("Вентиляторы"):BankText(fanFilter)):Ui.T("Датчики"));
        autoAll=null;
        var quick=new WrapPanel { Margin=new Thickness(0,0,0,6) };
        if(showFans && fanFilter!=null)
            quick.Children.Add(Tool("prev",Ui.T("Все вентиляторы"),Ui.T("Показать все доступные каналы"),()=>{focusedRotor=null;fanFilter=null;CoolingPage();}));
        if(showFans)
        {
            autoAll=Tool("resetview",Ui.T("Все в авто"),Ui.T("Выключить кривые и проверки Blackout"),()=>ChangeCooling(new CoolingCommand{Op="reset-all"}));
            quick.Children.Add(autoAll);
            if(fanFilter==null)
            {
                quick.Children.Add(Tool("tune",Ui.T("Режимы"),Ui.T("Режимы для группы вентиляторов"),SystemCoolingPage));
                quick.Children.Add(Tool("route",Ui.T("Привязки"),Ui.T("Привязки роторов к датчикам"),FanLayoutPage));
            }
            if(!proof && !simulation)quick.Children.Add(Tool("locked",Ui.T("Доступ"),Ui.T("Доступ к вентиляторам"),CoolingAccessPage));
            FanBank bank;
            if(fanFilter!=null && rig!=null && Enum.TryParse(fanFilter,out bank))
            {
                var rotor=focusedRotor??new FanPart(bank,0);
                quick.Children.Add(Tool("play",Ui.T("Прокрутить модель"),Ui.T("Вращение только в предпросмотре"),()=>PreviewRotor(rotor)));
                if(focusedRotor.HasValue)
                    quick.Children.Add(Tool("tune",Ui.T("Датчик…"),Ui.T("Выбрать датчик этого вентилятора"),()=>RotorSourcePage(rotor)));
            }
        }
        if(simulation)
        {
            if(coolingSimulation==null)coolingSimulation=new CoolingSimulation();
            var load=Tool("pulse",coolingSimulation.Load?Ui.T("Под нагрузкой"):Ui.T("Простой"),Ui.T("Переключить вентиляторы между простоем и нагрузкой"),
                ()=>{coolingSimulation.Load=!coolingSimulation.Load;CoolingPage();UpdateCooling(new CoolingCommand());});
            quick.Children.Add(load);
        }
        if(quick.Children.Count>0)rows.Children.Add(quick);
        thermalLive=new StackPanel();rows.Children.Add(thermalLive);
        if(!showFans)
        {
            var export=new WrapPanel();
            export.Children.Add(Tool("copy",Ui.T("Скопировать показания"),Ui.T("Скопировать текущие показания датчиков"),CopyThermalStatus));
            export.Children.Add(Tool("journal","CSV",Ui.T("Сохранить историю датчиков за 5 минут"),SaveThermalHistory));
            rows.Children.Add(export);
        }
        strips.Clear();fanValues.Clear();
        RefreshThermalPage();
        if(heat==null)UpdateCooling(new CoolingCommand());
    }

    private void CopyThermalStatus()
    {
        if(heat==null || heat.Meters.Count+heat.Fans.Count==0)return;
        string snapshot=String.Join(Environment.NewLine,heat.Meters.Select(m=>Ui.Stock(m.Name)+"  "+m.Value.ToString("0.##",CultureInfo.CurrentUICulture)+
            (m.Capacity.HasValue&&m.Unit=="GiB"?" / "+m.Capacity.Value.ToString("0.##",CultureInfo.CurrentUICulture):"")+" "+m.Unit)
            .Concat(heat.Fans.Select(f=>Ui.Stock(f.Name)+"  "+FanText(f))));
        try {Clipboard.SetText(snapshot);Message(Ui.T("Показания скопированы"),false,"copy");}
        catch(System.Runtime.InteropServices.ExternalException){Message(Ui.T("Буфер обмена занят. Попробуй ещё раз."),true);}
    }

    private void SaveThermalHistory()
    {
        long oldest=Stopwatch.GetTimestamp()-300*Stopwatch.Frequency;
        var samples=thermalHistory.Where(s=>s.Item3>=oldest).ToArray();
        if(samples.Length==0)return;
        var dialog=new SaveFileDialog {Filter=Ui.T("Данные датчиков|*.csv"),FileName="Blackout-sensors.csv",AddExtension=true};
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            var csv=new List<string>{"utc,sensor,value,unit,capacity"};
            foreach(var sample in samples)
            {
                string time=sample.Item1.ToString("o",CultureInfo.InvariantCulture);
                foreach(var m in sample.Item2.Meters)csv.Add(Csv(time,Ui.Stock(m.Name),m.Value,m.Unit,m.Capacity));
                foreach(var fan in sample.Item2.Fans)
                {
                    var name=Ui.Stock(fan.Name);
                    if(fan.Fresh(sample.Item3))csv.Add(Csv(time,name,fan.Rpm.Value,"RPM",null));
                    if(fan.Duty.HasValue)csv.Add(Csv(time,name,fan.Duty.Value,"%",100));
                }
            }
            File.WriteAllLines(dialog.FileName,csv,new System.Text.UTF8Encoding(true));
            Message(Ui.T("Сохранена история датчиков"));
        }
        catch(Exception e){Message(e.GetBaseException().Message,true);}
    }
    private static string Csv(string time,string label,double value,string unit,double? capacity)
    {
        if(label.Length>0 && "=+-@".IndexOf(label[0])>=0)label="'"+label;
        return time+",\""+label.Replace("\"","\"\"")+"\","+value.ToString(CultureInfo.InvariantCulture)+",\""+unit+"\","+
            (capacity.HasValue?capacity.Value.ToString(CultureInfo.InvariantCulture):"");
    }

    private string FanText(FanReading fan)
    {
        if(fan==null)return Ui.T("Канал недоступен");
        return FanRpmText(fan)+
            (fan.Duty.HasValue?"  ·  "+fan.Duty+"%":"");
    }

    private static string FanRpmText(FanReading fan)
    {
        return fan!=null && fan.Fresh(Stopwatch.GetTimestamp())?fan.Rpm.Value+" "+Ui.T("об/мин"):Ui.T("Нет сигнала");
    }

    private static string FanSignal(FanReading fan)
    {
        if(fan==null)return Ui.T("Канал недоступен");
        if(fan.RpmSource=="sim")return Ui.T("Симулятор");
        if(fan.Fresh(Stopwatch.GetTimestamp()))
            return Ui.T("Тахометр")+" · "+fan.RpmSource;
        if(fan.DriverRpm.HasValue)return Ui.T("Значение драйвера")+" "+fan.DriverRpm+" "+Ui.T("об/мин");
        return Ui.T("Обороты недоступны");
    }

    private void RefreshThermalPage()
    {
        RefreshCoolingTools();
        if(sheetKind=="fan" || sheetKind=="fan-curve" || sheetKind=="fan-speed")
        {
            var selected=heat==null?null:heat.Fans.FirstOrDefault(f=>f.Id==fanPageId);
            bool can=CanTune(selected);
            if(currentFan!=null)
            {
                currentFan.Text=FanText(selected)+(selected!=null && selected.Temperature.HasValue?"  ·  "+selected.Temperature+" °C":"");
                currentFan.ToolTip=currentFan.Text+(selected==null?"":" · "+Ui.Stock(selected.Device))+
                    " · "+FanSignal(selected)+(selected!=null&&selected.Target.HasValue?" · "+Ui.T("Задано")+" "+selected.Target+"%":"");
                currentFanMode.Text=selected==null?"":FanMode(selected);
                currentFanMode.ToolTip=currentFanMode.Text;
            }
            string notice=thermalNotice??(selected==null || selected.AccessRequired && fanAccessReady?null:selected.ControlProblem);
            if(fanNotice!=null){fanNotice.Text=Ui.T(notice??"");fanNotice.Visibility=notice==null?Visibility.Collapsed:Visibility.Visible;}
            if(fanPlot!=null)
            {
                Queue<FanReading> history;
                fanPlot.Update(rpmHistory.TryGetValue(fanPageId,out history)?history.ToArray():new FanReading[0]);
            }
            if(curveApply!=null)curveApply.IsEnabled=can&&!fanCommandBusy;
            if(editFanCurve!=null)editFanCurve.IsEnabled=can&&!fanCommandBusy;
            if(manualFanKey!=null)manualFanKey.IsEnabled=can&&!fanCommandBusy;
            if(grantFanKey!=null)
            {
                grantFanKey.Visibility=!simulation && !fanAccessReady && selected!=null && selected.AccessRequired?Visibility.Visible:Visibility.Collapsed;
                grantFanKey.IsEnabled=!fanAccessBusy;
            }
            if(speedPanel!=null)speedPanel.Update(selected,can);
            foreach(var entry in fanPresets)
            {
                string mode=entry.Key;var button=entry.Value;
                bool chosen=UsesPreset(selected,mode);
                button.BorderBrush=chosen?Ink.Mark:Ink.Line;
                button.Background=chosen?Ink.Faint:Brushes.Transparent;
                button.IsEnabled=!fanCommandBusy && (chosen || (mode=="auto"?IsOwned(selected):can));
                AutomationProperties.SetItemStatus(button,chosen?Ui.T("Выбрано"):"");
            }
            if(testFanKey!=null)
            {
                bool running=selected!=null&&selected.Mode=="test";
                string tip=running?Ui.T("Завершить проверку вентилятора"):Ui.T("На 8 секунд повысить обороты выбранного вентилятора");
                BenchGlyph.On(testFanKey,running?"stop":"pulse",running?Ui.T("Завершить проверку"):Ui.T("Разгон · 8 с"));
                BenchGlyph.Describe(testFanKey,tip);
                testFanKey.IsEnabled=!fanCommandBusy&&(running||can);
            }
            return;
        }
        if(sheetKind!="cooling" || thermalLive==null)return;
        if(showFans)
        {
            if(autoAll!=null)autoAll.IsEnabled=!fanCommandBusy&&heat!=null&&heat.Managed;
            var list=FansInBank(fanFilter);
            if(fanValues.Count!=list.Length || list.Any(f=>!fanValues.ContainsKey(f.Id)) || list.Length==0)
            {
                thermalLive.Children.Clear(); fanValues.Clear();
                if(list.Length==0)ThermalLine(heat==null?Ui.T("Опрос датчиков…"):fanFilter!=null?
                    Ui.T("У этой группы пока нет привязанных датчиков."):Ui.T("Тахометры не обнаружены."));
                foreach(var reading in list)
                {
                    string id=reading.Id;
                    var button=Ink.Key("",Ui.T("Датчик вентилятора")+" · "+Ui.Stock(reading.Name),()=>{focusedRotor=null;FanPage(id);});
                    button.HorizontalContentAlignment=HorizontalAlignment.Stretch;button.MinHeight=46;
                    button.BorderBrush=Ink.Faint;
                    var line=new DockPanel();
                    var fanGlyph=BenchGlyph.Icon("fan",Ink.Soft);fanGlyph.Margin=new Thickness(1,0,9,0);
                    DockPanel.SetDock(fanGlyph,Dock.Left);line.Children.Add(fanGlyph);
                    var value=Ink.Label(FanText(reading),11,Ink.Mark,true);
                    DockPanel.SetDock(value,Dock.Right);line.Children.Add(value);
                    var title=Ink.Label(Ui.Stock(reading.Name),13,Ink.Paper);
                    title.Margin=new Thickness(0,0,8,0);title.TextTrimming=TextTrimming.CharacterEllipsis;
                    line.Children.Add(title);button.Content=line;
                    thermalLive.Children.Add(button);fanValues[id]=value;
                }
                if(heat!=null && heat.BoardStatus!=null)ThermalLine(Ui.T(heat.BoardStatus));
                else if(heat!=null && !heat.Fans.Any(f=>f.BoardChannel || f.RpmSource=="LHM"))
                {
                    if(boardProfile!=null && !boardAccessReady)
                    {
                        var setup=Tool("adapters",Ui.T("Подключить вентиляторы платы"),boardProfile.Product,CoolingAccessPage);
                        thermalLive.Children.Add(setup);
                    }
                    else ThermalLine(Ui.T("Драйвер платы не передал обороты корпусных вентиляторов и помпы."));
                }
            }
            foreach(var reading in list)
            {
                fanValues[reading.Id].Text=FanText(reading);
                fanValues[reading.Id].ToolTip=FanSignal(reading);
            }
        }
        else
        {
            var list=heat==null?new Meter[0]:heat.Meters.ToArray();
            if(strips.Count!=list.Length || list.Any(m=>!strips.ContainsKey(m.Id)) || list.Length==0)
            {
                thermalLive.Children.Clear();strips.Clear();
                if(list.Length==0)ThermalLine(heat==null?Ui.T("Опрос датчиков…"):Ui.T("Показания сейчас недоступны."));
                foreach(var reading in list)
                {
                    var id=reading.Id;
                    var strip=new ThermalStrip();
                    var details=Ink.Key("",Ui.Stock(reading.Name),()=>SensorPage(id));
                    details.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                    details.Padding=new Thickness(0);details.Content=strip;
                    thermalLive.Children.Add(details);strips[id]=strip;
                }
            }
            foreach(var reading in list)strips[reading.Id].Update(reading,trends[reading.Id].ToArray());
        }
    }

    private void ThermalLine(string value)
    {
        var label=Ink.Label(value,12,Ink.Soft);
        label.Margin=new Thickness(6,8,4,5);label.TextWrapping=TextWrapping.Wrap;
        thermalLive.Children.Add(label);
    }

    private string BankText(string bank)
    {
        switch(bank)
        {
            case "Intake": return Ui.T("Передние вентиляторы");
            case "Radiator": return Ui.T("Вентиляторы радиатора");
            case "Exhaust": return Ui.T("Задний вентилятор");
            case "Graphics": return Ui.T("Вентиляторы видеокарты");
            default: return Ui.T("Без привязки");
        }
    }

    private static bool IsOwned(FanReading fan)
    {
        return fan!=null && (fan.Mode=="curve" || fan.Mode=="manual" || fan.Mode=="test" || fan.Mode=="restoring");
    }

    private bool CanTune(FanReading fan)
    {
        return fan!=null && (fan.Adjustable || fan.AccessRequired && fanAccessReady) && fan.Fresh(Stopwatch.GetTimestamp()) &&
            fan.Min.HasValue && fan.Max.HasValue && fan.Max>=Math.Max(CoolingGovernor.MinimumDuty,fan.Min.Value) &&
            fan.Temperature.HasValue && fan.Temperature<CoolingGovernor.ReturnToAuto &&
            (fan.Mode=="auto" || fan.Mode=="curve" || fan.Mode=="manual" || fan.Mode=="test");
    }

    private static bool UsesPreset(FanReading fan,string preset)
    {
        return fan!=null && (preset=="auto"?fan.Mode=="auto":fan.Mode=="curve"&&fan.Preset==preset);
    }

    private static string PresetLabel(string preset)
    {
        switch(preset)
        {
            case "auto": return Ui.T("Авто");
            case "quiet": return Ui.T("Тихо");
            case "balanced": return Ui.T("Баланс");
            case "cool": return Ui.T("Холоднее");
            default: return Ui.T("Своя кривая");
        }
    }

    private static string FanMode(FanReading fan)
    {
        switch(fan.Mode)
        {
            case "auto": return Ui.T("Авто");
            case "curve": return PresetLabel(fan.Preset);
            case "manual": return Ui.T("Вручную")+" · "+fan.Target.GetValueOrDefault()+"%";
            case "test": return Ui.T("Проверка")+" · "+Math.Max(1,(fan.TestMilliseconds+999)/1000)+" "+Ui.T("с");
            case "external": return Ui.T("Внешнее управление");
            case "restoring": return Ui.T("Возврат в авто");
            default: return Ui.T("Мониторинг");
        }
    }

    private FanReading CurrentFan()
    {
        return heat==null?null:heat.Fans.FirstOrDefault(f=>f.Id==fanPageId);
    }

    private void FanPage(string id)
    {
        fanPageId=id;showFans=fanWorkspace=true;
        var fan=CurrentFan();
        if(fan==null){CoolingPage();return;}
        ShowSheet("fan",Ui.Stock(fan.Name));
        MountFanPanel();
        if(SharedFanSource(fan))Line(Ui.T("Общий тахометр. Скорость меняется для всего канала."));
        var operations=new WrapPanel{Margin=new Thickness(0,0,0,3)};
        var match=RotorFor(fan);
        if(match.HasValue && rig!=null)
            operations.Children.Add(Tool("play",Ui.T("Прокрутить модель"),Ui.T("Вращение только в предпросмотре"),()=>PreviewRotor(match.Value)));
        operations.Children.Add(Tool("pin",Ui.T("Следить"),Ui.T("Показать обороты на стенде"),()=>WatchFan(id)));
        if(fan.Pump)
        {
            if(CanTune(fan) || IsOwned(fan))
            {
                var full=Tool("pulse",Ui.T("Полная мощность"),Ui.T("Задать помпе 100%"),()=>
                    ChangeCooling(new CoolingCommand{Op="manual",Fan=id,Duty=100}));
                full.IsEnabled=CanTune(fan);
                operations.Children.Add(full);
                operations.Children.Add(Tool("resetview",Ui.T("Авто"),Ui.T("Вернуть управление драйверу"),()=>
                    ChangeCooling(new CoolingCommand{Op="auto",Fan=id})));
            }
            Line(Ui.T("Для помпы доступны штатный режим и 100%."));
        }
        else if(fan.Adjustable || fan.AccessRequired || IsOwned(fan))
        {
            var modes=new UniformGrid{Columns=stage.ActualWidth<370?2:4,Margin=new Thickness(0,0,0,7)};
            foreach(string preset in new[]{"auto","quiet","balanced","cool"})
            {
                string pick=preset;
                string caption=PresetLabel(preset);
                string description=preset=="auto"?Ui.T("Вернуть управление драйверу"):Ui.T("Включить режим ")+caption;
                var button=Ink.Key(caption,description,()=>
                {
                    if(UsesPreset(CurrentFan(),pick))return;
                    ChangeCooling(new CoolingCommand{Op=pick=="auto"?"auto":"curve",Preset=pick=="auto"?null:pick,Fan=id});
                });
                button.Padding=new Thickness(4,1,4,1);button.Margin=new Thickness(0,0,3,0);
                modes.Children.Add(button);fanPresets[preset]=button;
            }
            DockPanel.SetDock(modes,Dock.Top);panel.Children.Insert(panel.Children.Count-1,modes);
            testFanKey=Tool("pulse",Ui.T("Разгон · 8 с"),Ui.T("На 8 секунд повысить обороты выбранного вентилятора"),()=>
            {
                var live=CurrentFan();
                if(live==null)return;
                bool running=live.Mode=="test";
                if(!running && !CanTune(live))return;
                var rotor=RotorFor(live);
                if(!running && rig!=null)
                {
                    rig.CancelFanPreview();
                    if(rotor.HasValue)rig.ShowFan(rotor.Value);
                }
                ChangeCooling(new CoolingCommand {Op=running?"end-test":"test",Fan=id});
            });
            operations.Children.Add(testFanKey);
            editFanCurve=Tool("tune",Ui.T("Кривая…"),Ui.T("Настроить температурную кривую вручную"),()=>FanCurvePage(id));
            manualFanKey=Tool("tune",Ui.T("Скорость…"),Ui.T("Задать ручную скорость вентилятора"),()=>FanSpeedPage(id));
        }
        if(operations.Children.Count>0)rows.Children.Add(operations);
        if(editFanCurve!=null)
        {
            var controls=new WrapPanel{Margin=new Thickness(0,0,0,3)};
            controls.Children.Add(manualFanKey);controls.Children.Add(editFanCurve);rows.Children.Add(controls);
        }
        grantFanKey=Tool("unlock",Ui.T("Разрешить управление"),Ui.T("Одно подтверждение Windows"),()=>ChangeFanAccess(true));
        rows.Children.Add(grantFanKey);
        fanPlot=new FanHistoryPlot();
        rows.Children.Add(fanPlot);
        AttachSpinTestReadout();
        if(fan.ControlProblem==null && (!fan.Adjustable || fan.Mode=="external"))
            Line(Ui.T("Для этого канала доступны показания. Скоростью управляет контроллер."));
        if(focusedRotor.HasValue && match.HasValue && focusedRotor.Value.Equals(match.Value))
        {
            var rotor=match.Value;
            Item(Ui.T("Датчик этого вентилятора"),BankText(rotor.Bank.ToString())+" · "+(rotor.Index+1),()=>RotorSourcePage(rotor));
        }
        else Item(Ui.T("Привязка к модели"),BankText(MappedBank(fan)),()=>ChooseFanBank(id));
        foreach(var button in rows.Children.OfType<Button>())button.HorizontalContentAlignment=HorizontalAlignment.Left;
        RefreshThermalPage();
    }

    private void FanSpeedPage(string id)
    {
        fanPageId=id;
        var fan=CurrentFan();
        if(!CanTune(fan)){FanPage(id);return;}
        ShowSheet("fan-speed",Ui.T("Ручная скорость"));
        MountFanPanel();
        var rotor=RotorFor(fan);
        if(rig!=null && rotor.HasValue){rig.CancelFanPreview();rig.ShowFan(rotor.Value);}
        var deviceChannels=heat.Fans.Where(f=>fan.DeviceId!=null&&f.DeviceId==fan.DeviceId).ToArray();
        var controlPanel=new FanSpeedPanel(fan,deviceChannels.Length>1&&deviceChannels.Length==fan.ChannelCount&&deviceChannels.All(CanTune),(duty,together)=>
        {
            if(sheetKind=="fan-speed" && fanPageId==id && CanTune(CurrentFan()))
                ChangeCooling(new CoolingCommand{Op="manual",Fan=id,Duty=duty,Together=together});
        });
        speedPanel=controlPanel;rows.Children.Add(controlPanel);
        fanPlot=new FanHistoryPlot();rows.Children.Add(fanPlot);
        var controls=new WrapPanel();
        controls.Children.Add(Tool("resetview",Ui.T("Авто"),Ui.T("Вернуть управление драйверу"),()=>
        {
            controlPanel.CancelPending();
            ChangeCooling(new CoolingCommand{Op="auto",Fan=id,Together=controlPanel.Together});
        }));
        controls.Children.Add(Tool("pin",Ui.T("Следить"),Ui.T("Показать обороты на стенде"),()=>WatchFan(id,controlPanel.Together)));
        DockPanel.SetDock(controls,Dock.Bottom);panel.Children.Insert(panel.Children.Count-1,controls);
        RefreshThermalPage();
    }

    private void FanCurvePage(string id)
    {
        fanPageId=id;
        var fan=CurrentFan();
        if(fan==null || !CanTune(fan)){FanPage(id);return;}
        ShowSheet("fan-curve",Ui.T("Кривая вентилятора"));
        MountFanPanel();
        CoolingCommand saved;
        rememberedCurves.TryGetValue(LocalFanKey(id),out saved);
        var curve=new FanCurvePanel(fan,saved);
        fanCurvePanel=curve;curve.SetCompact(stage.ActualHeight<265);
        rows.Children.Add(curve);
        curveApply=Tool("send",Ui.T("Применить кривую"),Ui.T("Управлять скоростью до закрытия окна"),()=>
            ChangeCooling(new CoolingCommand{Op="curve",Fan=id,Low=curve.Low,Middle=curve.Middle}));
        curveApply.Background=Ink.B("#35332A");curveApply.BorderBrush=Ink.Mark;
        curveApply.HorizontalAlignment=HorizontalAlignment.Left;
        DockPanel.SetDock(curveApply,Dock.Bottom);panel.Children.Insert(panel.Children.Count-1,curveApply);
        RefreshThermalPage();
    }

    private void MountFanPanel()
    {
        var summary=new DockPanel {Margin=new Thickness(6,2,5,6),MinHeight=24};
        currentFan=Ink.Label("",14,Ink.Mark,true);currentFan.TextTrimming=TextTrimming.CharacterEllipsis;
        currentFanMode=Ink.Label("",11,Ink.Soft);
        currentFanMode.TextAlignment=TextAlignment.Right;currentFanMode.TextTrimming=TextTrimming.CharacterEllipsis;
        currentFanMode.Width=109;currentFanMode.Margin=new Thickness(8,0,0,0);
        DockPanel.SetDock(currentFanMode,Dock.Right);summary.Children.Add(currentFanMode);summary.Children.Add(currentFan);
        DockPanel.SetDock(summary,Dock.Top);panel.Children.Insert(panel.Children.Count-1,summary);
        fanNotice=Ink.Label("",12,Ink.Error);fanNotice.TextWrapping=TextWrapping.Wrap;fanNotice.Margin=new Thickness(5,2,4,4);
        rows.Children.Add(fanNotice);
        fanPresets.Clear();curveApply=null;testFanKey=null;editFanCurve=null;fanCurvePanel=null;fanPlot=null;
        speedPanel=null;manualFanKey=null;grantFanKey=null;
    }

    private void ChangeCooling(CoolingCommand command)
    {
        UpdateCooling(command);
    }

    private void ChooseFanBank(string id)
    {
        ShowSheet("fan-map",Ui.T("Привязка к модели"));
        foreach(string value in new[]{"","Intake","Radiator","Graphics","Exhaust"})
        {
            string bank=value;
            MenuRow("fan",BankText(bank),BankText(bank),()=>
            {
                fanBindings[LocalFanKey(id)]=bank;
                SaveFanBindings();
                UpdateModelFans();FanPage(id);
            },false);
        }
    }

    private void RotorSourcePage(FanPart rotor,bool fromLayout=false)
    {
        focusedRotor=rotor;
        rotorSourceParent=fromLayout?(Action)FanLayoutPage:()=>ModelFan(rotor);
        ShowSheet("fan-source",Ui.T("Датчик этого вентилятора"));
        var current=LinkedFan(rotor,FanSources(rotor.Bank));
        if(fromLayout)
        {
            var actions=new WrapPanel();
            if(rig!=null)actions.Children.Add(Tool("orbit",Ui.T("Найти в 3D"),Ui.T("Повернуть корпус к этому вентилятору"),()=>{CloseSheet();rig.ShowFan(rotor);}));
            if(current!=null)actions.Children.Add(Tool("pulse",Ui.T("Открыть канал"),Ui.T("Показать управление и обороты канала"),()=>FanPage(current.Id)));
            if(actions.Children.Count>0)rows.Children.Add(actions);
        }
        string assigned;
        bool custom=fanBindings.TryGetValue(RotorKey(rotor),out assigned);
        if(current!=null)Line(Ui.Stock(current.Name)+" · "+(SharedFanSource(current)?Ui.T("Общий тахометр"):FanRpmText(current)));
        if(current==null && custom && !String.IsNullOrEmpty(assigned))Line(Ui.T("Назначенный датчик отключён."));
        var auto=MenuRow("resetview",Ui.T("Автопривязка"),Ui.T("Восстановить привязку по умолчанию"),()=>SetRotorSource(rotor,null,fromLayout),false);
        var off=MenuRow("offline",Ui.T("Без датчика"),Ui.T("Отключить показания для этой модели"),()=>SetRotorSource(rotor,"",fromLayout),false);
        MarkSelection(auto,!custom);MarkSelection(off,custom && assigned=="");
        foreach(var fan in FansInBank(null))
        {
            var source=fan;
            var item=Item(Ui.Stock(fan.Name),FanText(fan),()=>SetRotorSource(rotor,source.Id,fromLayout));
            MarkSelection(item,custom && assigned==source.Id);
        }
    }

    private void SetRotorSource(FanPart rotor,string id,bool fromLayout=false)
    {
        var key=RotorKey(rotor);
        if(id==null)fanBindings.Remove(key);
        else fanBindings[key]=id;
        SaveFanBindings();
        UpdateModelFans();
        if(fromLayout)FanLayoutPage();
        else ModelFan(rotor);
    }

    private void SaveFanBindings()
    {
        try {if(!proof)BenchJson.WriteFile(Path.Combine(LocalState.Folder,"fan-layout.json"),fanBindings);}
        catch(IOException e){Record(e.Message);}
        catch(UnauthorizedAccessException e){Record(e.Message);}
    }
}
