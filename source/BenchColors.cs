// SPDX-License-Identifier: GPL-2.0-or-later
using System;

internal static class BenchColors
{
    internal static int Rgbw(int rgb,int white)
    {
        return (Math.Min(255,(rgb>>16)+white)<<16) |
            (Math.Min(255,((rgb>>8)&255)+white)<<8) | Math.Min(255,(rgb&255)+white);
    }

    // A rendered section represents a span of LEDs. An override contributes only
    // its share of that span, including a fraction when it straddles two sections.
    internal static int[] Sections(BenchValue value,int ledCount,int count)
    {
        ledCount=Math.Max(1,ledCount);
        int baseline=Rgbw(value.Rgb,value.White);
        int red=baseline>>16, green=(baseline>>8)&255, blue=baseline&255;
        var sum=new int[count,3];
        if(value.Pixels!=null)
            foreach(var pixel in value.Pixels)
            {
                if(pixel.Index<0||pixel.Index>=ledCount)continue;
                int rgb=Rgbw(pixel.Rgb,pixel.White), start=pixel.Index*count, end=start+count;
                for(int index=start/ledCount;index<=(end-1)/ledCount;index++)
                {
                    int extent=Math.Min(end,(index+1)*ledCount)-Math.Max(start,index*ledCount);
                    sum[index,0]+=((rgb>>16)-red)*extent;
                    sum[index,1]+=(((rgb>>8)&255)-green)*extent;
                    sum[index,2]+=((rgb&255)-blue)*extent;
                }
            }
        var colors=new int[count];
        for(int i=0;i<count;i++)
        {
            int r=(red*ledCount+sum[i,0]+ledCount/2)/ledCount;
            int g=(green*ledCount+sum[i,1]+ledCount/2)/ledCount;
            int b=(blue*ledCount+sum[i,2]+ledCount/2)/ledCount;
            colors[i]=(r<<16)|(g<<8)|b;
        }
        return colors;
    }
}
