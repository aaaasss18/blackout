// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

internal sealed class ThermalStrip : Border
{
    private readonly TextBlock title=Ink.Label("",13,Ink.Paper);
    private readonly TextBlock number=Ink.Label("",13,Ink.Mark,true);
    private readonly Sparkline trace=new Sparkline {Width=72,Height=24,Margin=new Thickness(9,0,9,0)};
    internal ThermalStrip()
    {
        BorderBrush=Ink.Faint;BorderThickness=new Thickness(0,0,0,1);
        MinHeight=37;Padding=new Thickness(7,1,7,1);
        var line=new DockPanel();Child=line;
        DockPanel.SetDock(number,Dock.Right);line.Children.Add(number);
        DockPanel.SetDock(trace,Dock.Right);line.Children.Add(trace);
        title.TextTrimming=TextTrimming.CharacterEllipsis;line.Children.Add(title);
    }
    internal void Update(Meter meter,double[] history)
    {
        var format=CultureInfo.CurrentUICulture;
        var label=Ui.Stock(meter.Name);
        string digits=meter.Unit=="GiB"?"0.0":"0";
        string amount=meter.Value.ToString(digits,format);
        if(meter.Unit=="GiB"&&meter.Capacity.HasValue)amount+=" / "+meter.Capacity.Value.ToString(digits,format);
        title.Text=label;number.Text=amount+" "+meter.Unit;
        string text=label+" · "+number.Text;
        if(!Equals(ToolTip,text)){ToolTip=text; AutomationProperties.SetName(this,text);}
        trace.Set(history,Math.Max(1,meter.Capacity??(meter.Unit=="°C"?100:history.DefaultIfEmpty(0).Max()*1.12)));
    }
    private sealed class Sparkline : FrameworkElement
    {
        private double[] samples=new double[0];
        private double limit=1;
        internal void Set(double[] values,double capacity)
        {
            samples=values;limit=capacity;InvalidateVisual();
        }
        protected override void OnRender(DrawingContext d)
        {
            var pen=Ink.P(Ink.Line);
            Ink.L(d,pen,0,ActualHeight-3,ActualWidth,ActualHeight-3);
            if(samples.Length<2)return;
            double dx=ActualWidth/41;
            var line=new StreamGeometry();
            using(var path=line.Open())
                for(int i=0;i<samples.Length;i++)
                {
                    var p=new Point(ActualWidth-(samples.Length-1-i)*dx,ActualHeight-3-(ActualHeight-6)*Math.Min(1,samples[i]/limit));
                    if(i==0)path.BeginFigure(p,false,false);else path.LineTo(p,true,false);
                }
            line.Freeze();d.DrawGeometry(null,Ink.P(Ink.Mark),line);
        }
    }
}

internal sealed class FanHistoryPlot : FrameworkElement
{
    private FanReading[] readings=new FanReading[0];
    private long now;
    private int? peak;
    internal FanHistoryPlot()
    {
        Height=66;Margin=new Thickness(5,7,5,3);
    }
    internal void Update(FanReading[] sampled)
    {
        now=Stopwatch.GetTimestamp();
        readings=sampled;
        peak=readings.Where(r=>r.Rpm.HasValue).Select(r=>r.Rpm).DefaultIfEmpty().Max();
        string label=Ui.T("Обороты за 30 секунд");
        if(peak.HasValue)label+=" · "+Ui.T("Пик")+" "+peak.Value+" "+Ui.T("об/мин");
        if(!Equals(ToolTip,label)){ToolTip=label;AutomationProperties.SetName(this,label);}
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext d)
    {
        double w=ActualWidth;
        if(w<74)return;
        const double top=24,bottom=60;
        Ink.Text(d,Ui.T("Обороты за 30 секунд"),0,2,Ink.Soft,11);
        string value=peak.HasValue?Ui.T("Пик")+" "+peak.Value+" "+Ui.T("об/мин"):Ui.T("Нет сигнала");
        if(w>=257)
        {
            var label=new FormattedText(value,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,Ink.Mono,11,
                peak.HasValue?Ink.Mark:Ink.Soft,Ink.PixelsPerDip);
            d.DrawText(label,new Point(w-label.Width-1,2));
        }
        for(int i=0;i<=6;i++)
        {
            double x=1+i*(w-3)/6;
            Ink.L(d,Ink.P(Ink.Faint),x,top,x,bottom);
        }
        Ink.L(d,Ink.P(Ink.Line),1,bottom,w-2,bottom);
        if(!peak.HasValue)return;
        double scale=Math.Max(300,Math.Ceiling(peak.Value/300d)*300);
        Point? previous=null;
        FanReading last=null;
        var trace=Ink.P(Ink.Mark,1.45);
        var line=new StreamGeometry();
        using(var path=line.Open())
        {
            foreach(var reading in readings)
            {
                if(!reading.Rpm.HasValue){previous=null;last=null;continue;}
                double ago=(now-reading.SampledAt)/(double)Stopwatch.Frequency;
                if(ago<0 || ago>30)continue;
                var point=new Point(1+(1-ago/30)*(w-3),bottom-(bottom-top)*reading.Rpm.Value/scale);
                if(previous.HasValue && last.Fresh(reading.SampledAt))path.LineTo(point,true,false);
                else path.BeginFigure(point,false,false);
                last=reading;previous=point;
            }
        }
        line.Freeze();
        d.DrawGeometry(null,trace,line);
        if(previous.HasValue)d.DrawEllipse(last.Fresh(now)?Ink.Mark:Ink.Soft,null,previous.Value,2.3,2.3);
    }
}

