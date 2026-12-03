// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;

internal sealed class CoolingSimulation
{
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private readonly Dictionary<string,int> speed=new Dictionary<string,int>();
    private readonly CoolingGovernor governor;
    private double stress;
    internal bool Load;
    internal CoolingSimulation()
    {
        governor=new CoolingGovernor((id,duty)=> { if(duty<0)speed.Remove(id);else speed[id]=duty;return true; });
    }
    internal ThermalFrame Sample(CoolingCommand command)
    {
        double time=clock.Elapsed.TotalSeconds;
        stress+=(Load?1-stress:-stress)*.24;
        int cpu=(int)(17+9*Math.Sin(time/9)+stress*68), gpu=(int)(42+5*Math.Sin(time/15)+stress*27);
        var frame=new ThermalFrame();
        frame.Meter("cpu","Загрузка CPU","%",cpu,100);
        frame.Meter("sim/cpu/temp","Температура CPU","°C",43+4*Math.Sin(time/20)+28*stress);
        frame.Meter("ram","Оперативная память","GiB",12.2+Math.Sin(time/17),31.8);
        frame.Meter("sim/gpu/temp","Температура GPU","°C",gpu);
        frame.Meter("sim/gpu/load","Загрузка GPU","%",11+80*stress+6*Math.Sin(time/13),100);
        frame.Meter("sim/gpu/vram","Видеопамять","GiB",3.8,12);
        frame.Meter("sim/gpu/power","Мощность GPU","W",39+150*stress+7*Math.Sin(time/11));
        for(int i=0;i<2;i++)Add(frame,"GPU "+(i+1),"Graphics",i,gpu,gpu<49?0:(int)(33+24*stress),2500);
        Add(frame,"Передние вентиляторы","Intake",0,(int)(32+20*stress),(int)(40+18*stress),1320);
        Add(frame,"Вентиляторы радиатора","Radiator",0,(int)(44+27*stress),(int)(48+21*stress),1900);
        Add(frame,"Задний вентилятор","Exhaust",0,(int)(35+17*stress),(int)(40+17*stress),1420);
        governor.Sample(frame,command);
        return frame;
    }
    private void Add(ThermalFrame frame,string name,string bank,int index,int temperature,int automatic,int maximum)
    {
        string id=bank+"/"+index;int duty;
        bool active=speed.TryGetValue(id,out duty);
        if(!active)duty=automatic;
        frame.Fans.Add(new FanReading {Id=id,Name=name,Device="Симулятор",DeviceId="sim/"+bank,ChannelCount=bank=="Graphics"?2:1,Group=bank,
            Rpm=(int)(duty/100d*maximum),RpmSource="sim",SampledAt=Stopwatch.GetTimestamp(),Duty=duty,Target=active?(int?)duty:null,
            Temperature=temperature,Min=30,Max=100,Mode=active?"external":"auto",Adjustable=true});
    }
}
