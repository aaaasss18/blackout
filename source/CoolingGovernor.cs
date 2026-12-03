// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

internal sealed class CoolingGovernor
{
    internal const int Warm = 45, Working = 60, Full = 75, ReturnToAuto = 82;
    internal const int MinimumDuty = 45;
    internal const int TestDurationMs = 8000;
    private const int StallGraceMs = 4200;
    private readonly Func<string,int,bool> write;
    private readonly Func<long> now;
    private readonly Dictionary<string,Curve> managed = new Dictionary<string,Curve>(StringComparer.Ordinal);
    private sealed class Curve
    {
        internal int Low, Middle, Previous = -1;
        internal int? FixedDuty;
        internal string Preset, DeviceId;
        internal long Until, StalledSince = -1;
        internal bool HasCurve, RedrawDuty;
        internal bool Release;
    }
    internal bool Active { get { return managed.Count > 0; } }
    internal int UntilNextTestEnd
    {
        get
        {
            long deadline=managed.Values.Where(c=>c.Until>0 && !c.Release).Select(c=>c.Until).DefaultIfEmpty(Int64.MaxValue).Min();
            return deadline==Int64.MaxValue?Int32.MaxValue:(int)Math.Max(0,deadline-now());
        }
    }

    internal CoolingGovernor(Func<string,int,bool> write,Func<long> time=null)
    {
        this.write=write;
        var clock=Stopwatch.StartNew();
        now=time??(()=>clock.ElapsedMilliseconds);
    }

    internal static bool PresetLevels(string name,out int low,out int middle)
    {
        switch(name)
        {
            case "quiet": low=45;middle=60;return true;
            case "balanced": low=50;middle=72;return true;
            case "cool": low=62;middle=85;return true;
            default:low=middle=0;return false;
        }
    }

    internal static int DutyAt(int t,int low,int middle,int high)
    {
        if(t<=Warm)return low;
        if(t>=Full)return high;
        return (int)Math.Round(t<Working ? low+(middle-low)*(t-Warm)/(double)(Working-Warm)
            : middle+(high-middle)*(t-Working)/(double)(Full-Working));
    }