internal sealed class SensorTimeline : FrameworkElement
{
    private Point[] samples=new Point[0];
    private double low,high=100;
    private int seconds=60;
    internal SensorTimeline(){Height=73;Margin=new Thickness(6,1,6,3);}

    internal void Update(Point[] readings,Meter meter,int period)
    {
        samples=readings;
        seconds=period;
        double min=samples.Select(p=>p.Y).DefaultIfEmpty(meter.Value).Min();
        double max=samples.Select(p=>p.Y).DefaultIfEmpty(meter.Value).Max();
        if(meter.Unit=="°C")
        {
            low=Math.Floor((min-1)/5)*5;
            high=Math.Max(low+10,Math.Ceiling((max+1)/5)*5);
        }
        else {low=Math.Min(0,min);high=Math.Max(1,meter.Capacity??max*1.1);}
        var label=Ui.Stock(meter.Name)+" · "+Ui.T(period==60?"1 мин":"5 мин");
        if(!Equals(ToolTip,label)){ToolTip=label;AutomationProperties.SetName(this,label);}
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext d)
    {
        double width=ActualWidth;
        if(width<60)return;
        const double top=4;
        double bottom=ActualHeight-17;
        double left=24,right=width-8;
        for(int i=0;i<=4;i++)
        {
            double x=left+i*(right-left)/4;
            Ink.L(d,Ink.P(Ink.Faint),x,top,x,bottom);
        }
        Ink.L(d,Ink.P(Ink.Line),left,bottom,right,bottom);
        Ink.L(d,Ink.P(Ink.Faint),left,top,right,top);
        Ink.Text(d,high.ToString("0",CultureInfo.CurrentUICulture),0,top,Ink.Soft,10);
        Ink.Text(d,low.ToString("0",CultureInfo.CurrentUICulture),0,bottom-10,Ink.Soft,10);
        Ink.Text(d,"−"+Ui.T(seconds==60?"1 мин":"5 мин"),left,bottom+5,Ink.Soft,10);
        if(width>135)Ink.Text(d,Ui.T("Сейчас"),right-32,bottom+5,Ink.Soft,10);
        if(samples.Length==0)return;
        var line=new StreamGeometry();
        Point? last=null,position=null;
        using(var path=line.Open())
        {
            foreach(var sample in samples)
            {
                var point=new Point(left+(right-left)*sample.X/seconds,bottom-(bottom-top)*Ink.Fit((sample.Y-low)/(high-low),0,1));
                if(last.HasValue && sample.X-last.Value.X<=6)path.LineTo(point,true,false);
                else path.BeginFigure(point,false,false);
                last=sample;position=point;
            }
        }
        line.Freeze();d.DrawGeometry(null,Ink.P(Ink.Mark,1.4),line);
        if(position.HasValue)d.DrawEllipse(Ink.Mark,null,position.Value,2.3,2.3);
    }
}

internal sealed class FanSpeedPanel : StackPanel
{
    private readonly Slider slider;
    private readonly TextBox number;
    private readonly TextBlock state=Ink.Label("",12,Ink.Soft,true);
    private readonly DispatcherTimer sendTimer;
    private readonly Action<int,bool> send;
    private readonly Button link;
    private bool exporting;
    internal bool Together {get;private set;}

