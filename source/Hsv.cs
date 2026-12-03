// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

internal static class Hsv
{
    internal static Color ColorAt(double h,double s,double v)
    {
        double at=((h%1+1)%1)*6;
        int sector=(int)at;
        double f=at-sector,p=v*(1-s),q=v*(1-s*f),t=v*(1-s*(1-f));
        double r,g,b;
        switch(sector)
        {
            case 0:r=v;g=t;b=p;break; case 1:r=q;g=v;b=p;break;
            case 2:r=p;g=v;b=t;break; case 3:r=p;g=q;b=v;break;
            case 4:r=t;g=p;b=v;break; default:r=v;g=p;b=q;break;
        }
        return Color.FromRgb((byte)Math.Round(r*255),(byte)Math.Round(g*255),(byte)Math.Round(b*255));
    }
    internal static void From(int rgb,ref double h,out double s,out double v)
    {
        var c=System.Drawing.Color.FromArgb((rgb>>16)&255,(rgb>>8)&255,rgb&255);
        v=Math.Max(c.R,Math.Max(c.G,c.B))/255.0;
        double low=Math.Min(c.R,Math.Min(c.G,c.B))/255.0;
        s=v==0?0:1-low/v;
        if(s>0) h=c.GetHue()/360.0;
    }
}
