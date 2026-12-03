// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

internal sealed partial class BenchWindow
{
    private enum CoolingScope { All, Graphics, Case }
    private CoolingScope coolingScope;
    private string applyingPreset,systemOutcome;
    private bool cancellingPreset,systemOutcomeError;
    private TextBlock systemCoolingNote, spinTestReadout;
    private Button systemAuto;
    private readonly Dictionary<string,Button> systemPresets=new Dictionary<string,Button>();
    private readonly Dictionary<FanPart,RotorRow> rotorRows=new Dictionary<FanPart,RotorRow>();
    private readonly Dictionary<string,SpinTestReading> spinTests=new Dictionary<string,SpinTestReading>();
    private Action rotorSourceParent;

    private sealed class SpinTestReading
    {
        internal int? Before, Peak;
        internal long SampledAt;
        internal bool Running, Lost;
    }

    private sealed class RotorRow
    {
        internal Button Button;
        internal TextBlock Title,Value;
        internal ContentControl Status;
        internal string Mark;
    }

    private static void MarkSelection(Button button,bool selected)
    {
        button.BorderBrush=selected?Ink.Mark:Ink.Faint;
        button.Background=selected?Ink.Faint:Brushes.Transparent;
        AutomationProperties.SetItemStatus(button,selected?Ui.T("Выбрано"):"");
    }

    private void SystemCoolingPage()
    {
        fanWorkspace=showFans=true;CloseLens();
        ShowSheet("cooling-modes",Ui.T("Режимы охлаждения"));
        systemPresets.Clear();
        var scopes=new WrapPanel{Margin=new Thickness(0,0,0,7)};
        foreach(var entry in new[]{CoolingScope.All,CoolingScope.Graphics,CoolingScope.Case})
        {
            var scope=entry;
            string label=Ui.T(scope==CoolingScope.All?"Все каналы":scope==CoolingScope.Graphics?"Видеокарта":"Корпус и CPU");
            var button=Ink.Key(label,label,()=>{coolingScope=scope;systemOutcome=null;SystemCoolingPage();});
            MarkSelection(button,scope==coolingScope);
            scopes.Children.Add(button);
        }
        rows.Children.Add(scopes);
        var modes=new WrapPanel();
        foreach(var value in new[]{"quiet","balanced","cool"})
        {
            string preset=value;
            var button=Tool(preset=="cool"?"fan":"pulse",PresetLabel(preset),Ui.T("Включить режим ")+PresetLabel(preset),
                ()=>ApplySystemPreset(preset,coolingScope));
            button.Margin=new Thickness(0,0,4,0);
            modes.Children.Add(button);systemPresets[preset]=button;
        }
        rows.Children.Add(modes);
        systemAuto=Tool("resetview",Ui.T("Все в авто"),Ui.T("Выключить кривые и проверки Blackout"),()=>
        {
            if(applyingPreset!=null){cancellingPreset=true;RefreshSystemCooling();return;}
            systemOutcome=null;
            ChangeCooling(new CoolingCommand{Op="reset-all"});
        });
        systemAuto.HorizontalAlignment=HorizontalAlignment.Left;rows.Children.Add(systemAuto);
        systemCoolingNote=Ink.Label("",12,Ink.Soft);
        systemCoolingNote.TextWrapping=TextWrapping.Wrap;systemCoolingNote.Margin=new Thickness(5,8,5,4);
        rows.Children.Add(systemCoolingNote);
        Line(Ui.T("Помпа работает в своём режиме. Кривые действуют до закрытия Blackout."));
        RefreshSystemCooling();
        UpdateCooling(new CoolingCommand());
    }

    private FanReading[] SystemPresetFans(CoolingScope scope)
    {
        if(heat==null)return new FanReading[0];
        return heat.Fans.Where(f=>!f.Pump && f.Mode!="test" && CanTune(f) &&
            (scope==CoolingScope.All || scope==CoolingScope.Graphics && GraphicsChannel(f) ||
             scope==CoolingScope.Case && (f.BoardChannel || f.Group=="Radiator" || f.Group=="Intake" || f.Group=="Exhaust")))
            .ToArray();
    }

    private static bool GraphicsChannel(FanReading fan)
    {
        return fan.Group=="Graphics" || fan.RpmSource=="NVAPI";
    }