    internal FanSpeedPanel(FanReading fan,bool canLink,Action<int,bool> send)
    {
        this.send=send;
        Margin=new Thickness(5,4,5,0);
        int low=Math.Max(CoolingGovernor.MinimumDuty,fan.Min.GetValueOrDefault());
        int high=fan.Max.GetValueOrDefault(100);
        int start=Math.Max(low,Math.Min(high,fan.FixedDuty??fan.Target??fan.Duty??low));
        var controls=new DockPanel();
        var confirm=Ink.Key("",Ui.T("Передать введённую скорость"),CommitNumber);
        BenchGlyph.On(confirm,"send");DockPanel.SetDock(confirm,Dock.Right);controls.Children.Add(confirm);
        number=new TextBox {Text=start.ToString(),Width=45,MinHeight=38,MaxLength=3,HorizontalContentAlignment=HorizontalAlignment.Center};
        string label=Ui.T("Скорость вентилятора в процентах");
        AutomationProperties.SetName(number,label);
        number.ToolTip=Ui.T("Введи процент и нажми Enter");
        number.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){CommitNumber();e.Handled=true;}};
        DockPanel.SetDock(number,Dock.Right);controls.Children.Add(number);
        slider=new Slider {Minimum=low,Maximum=high,Value=start,TickFrequency=1,IsSnapToTickEnabled=true,
            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,9,0)};
        slider.SetResourceReference(StyleProperty,"FanRegulator");
        AutomationProperties.SetName(slider,label);
        slider.ToolTip=label;
        controls.Children.Add(slider);Children.Add(controls);
        state.Margin=new Thickness(2,2,0,5);state.TextWrapping=TextWrapping.Wrap;
        Children.Add(state);
        if(canLink)
        {
            link=Ink.Key("",Ui.T("Регулировать каналы этого устройства вместе"),()=>
            {
                Together=!Together;RefreshLink();
            });
            link.HorizontalAlignment=HorizontalAlignment.Left;
            Children.Add(link);RefreshLink();
        }
        var caption=Ink.Label(Ui.T("При нагреве Blackout поднимет скорость до безопасной."),11,Ink.Soft);
        caption.TextWrapping=TextWrapping.Wrap;caption.Margin=new Thickness(2,0,0,3);Children.Add(caption);
        sendTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(140)};
        sendTimer.Tick+=(s,e)=>{sendTimer.Stop();if(IsEnabled)send((int)slider.Value,Together);};
        slider.ValueChanged+=(s,e)=>
        {
            if(exporting)return;
            number.Text=((int)slider.Value).ToString();
            if(!sendTimer.IsEnabled)sendTimer.Start();
        };
        Unloaded+=(s,e)=>sendTimer.Stop();
    }

    private void CommitNumber()
    {
        int value;
        if(!Int32.TryParse(number.Text,out value))value=(int)slider.Value;
        value=(int)Ink.Fit(value,slider.Minimum,slider.Maximum);
        exporting=true;slider.Value=value;exporting=false;
        number.Text=value.ToString();
        sendTimer.Stop();
        if(IsEnabled)send(value,Together);
    }

    private void RefreshLink()
    {
        BenchGlyph.On(link,Together?"same":"target",Together?Ui.T("Каналы вместе"):Ui.T("Выбранный канал"),Together?Ink.Mark:Ink.Paper);
        link.BorderBrush=Together?Ink.Mark:Ink.Line;
        AutomationProperties.SetItemStatus(link,Together?Ui.T("Выбрано"):"");
    }
    internal void CancelPending(){sendTimer.Stop();}

    internal void Update(FanReading fan,bool canTune)
    {
        IsEnabled=canTune;
        if(!canTune)sendTimer.Stop();
        state.Text=fan!=null&&fan.Target.HasValue?Ui.T("Задано")+" "+fan.Target.Value+"%":
            Ui.T("Диапазон")+" "+slider.Minimum+"–"+slider.Maximum+"%";
    }
}

