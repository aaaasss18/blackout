// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Media.Imaging;

// Original surface artwork. Only the small repeated hardware details are textures;
// the enclosure, heat sinks, shrouds, lights, sockets and tubes are selectable geometry.
internal static class RigSurfaces
{
    private static readonly Lazy<BitmapSource> board = new Lazy<BitmapSource>(PaintBoard);
    private static readonly Lazy<BitmapSource> gpu = new Lazy<BitmapSource>(PaintBackplate);
    internal static BitmapSource Board() { return board.Value; }
    internal static BitmapSource Backplate() { return gpu.Value; }
    private static BitmapSource Paint(int width,int height,Action<Graphics> draw)
    {
        using(var frame=new Bitmap(width,height,PixelFormat.Format32bppArgb))
        using(var g=Graphics.FromImage(frame))
        using(var stream=new MemoryStream())
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            draw(g);
            frame.Save(stream,ImageFormat.Png);stream.Position=0;
            var source=new BitmapImage();source.BeginInit();source.CacheOption=BitmapCacheOption.OnLoad;source.StreamSource=stream;
            source.EndInit();source.Freeze();return source;
        }
    }
    private static void Letter(Graphics g,string text,float x,float y,float size,Color ink,bool bold)
    {
        using(var font=new Font("Bahnschrift",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
        using(var brush=new SolidBrush(ink)) g.DrawString(text,font,brush,x,y);
    }
    private static BitmapSource PaintBoard()
    {
        return Paint(640,710,g=>
        {
            g.Clear(Color.FromArgb(32,36,38));
            var random=new Random(790);
            using(var trace=new Pen(Color.FromArgb(61,67,68),1.35f))
            using(var dim=new Pen(Color.FromArgb(44,50,51),1))
            using(var silver=new SolidBrush(Color.FromArgb(130,133,130)))
            using(var edge=new Pen(Color.FromArgb(86,91,92),1.4f))
            {
                for(int i=0;i<155;i++)
                {
                    int x=random.Next(14,610),y=random.Next(8,680),h=random.Next(4,18),w=random.Next(12,43);
                    g.DrawLines(i%3==0?trace:dim,new[]{new Point(x,y),new Point(x+w,y),new Point(x+w+h,y+h),new Point(x+w+h+12,y+h)});
                    if(i%7==0) g.DrawEllipse(edge,x-1,y-1,3,3);
                }
                for(int n=0;n<36;n++)
                {
                    int x=random.Next(20,575),y=random.Next(25,675);
                    g.FillRectangle(Brushes.Black,x,y,21,12);g.DrawRectangle(edge,x,y,21,12);
                    for(int j=0;j<4;j++) { g.FillRectangle(silver,x+2+5*j,y-3,2,3);g.FillRectangle(silver,x+2+5*j,y+12,2,3); }
                }
                for(int i=0;i<24;i++)
                {
                    int x=20+i*25;
                    g.DrawLine(trace,x,619,x+14,633);g.DrawLine(trace,x+14,633,x+14,670);
                }
            }
            Letter(g,"SYSTEM",385,438,43,Color.FromArgb(170,176,176),true);
            Letter(g,"SYSTEM BOARD",390,482,17,Color.FromArgb(139,146,145),false);
            Letter(g,"DIMM",449,18,15,Color.Silver,false);
            Letter(g,"PCIEX16",42,448,13,Color.Silver,false);
        });
    }
    private static BitmapSource PaintBackplate()
    {
        return Paint(720,260,g=>
        {
            var bounds=new Rectangle(0,0,720,260);
            using(var metal=new LinearGradientBrush(bounds,Color.FromArgb(143,152,158),Color.FromArgb(69,78,84),12))
                g.FillRectangle(metal,bounds);
            using(var accent=new Pen(Color.FromArgb(191,199,203),2))
            using(var seam=new Pen(Color.FromArgb(52,59,64),3))
            using(var vent=new Pen(Color.FromArgb(36,42,45),8))
            {
                for(int i=0;i<8;i++) g.DrawLine(accent,30+i*10,258,148+i*10,139);
                g.DrawLines(seam,new[]{new Point(191,259),new Point(270,181),new Point(465,181),new Point(642,4)});
                for(int i=0;i<13;i++) g.DrawLine(vent,515+i*13,169,581+i*9,100);
                foreach(int x in new[]{17,212,457,698}) foreach(int y in new[]{15,241})
                {
                    g.FillEllipse(Brushes.DimGray,x-5,y-5,10,10);g.DrawLine(seam,x-3,y,x+3,y);
                }
            }
            Letter(g,"PCIe GRAPHICS",59,62,40,Color.FromArgb(39,46,50),true);
            Letter(g,"BACKPLATE",65,112,15,Color.FromArgb(208,212,215),false);
        });
    }
}