    private void RefreshSystemCooling()
    {
        if(sheetKind!="cooling-modes" || systemCoolingNote==null)return;
        var fans=SystemPresetFans(coolingScope);
        foreach(var item in systemPresets)
        {
            bool selected=fans.Length>0 && fans.All(f=>UsesPreset(f,item.Key));
            MarkSelection(item.Value,selected);
            item.Value.IsEnabled=fans.Length>0 && !selected && !fanCommandBusy && !fanAccessBusy;
        }
        if(systemAuto!=null)
        {
            bool busy=applyingPreset!=null;
            BenchGlyph.On(systemAuto,busy?"stop":"resetview",Ui.T(busy?"Остановить переключение":"Все в авто"));
            BenchGlyph.Describe(systemAuto,Ui.T(busy?"Остановить переключение":"Выключить кривые и проверки Blackout"));
            systemAuto.IsEnabled=busy?!cancellingPreset:!fanCommandBusy && heat!=null && heat.Managed;
        }
        systemCoolingNote.Foreground=applyingPreset==null && systemOutcome!=null && systemOutcomeError?Ink.Error:Ink.Soft;
        systemCoolingNote.Text=applyingPreset!=null?Ui.T(cancellingPreset?"Восстановление режимов…":"Переключение режима…"):
            systemOutcome??(
            fans.Length==0?Ui.T("Нет готовых к регулировке каналов в этой группе."):
            String.Format(CultureInfo.CurrentUICulture,Ui.T("Доступно каналов: {0}"),fans.Length)+"\n"+
            String.Join(", ",fans.Select(f=>Ui.Stock(f.Name))));
    }

    private async void ApplySystemPreset(string preset,CoolingScope scope)
    {
        if(closed || !ready || fanAccessBusy || fanCommandBusy)return;
        if(thermalBusy){queuedCooling=()=>ApplySystemPreset(preset,scope);return;}
        var targets=SystemPresetFans(scope).Where(f=>!UsesPreset(f,preset)).ToArray();
        if(targets.Length==0)return;
        int ticket=coolingGeneration;
        Func<bool> current=()=>!closed && ticket==coolingGeneration;
        thermalBusy=fanCommandBusy=true;applyingPreset=preset;cancellingPreset=false;systemOutcome=null;
        RefreshThermalPage();
        try
        {
            var result=await CoolingBatch.Apply(preset,targets,async command=>
            {
                var frame=await ExchangeCooling(command);
                if(current())AcceptCooling(frame);
                return frame;
            },current,()=>cancellingPreset);
            if(!current())return;
            systemOutcomeError=result!=CoolingBatchResult.Applied && !(result==CoolingBatchResult.Restored && cancellingPreset);
            systemOutcome=result==CoolingBatchResult.Applied?
                PresetLabel(preset)+" · "+String.Format(CultureInfo.CurrentUICulture,Ui.T("Изменено каналов: {0}"),targets.Length):
                Ui.T(result==CoolingBatchResult.Restored?cancellingPreset?"Переключение остановлено. Прежние режимы восстановлены.":
                "Групповой режим отклонён. Прежние режимы восстановлены.":"Групповой режим прерван. Проверь режимы каналов.");
            Message(systemOutcome,systemOutcomeError,systemOutcomeError?"error":"sent");
        }
        catch(Exception error)
        {
            if(current())
            {
                CoolingFailed(error,false);
                systemOutcome=Ui.T(thermalNotice);systemOutcomeError=true;
                Message(systemOutcome,true);
            }
        }
        finally
        {
            if(ticket==coolingGeneration)applyingPreset=null;
            FinishCooling(ticket,true);
        }
    }