internal sealed class FanCurvePanel : StackPanel
{
    private readonly int floor,ceiling;
    private readonly TextBox low,middle;
    private readonly CurvePlot plot;
    private bool compact;
    internal int Low {get{return Value(low,floor,ceiling);}}
    internal int Middle {get{return Value(middle,Low,ceiling);}}
    internal void SetCompact(bool compact)
    {
        if(this.compact==compact)return;
        this.compact=compact;
        plot.Height=compact?66:102;
        Children.Remove(plot);
        Children.Insert(compact?1:0,plot);
    }
    internal FanCurvePanel(FanReading fan,CoolingCommand saved=null)
    {
        floor=Math.Max(CoolingGovernor.MinimumDuty,fan.Min.GetValueOrDefault());
        ceiling=Math.Max(floor,fan.Max.GetValueOrDefault(100));
        plot=new CurvePlot(this){Height=102,Margin=new Thickness(5,5,5,4)};
        Children.Add(plot);
        var controls=new WrapPanel {Margin=new Thickness(2,2,0,2)};
        Children.Add(controls);
        int initialLow=saved!=null&&fan.Preset!=null?saved.Low:fan.Low??(saved==null?47:saved.Low);
        int initialMiddle=saved!=null&&fan.Preset!=null?saved.Middle:fan.Middle??(saved==null?67:saved.Middle);
        low=PointEditor(controls,CoolingGovernor.Warm,Math.Max(floor,Math.Min(ceiling,initialLow)));
        middle=PointEditor(controls,CoolingGovernor.Working,Math.Max(Low,Math.Min(ceiling,initialMiddle)));
        var info=Ink.Label(Ui.T("После 75 °C работают максимальные обороты, от 82 °C управление возвращается драйверу."),11,Ink.Soft);
        info.TextWrapping=TextWrapping.Wrap;info.Margin=new Thickness(5,4,0,4);Children.Add(info);
    }
    private TextBox PointEditor(Panel group,int temperature,int start)
    {
        var row=new StackPanel {Margin=new Thickness(0,0,9,3)};
        row.Children.Add(Ink.Label(temperature+" °C",11,Ink.Soft,true));
        var steps=new StackPanel {Orientation=Orientation.Horizontal};
        var number=new TextBox {Text=start.ToString(),Width=43,MinHeight=38,VerticalContentAlignment=VerticalAlignment.Center,HorizontalContentAlignment=HorizontalAlignment.Center};
        AutomationProperties.SetName(number,Ui.T("Скорость вентилятора в процентах")+" · "+temperature+" °C");
        number.ToolTip=AutomationProperties.GetName(number);
        number.TextChanged+=(s,e)=>plot.InvalidateVisual();
        number.LostKeyboardFocus+=(s,e)=>number.Text=(number==low?Low:Middle).ToString();
        steps.Children.Add(Step("minus",Ui.T("Уменьшить скорость"),()=>number.Text=Math.Max(number==low?floor:Low,(number==low?Low:Middle)-5).ToString()));
        steps.Children.Add(number);
        steps.Children.Add(Step("plus",Ui.T("Увеличить скорость"),()=>number.Text=Math.Min(ceiling,(number==low?Low:Middle)+5).ToString()));
        row.Children.Add(steps);group.Children.Add(row);
        return number;
    }
    private static Button Step(string glyph,string tip,Action action)
    {
        var button=Ink.Key("",tip,action);button.Padding=new Thickness(4,0,4,0);
        BenchGlyph.On(button,glyph);return button;
    }
    private static int Value(TextBox field,int lo,int hi)
    {
        int n;return field!=null && Int32.TryParse(field.Text,out n)?Math.Max(lo,Math.Min(hi,n)):lo;
    }
    private sealed class CurvePlot : FrameworkElement
    {
        private readonly FanCurvePanel panel;
        internal CurvePlot(FanCurvePanel panel){this.panel=panel;}
        protected override void OnRender(DrawingContext d)
        {
            double w=ActualWidth;
            if(w<40)return;
            double baseline=ActualHeight-25, height=baseline-7;
            foreach(int value in new[]{25,50,75,100})
            {
                double y=baseline-height*value/100d;
                Ink.L(d,Ink.P(Ink.Faint),24,y,w-12,y);
                Ink.Text(d,value.ToString(),0,y-6,Ink.Dim,9);
            }
            var points=new[] { new Point(34,baseline-panel.Low*height/100),new Point(w*.51,baseline-panel.Middle*height/100),new Point(w-23,baseline-panel.ceiling*height/100) };
            var pen=Ink.P(Ink.Mark,1.7);
            for(int i=0;i<points.Length;i++)
            {
                var p=points[i];
                if(i>0)d.DrawLine(pen,points[i-1],p);
                d.DrawEllipse(Ink.Panel,pen,p,3.2,3.2);
                Ink.Text(d,(45+i*15)+"°",p.X-8,baseline+5,Ink.Soft,10);
            }
        }
    }
}
