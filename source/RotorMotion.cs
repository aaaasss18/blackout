// SPDX-License-Identifier: GPL-2.0-or-later
using System;

internal struct FanPart : IEquatable<FanPart>
{
    internal readonly FanBank Bank;
    internal readonly int Index;
    internal FanPart(FanBank bank,int index) { Bank=bank;Index=index; }
    internal static int Count(FanBank bank){return bank==FanBank.Exhaust?1:3;}
    public bool Equals(FanPart other) {return other.Bank==Bank&&other.Index==Index;}
    public override bool Equals(object value) {return value is FanPart && Equals((FanPart)value);}
    public override int GetHashCode() {return (int)Bank*17+Index;}
    public override string ToString() {return Bank+"/"+Index;}
}

// Visual motion has no access to the cooling driver.
internal sealed class RotorMotion
{
    private const int BladeCount=9;
    private static readonly double[] ShutterSamples={.48,.67,.81,.58,.37,.21,.33};
    private double angle, inertia, rpm, demo, previewTime, blur, shutterAngle;
    private int shutterSample;
    private bool dragging;
    internal double Angle {get{return angle;}}
    internal double VisibleAngle {get{return angle-shutterAngle;}}
    internal double Rpm {get{return rpm;}}
    internal double Blur {get{return blur;}}
    internal bool Active {get{return !dragging && (demo>0 || Math.Abs(inertia)>2 || rpm>0);}}
    internal bool Held {get{return dragging;}}
    internal bool InDemo {get{return demo>0;}}
    internal RotorMotion(double initial=0){angle=initial;}

    internal void Begin()
    {
        dragging=true;inertia=0;demo=0;blur=0;shutterAngle=0;
    }
    internal void Drag(double by,double seconds)
    {
        angle=(angle+by)%360;
        if(seconds>0)inertia=Math.Max(-840,Math.Min(840,by/seconds));
    }
    internal void End(bool coast,double pause)
    {
        dragging=false;
        if(!coast || pause>.16)inertia=0;
    }
    internal void Preview(bool animate)
    {
        if(animate){demo=2.6;previewTime=0;}
        else angle=(angle+22)%360;
    }
    internal void CancelPreview()
    {
        demo=0;inertia=0;dragging=false;
    }
    internal void Tick(double target,double elapsed,double exposureTime=0)
    {
        rpm=Math.Max(0,target);
        if(dragging){blur=0;return;}
        if(elapsed<=0)
        {
            if(rpm==0 && demo<=0 && Math.Abs(inertia)<2){blur=0;shutterAngle=0;}
            return;
        }
        double spin=0;
        if(demo>0)
        {
            double slice=Math.Min(demo,elapsed);
            double time=previewTime+slice*.5;
            double rise=Math.Min(1,time/.40), fall=Math.Min(1,(2.6-time)/.68);
            spin=(Math.Max(rpm,1500*rise*fall)-rpm)*slice;
            previewTime+=slice;demo-=slice;
        }
        double remaining=inertia*Math.Exp(-elapsed*4.2);
        double swept=(rpm*elapsed+spin)*6+(inertia-remaining)/4.2;
        inertia=remaining;
        if(Math.Abs(inertia)<2)inertia=0;
        angle=(angle+swept)%360;
        // A frame spanning a blade gap shows a swept disc. The shaft still advances at the measured speed.
        double exposureAngle=exposureTime>0?Math.Abs(swept)*exposureTime/elapsed:Math.Abs(swept);
        double exposure=Math.Max(0,Math.Min(1,(exposureAngle*BladeCount/360-.20)/.95));
        blur=exposure*exposure*(3-2*exposure);
        // Sample within the shutter interval so identical blade silhouettes do not alias into a still image.
        if(++shutterSample==ShutterSamples.Length)shutterSample=0;
        shutterAngle=blur*Math.Min(34,exposureAngle)*ShutterSamples[shutterSample];
    }
}