    private void FanLayoutPage()
    {
        fanWorkspace=showFans=true;CloseLens();
        ShowSheet("fan-layout",Ui.T("Привязки вентиляторов"));
        rotorRows.Clear();
        foreach(var bank in ModelFanBanks)
        {
            var heading=Ink.Label(BankText(bank.ToString()),11,Ink.Soft);
            heading.Margin=new Thickness(7,8,0,2);rows.Children.Add(heading);
            for(int index=0;index<FanPart.Count(bank);index++)
            {
                var rotor=new FanPart(bank,index);
                var key=Ink.Key("","",()=>RotorSourcePage(rotor,true));
                key.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                key.Padding=new Thickness(8,1,8,1);key.BorderBrush=Ink.Faint;
                var line=new DockPanel();
                var number=Ink.Label((rotor.Index+1).ToString("00",CultureInfo.InvariantCulture),12,Ink.Soft,true);
                number.Width=33;DockPanel.SetDock(number,Dock.Left);line.Children.Add(number);
                var arrow=BenchGlyph.Icon("next",Ink.Dim,14);
                DockPanel.SetDock(arrow,Dock.Right);line.Children.Add(arrow);
                var value=Ink.Label("",11,Ink.Mark,true);
                value.Margin=new Thickness(5,0,6,0);DockPanel.SetDock(value,Dock.Right);line.Children.Add(value);
                var status=new ContentControl{Width=20,VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(status,Dock.Left);line.Children.Add(status);
                var title=Ink.Label("",12,Ink.Paper);title.TextTrimming=TextTrimming.CharacterEllipsis;
                line.Children.Add(title);key.Content=line;
                rows.Children.Add(key);rotorRows.Add(rotor,new RotorRow{Button=key,Title=title,Value=value,Status=status});
            }
        }
        RefreshFanLayout();
        UpdateCooling(new CoolingCommand());
    }

    private void RefreshFanLayout()
    {
        if(sheetKind!="fan-layout" || rotorRows.Count==0)return;
        var readings=RotorReadings();
        var shared=readings.SelectMany(g=>g).Where(f=>f!=null).GroupBy(f=>f.Id)
            .Where(g=>g.Count()>1).Select(g=>g.Key).ToArray();
        foreach(var entry in rotorRows)
        {
            var rotor=entry.Key;var row=entry.Value;
            var fan=readings[(int)rotor.Bank][rotor.Index];
            string assigned;
            bool custom=fanBindings.TryGetValue(RotorKey(rotor),out assigned);
            bool linked=fan!=null && shared.Contains(fan.Id);
            string label=fan==null?Ui.T(custom && assigned!=""?"Датчик отключён":"Без датчика"):Ui.Stock(fan.Name);
            string value=fan==null?"—":FanRpmText(fan);
            string number=(rotor.Index+1).ToString("00",CultureInfo.InvariantCulture);
            string help=BankText(rotor.Bank.ToString())+" "+number+" · "+label+" · "+value+
                (linked?" · "+Ui.T("Общий тахометр"):"");
            if(Equals(row.Button.ToolTip,help))continue;
            var mark=linked?"route":fan==null?"offline":"pulse";
            if(row.Mark!=mark)
            {
                row.Mark=mark;row.Status.Content=BenchGlyph.Icon(mark,linked?Ink.Mark:Ink.Soft,15);
            }
            row.Title.Text=label;row.Value.Text=value;row.Value.Foreground=fan==null?Ink.Dim:Ink.Mark;
            BenchGlyph.Describe(row.Button,help);
        }
    }

    private void CaptureSpinTests(ThermalFrame before,ThermalFrame next,long now)
    {
        foreach(var fan in next.Fans.Where(f=>f.Mode=="test"))
        {
            SpinTestReading trace;
            if(!spinTests.TryGetValue(fan.Id,out trace) || !trace.Running)
            {
                var original=before==null?null:before.Fans.FirstOrDefault(f=>f.Id==fan.Id);
                int? rpm=original!=null && original.Fresh(now)?original.Rpm:null;
                spinTests[fan.Id]=new SpinTestReading{Before=rpm,Running=true,SampledAt=fan.SampledAt};
                continue;
            }
            if(fan.Fresh(now) && fan.SampledAt>trace.SampledAt)
            {
                trace.Peak=Math.Max(trace.Peak.GetValueOrDefault(),fan.Rpm.Value);
                trace.SampledAt=fan.SampledAt;
            }
        }
        foreach(var entry in spinTests.Where(p=>p.Value.Running))
        {
            var fan=next.Fans.FirstOrDefault(f=>f.Id==entry.Key);
            if(fan!=null && fan.Mode=="test")continue;
            entry.Value.Running=false;
            entry.Value.Lost=fan==null || !fan.Fresh(now);
        }
    }

    private void AttachSpinTestReadout()
    {
        spinTestReadout=Ink.Label("",11,Ink.Soft);
        spinTestReadout.Margin=new Thickness(5,2,5,4);
        spinTestReadout.TextWrapping=TextWrapping.Wrap;
        rows.Children.Add(spinTestReadout);
    }

    private void RefreshSpinTest()
    {
        if(sheetKind!="fan" || spinTestReadout==null)return;
        SpinTestReading test;
        if(!spinTests.TryGetValue(fanPageId,out test)){spinTestReadout.Visibility=Visibility.Collapsed;return;}
        spinTestReadout.Visibility=Visibility.Visible;
        string units=" "+Ui.T("об/мин");
        string before=test.Before.HasValue?test.Before.Value+units:"—";
        string peak=test.Peak.HasValue?test.Peak.Value+units:"—";
        spinTestReadout.Text=String.Format(CultureInfo.CurrentUICulture,
            Ui.T(test.Running?"Проверка: старт {0}, пик {1}":"Последняя проверка: старт {0}, пик {1}"),before,peak)+
            (test.Lost?" · "+Ui.T("Нет сигнала"):"");
    }

    private void RefreshCoolingTools()
    {
        RefreshSystemCooling();
        RefreshFanLayout();
        RefreshSpinTest();
        RefreshSensorPage();
    }

    private void ResetCoolingTools()
    {
        applyingPreset=null;systemOutcome=null;cancellingPreset=false;
        spinTests.Clear();
        meterSpans.Clear();
        rotorRows.Clear();
        rotorSourceParent=null;
        ResetSensorDock();
    }
}