    internal void Sample(ThermalFrame frame,CoolingCommand request)
    {
        var requested=frame.Fans.FirstOrDefault(f=>f.Id==request.Fan);
        var group=request.Together && requested!=null && requested.DeviceId!=null?
            frame.Fans.Where(f=>f.DeviceId==requested.DeviceId).ToArray():new FanReading[0];
        var affected=new HashSet<string>(StringComparer.Ordinal);
        long time=now();
        if(request.Op=="auto" || request.Op=="reset-all")
        {
            foreach(var entry in managed.ToArray())
                if(request.Op=="reset-all" || entry.Key==request.Fan ||
                    request.Together && requested!=null && requested.DeviceId!=null && entry.Value.DeviceId==requested.DeviceId)
                    entry.Value.Release=true;
            frame.Applied=true;
        }
        else if(request.Op=="end-test")
        {
            Curve state;
            if(managed.TryGetValue(request.Fan??"",out state)&&state.Until>0)
            {
                FinishTest(state);
                frame.Applied=true;
            }
        }
        else if(request.TakesControl)
        {
            bool valid=Eligible(requested);
            if(valid && requested.Pump)valid=request.Op=="manual" && request.Duty==100 && !request.Together;
            int low=request.Low,middle=request.Middle;
            var channels=request.Together?group:new[]{requested};
            if(request.Together)valid=valid && request.Op=="manual" && group.Length>1 &&
                group.Length==requested.ChannelCount && group.Select(f=>f.Id).Distinct().Count()==group.Length;
            if(valid && request.Op=="manual")valid=channels.All(f=>Eligible(f) &&
                request.Duty>=Math.Max(MinimumDuty,f.Min.Value) && request.Duty<=f.Max.Value);
            if(valid && request.Op=="curve")
            {
                if(request.Preset!=null)
                {
                    valid=PresetLevels(request.Preset,out low,out middle);
                    low=Math.Min(requested.Max.Value,Math.Max(low,requested.Min.Value));
                    middle=Math.Max(low,Math.Min(requested.Max.Value,middle));
                }
                valid=valid && low>=Math.Max(MinimumDuty,requested.Min.Value) && middle>=low && middle<=requested.Max.Value;
            }
            if(valid)
            {
                foreach(var channel in channels)
                {
                    Curve state;
                    if(!managed.TryGetValue(channel.Id,out state))managed[channel.Id]=state=new Curve();
                    state.DeviceId=channel.DeviceId;
                    affected.Add(channel.Id);
                    if(request.Op=="test")
                    {
                        // A repeated click cannot extend the same test.
                        if(state.Until==0)state.Until=time+TestDurationMs;
                    }
                    else
                    {
                        state.HasCurve=request.Op=="curve";state.FixedDuty=state.HasCurve?null:(int?)request.Duty;
                        state.Low=low;state.Middle=middle;state.Preset=state.HasCurve?request.Preset:null;
                        state.Until=0;state.RedrawDuty=true;
                    }
                }
                frame.Applied=true;
            }
            else frame.Notice=request.Op=="test"?"Проверка недоступна. Проверь температуру и режим вентилятора.":
                request.Op=="manual"?"Ручная скорость недоступна. Проверь режим, температуру и допустимый диапазон.":
                "Кривая недоступна. Проверь температуру и режим вентилятора.";
        }
        foreach(var pair in managed.ToArray())
        {
            var fan=frame.Fans.FirstOrDefault(f=>f.Id==pair.Key);
            var curve=pair.Value;
            if(!curve.Release && (fan==null || !fan.Adjustable || !fan.Rpm.HasValue ||
                !fan.Temperature.HasValue || fan.Temperature>=ReturnToAuto))
            {
                curve.Release=true;
                frame.Notice="Кривая снята из-за температуры или потери датчика.";
            }
            if(curve.Previous>=0 && fan!=null && fan.Mode=="auto")
            {
                // Another controller restored Auto. Yield instead of writing over it.
                managed.Remove(pair.Key);
                if(affected.Contains(pair.Key))frame.Applied=false;
                if(!curve.Release)frame.Notice="Драйвер вернул автоматический режим.";
                continue;
            }
            if(curve.Previous>=0 && fan!=null && fan.Target.HasValue && Math.Abs(fan.Target.Value-curve.Previous)>1)
            {
                managed.Remove(pair.Key);
                if(affected.Contains(pair.Key))frame.Applied=false;
                frame.Notice="Скорость изменило другое приложение. Управление передано ему.";
                continue;
            }
            if(curve.Until>0 && time>=curve.Until)FinishTest(curve);
            if(!curve.Release)
            {
                if(curve.Previous<0 || fan.Rpm>=100)curve.StalledSince=-1;
                else if(curve.StalledSince<0)curve.StalledSince=time;
                else if(time-curve.StalledSince>=StallGraceMs)
                {
                    curve.Release=true;
                    frame.Notice="Кривая снята. Тахометр не подтвердил вращение.";
                }
            }
            if(!curve.Release)
            {
                int baseline=curve.HasCurve?DutyAt(fan.Temperature.Value,curve.Low,curve.Middle,fan.Max.Value):0;
                if(curve.FixedDuty.HasValue)
                {
                    // Manual mode still enforces the cooling floor up to full speed.
                    baseline=DutyAt(fan.Temperature.Value,curve.FixedDuty.Value,curve.FixedDuty.Value,fan.Max.Value);
                }
                int testDuty=fan.Temperature>=Full?fan.Max.Value:
                    Math.Min(fan.Max.Value,Math.Max(fan.Duty.GetValueOrDefault(),Math.Max(75,fan.Min.Value)));
                int target=curve.Until>0?Math.Max(baseline,testDuty):baseline;
                // Apply increases immediately and ignore small downward fluctuations.
                if(target>curve.Previous || target<=curve.Previous-3 || curve.RedrawDuty && target!=curve.Previous)
                {
                    if(!write(pair.Key,target))
                    {
                        frame.Applied=false;curve.Release=curve.Previous>=0;
                        frame.Notice="Драйвер отклонил изменение оборотов.";
                        if(!curve.Release){managed.Remove(pair.Key);continue;}
                    }
                    else curve.Previous=target;
                }
                curve.RedrawDuty=false;
            }
            if(curve.Release)
            {
                if(affected.Contains(pair.Key))frame.Applied=false;
                Release(frame,pair.Key,fan,curve);
            }
            else
            {
                fan.Mode=curve.Until>0?"test":curve.FixedDuty.HasValue?"manual":"curve";
                // RPM and duty remain the driver's readings. The setpoint is a separate value.
                fan.Target=curve.Previous;
                fan.Low=curve.HasCurve?(int?)curve.Low:null;fan.Middle=curve.HasCurve?(int?)curve.Middle:null;
                fan.FixedDuty=curve.FixedDuty;
                fan.Preset=curve.Preset;fan.TestMilliseconds=curve.Until>0?(int)Math.Max(0,curve.Until-time):0;
            }
        }
        if(request.Together && affected.Count>1 && !frame.Applied)
        {
            frame.Notice="Драйвер отклонил общую скорость. Каналы возвращаются в авто.";
            foreach(var fan in group)
            {
                Curve state;
                if(managed.TryGetValue(fan.Id,out state))Release(frame,fan.Id,fan,state);
            }
        }
        frame.Managed=Active;
    }

    private bool Eligible(FanReading fan)
    {
        Curve state;
        return fan!=null && fan.Adjustable && fan.Rpm.HasValue && fan.Temperature.HasValue && fan.Temperature<ReturnToAuto &&
            fan.Min.HasValue && fan.Max.HasValue && fan.Max>=Math.Max(MinimumDuty,fan.Min.Value) &&
            (fan.Mode=="auto" || managed.TryGetValue(fan.Id,out state) && !state.Release);
    }

    private void Release(ThermalFrame frame,string id,FanReading fan,Curve state)
    {
        if(state.Previous<0 || fan!=null && fan.Mode=="auto" || write(id,-1))
        {
            managed.Remove(id);
            if(fan!=null){fan.Mode="auto";fan.Target=null;fan.FixedDuty=null;fan.TestMilliseconds=0;}
        }
        else
        {
            state.Release=true;frame.Applied=false;
            frame.Notice="Драйвер не подтвердил возврат в авто. Blackout повторит команду.";
            if(fan!=null)fan.Mode="restoring";
        }
    }

    private static void FinishTest(Curve curve)
    {
        curve.Until=0;
        if(curve.HasCurve || curve.FixedDuty.HasValue)curve.RedrawDuty=true;
        else curve.Release=true;
    }

    internal bool Restore()
    {
        foreach(var id in managed.Keys.ToArray())
            if(write(id,-1))managed.Remove(id);
        return !Active;
    }
}
