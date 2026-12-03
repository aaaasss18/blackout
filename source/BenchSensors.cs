// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

internal sealed partial class BenchWindow
{
    private const int SensorPinLimit=3;
    private readonly List<string> localSensorPins=new List<string>(),simSensorPins=new List<string>();
    private readonly Dictionary<string,MeterSpan> meterSpans=new Dictionary<string,MeterSpan>();
    private readonly Dictionary<string,Button> sensorReadouts=new Dictionary<string,Button>();
    private StackPanel sensorDock;
    private Button sensorPinKey,sensorResetKey,sensorHistoryKey;
    private string sensorPageId;
    private SensorTimeline sensorTrace;
    private int sensorPeriod=60;
    private long sensorHistoryStamp=-1;
    private TextBlock sensorLow,sensorNow,sensorHigh,sensorUnavailable;
    private List<string> SensorPins {get{return simulation?simSensorPins:localSensorPins;}}
    private string SensorPinPath {get{return Path.Combine(LocalState.Folder,"sensor-pins.json");}}

    private sealed class MeterSpan
    {
        internal string Name,Unit;
        internal double Low,High;
    }

    private void SetupSensorDock()
    {
        sensorDock=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
            VerticalAlignment=VerticalAlignment.Bottom,Background=Ink.Panel,Margin=new Thickness(0,0,17,13),Visibility=Visibility.Collapsed};
        stage.Children.Add(sensorDock);
        if(proof)return;
        try
        {
            var path=new FileInfo(SensorPinPath);
            if(!path.Exists || path.Length>8192)return;
            var saved=BenchJson.Read<Dictionary<string,string[]>>(File.ReadAllBytes(path.FullName));
            if(saved==null)return;
            string[] ids;
            if(saved.TryGetValue("local",out ids))localSensorPins.AddRange(ValidPins(ids));
            if(saved.TryGetValue("sim",out ids))simSensorPins.AddRange(ValidPins(ids));
        }
        catch(IOException e){Record(e.Message);}
        catch(UnauthorizedAccessException e){Record(e.Message);}
        catch(SerializationException e){Record(e.Message);}
    }

    private static IEnumerable<string> ValidPins(string[] ids)
    {
        return (ids??new string[0]).Where(id=>!String.IsNullOrEmpty(id) && id.Length<=200 && !id.Any(Char.IsControl))
            .Distinct(StringComparer.Ordinal).Take(SensorPinLimit);
    }

    private void TrackMeter(Meter meter)
    {
        MeterSpan span;
        if(!meterSpans.TryGetValue(meter.Id,out span) || span.Unit!=meter.Unit)
            meterSpans[meter.Id]=new MeterSpan{Name=meter.Name,Unit=meter.Unit,Low=meter.Value,High=meter.Value};
        else
        {
            span.Name=meter.Name;
            span.Low=Math.Min(span.Low,meter.Value);
            span.High=Math.Max(span.High,meter.Value);
        }
    }

    private Meter FindMeter(string id)
    {
        return heat==null?null:heat.Meters.FirstOrDefault(m=>m.Id==id);
    }

    private void SensorPage(string id)
    {
        sensorPageId=id;
        MeterSpan span;
        ShowSheet("sensor",meterSpans.TryGetValue(id,out span)?Ui.Stock(span.Name):Ui.T("Датчик"));
        var commands=new WrapPanel{Margin=new Thickness(0,0,0,5)};
        sensorPinKey=Tool("pin","",Ui.T("Закрепить показание на стенде"),()=>ToggleSensorPin(id));
        sensorResetKey=Tool("resetview",Ui.T("Сбросить мин/макс"),Ui.T("Начать новый отсчёт минимума и пика"),()=>ResetMeterSpan(id));
        commands.Children.Add(sensorPinKey);commands.Children.Add(sensorResetKey);
        sensorHistoryKey=Tool("pulse","",Ui.T("Переключить 1 и 5 минут истории"),()=>
        {
            sensorPeriod=sensorPeriod==60?300:60;
            sensorHistoryStamp=-1;RefreshSensorPage();
        });
        commands.Children.Add(sensorHistoryKey);rows.Children.Add(commands);
        var scale=new UniformGrid{Columns=3,Margin=new Thickness(6,5,6,8)};
        sensorLow=SensorValue(scale,Ui.T("Минимум"),false);
        sensorNow=SensorValue(scale,Ui.T("Сейчас"),true);
        sensorHigh=SensorValue(scale,Ui.T("Пик"),false);
        rows.Children.Add(scale);
        sensorTrace=new SensorTimeline{Height=stage.ActualHeight<245?48:73};
        sensorHistoryStamp=-1;rows.Children.Add(sensorTrace);
        sensorUnavailable=Ink.Label(Ui.T("Показания сейчас недоступны."),12,Ink.Soft);
        sensorUnavailable.TextWrapping=TextWrapping.Wrap;sensorUnavailable.Margin=new Thickness(5,4,5,0);
        rows.Children.Add(sensorUnavailable);
        RefreshSensorPage();
        UpdateCooling(new CoolingCommand());
    }

    private static TextBlock SensorValue(Panel parent,string title,bool current)
    {
        var cell=new StackPanel{Margin=new Thickness(0,0,4,0)};
        cell.Children.Add(Ink.Label(title,11,Ink.Soft));
        var value=Ink.Label("—",current?18:15,current?Ink.Mark:Ink.Paper,true);
        value.TextTrimming=TextTrimming.CharacterEllipsis;
        cell.Children.Add(value);parent.Children.Add(cell);
        return value;
    }

    private void RefreshSensorPage()
    {
        if(sheetKind!="sensor" || sensorTrace==null)return;
        var meter=FindMeter(sensorPageId);
        MeterSpan span;meterSpans.TryGetValue(sensorPageId,out span);
        sensorLow.Text=span==null?"—":MeterText(span.Low,span.Unit);
        sensorHigh.Text=span==null?"—":MeterText(span.High,span.Unit);
        sensorNow.Text=meter==null?"—":MeterText(meter.Value,meter.Unit);
        sensorResetKey.IsEnabled=meter!=null;
        sensorTrace.Visibility=meter==null?Visibility.Collapsed:Visibility.Visible;
        sensorHistoryKey.IsEnabled=meter!=null;
        BenchGlyph.On(sensorHistoryKey,"pulse",sensorPeriod==60?Ui.T("1 мин"):Ui.T("5 мин"));
        sensorUnavailable.Visibility=meter==null?Visibility.Visible:Visibility.Collapsed;
        long stamp=thermalHistory.Count==0?0:thermalHistory.Last().Item3;
        if(meter!=null && stamp!=sensorHistoryStamp)
        {
            double seconds=sensorPeriod;
            sensorHistoryStamp=stamp;
            var values=from frame in thermalHistory
                       let age=(stamp-frame.Item3)/(double)Stopwatch.Frequency
                       where age<=seconds
                       from found in frame.Item2.Meters
                       where found.Id==meter.Id && found.Unit==meter.Unit
                       select new Point(seconds-age,found.Value);
            sensorTrace.Update(values.ToArray(),meter,sensorPeriod);
        }
        bool pinned=SensorPins.Contains(sensorPageId);
        BenchGlyph.On(sensorPinKey,pinned?"pinned":"pin",Ui.T(pinned?"Снять со стенда":"Закрепить"),pinned?Ink.Mark:Ink.Soft);
        BenchGlyph.Describe(sensorPinKey,Ui.T(pinned?"Снять показание со стенда":"Закрепить показание на стенде"));
        sensorPinKey.IsEnabled=pinned || meter!=null;
        MarkSelection(sensorPinKey,pinned);
    }

    private void ResetMeterSpan(string id)
    {
        var meter=FindMeter(id);
        if(meter==null)return;
        meterSpans.Remove(id);TrackMeter(meter);
        RefreshSensorPage();
    }

    private void ToggleSensorPin(string id)
    {
        if(!SensorPins.Remove(id))
        {
            if(FindMeter(id)==null)return;
            if(SensorPins.Count==SensorPinLimit){Message(Ui.T("На стенде уже три датчика. Сними один из них."),true);return;}
            SensorPins.Add(id);
        }
        if(!proof)
        {
            try {BenchJson.WriteFile(SensorPinPath,new Dictionary<string,string[]>{{"local",localSensorPins.ToArray()},{"sim",simSensorPins.ToArray()}});}
            catch(IOException e){Record(e.Message);}
            catch(UnauthorizedAccessException e){Record(e.Message);}
        }
        ResetSensorDock();RefreshSensorDock();RefreshSensorPage();CoolingAnimation();
    }

    private void ResetSensorDock()
    {
        sensorReadouts.Clear();
        if(sensorDock!=null)sensorDock.Children.Clear();
    }

    private void RefreshSensorDock()
    {
        if(sensorDock==null)return;
        bool visible=sheetKind==null && !lensOpen && SensorPins.Count>0 && stage.ActualWidth>=260;
        sensorDock.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        if(!visible)return;
        sensorDock.Margin=new Thickness(0,0,17,watchedFanId!=null && stage.ActualWidth<650?60:13);
        foreach(string id in SensorPins)
        {
            Button key;
            if(!sensorReadouts.TryGetValue(id,out key))
            {
                string selected=id;
                key=Tool("pulse","",Ui.T("Открыть датчик"),()=>SensorPage(selected));
                key.Padding=new Thickness(6,1,6,1);
                sensorReadouts[id]=key;sensorDock.Children.Add(key);
            }
            var meter=FindMeter(id);
            MeterSpan span;meterSpans.TryGetValue(id,out span);
            string unit=meter!=null?meter.Unit:span==null?"":span.Unit;
            string name=meter!=null?meter.Name:span==null?Ui.T("Датчик"):span.Name;
            string value=meter==null?"—":MeterText(meter.Value,meter.Unit);
            if(stage.ActualWidth>=470)
            {
                var shortName=SensorShortName(id,name);
                if(shortName!="")value=shortName+" "+value;
            }
            BenchGlyph.On(key,unit=="°C"?"temp":unit=="GiB"?"ram":"pulse",value,meter==null?Ink.Dim:Ink.Mark);
            var description=Ui.Stock(name)+" · "+(meter==null?Ui.T("Нет сигнала"):MeterText(meter.Value,meter.Unit))+
                (span==null?"":" · "+Ui.T("Пик")+" "+MeterText(span.High,span.Unit));
            if(!Equals(key.ToolTip,description))BenchGlyph.Describe(key,description);
        }
    }

    private static string SensorShortName(string id,string name)
    {
        if(id=="ram")return "RAM";
        if(id.EndsWith("/vram",StringComparison.Ordinal))return "VRAM";
        if(name.IndexOf("CPU",StringComparison.OrdinalIgnoreCase)>=0)return "CPU";
        if(name.IndexOf("GPU",StringComparison.OrdinalIgnoreCase)>=0)return "GPU";
        return "";
    }

    private static string MeterText(double value,string unit)
    {
        return value.ToString(unit=="GiB"?"0.0":"0",CultureInfo.CurrentUICulture)+(unit=="%"?"":" ")+unit;
    }
}
