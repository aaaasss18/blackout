// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Ink
{
    internal static readonly Brush Paper = B("#ECE8DD"), Soft = B("#B7B2A6"), Dim = B("#A49D90"), Line = B("#514E46"), Faint = B("#33332F"), Panel = B("#22231F"), Black = B("#141513"), Mark = B("#DAC6A0"), Error = B("#F1AE95");
    internal static readonly Typeface Mono = new Typeface("Consolas");
    internal static Brush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    internal static Pen P(Brush b, double t = 1)
    {
        var p = new Pen(b, t);
        if (b.IsFrozen)
            p.Freeze();
        return p;
    }

    internal static void L(DrawingContext d, Pen p, double x, double y, double a, double b)
    {
        d.DrawLine(p, new Point(x, y), new Point(a, b));
    }

    internal static double PixelsPerDip = 1;
    internal static void Text(DrawingContext d, string s, double x, double y, Brush b, double size = 10)
    {
        d.DrawText(new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Mono, size, b, PixelsPerDip), new Point(x, y));
    }

    internal static SolidColorBrush ColorBrush(int value, double amount = 1)
    {
        return new SolidColorBrush(Color.FromRgb((byte)(((value >> 16) & 255) * amount), (byte)(((value >> 8) & 255) * amount), (byte)((value & 255) * amount)));
    }

    internal static TextBlock Label(string t, double size, Brush brush, bool mono = false)
    {
        return new TextBlock
        {
            Text = t,
            FontSize = size,
            Foreground = brush,
            FontFamily = new FontFamily(mono ? "Consolas" : "Segoe UI"),
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    internal static Button Key(string label, string tip, Action action)
    {
        var b = new Button
        {
            Content = label,
            ToolTip = tip
        };
        AutomationProperties.SetName(b, tip);
        b.Click += (s, e) => action();
        return b;
    }

    internal static int Rgb(Color c)
    {
        return (c.R << 16) | (c.G << 8) | c.B;
    }

    internal static double Fit(double n, double lo, double hi)
    {
        return Math.Max(lo, Math.Min(Math.Max(lo, hi), n));
    }
}

internal sealed class LensDial : FrameworkElement
{
    private static BitmapSource wheel;
    internal bool Hue, Level;
    internal int Rgb, Light, Step = 1;
    private int track;
    private double hue;
    internal event Action Begin;
    internal event Action<int, int> ValueChanged;
    internal LensDial()
    {
        Width = 112;
        Height = 112;
        Focusable = true;
        Cursor = Cursors.Cross;
        ToolTip = Ui.T("Цвет внутри круга, яркость по внешней дуге. Стрелки меняют оттенок и яркость.");
        AutomationProperties.SetName(this, Ui.T("Оптическая линза. Оттенок и яркость. Точные значения доступны в полях рядом."));
        MouseLeftButtonDown += (s, e) =>
        {
            Focus();
            var p = e.GetPosition(this);
            double r = (p - new Point(56, 56)).Length;
            track = r <= 41 && Hue ? 1 : r >= 42 && Level ? 2 : 0;
            if (track != 0)
            {
                if (Begin != null)
                    Begin();
                CaptureMouse();
                Read(p);
            }

            e.Handled = true;
        };
        MouseMove += (s, e) =>
        {
            if (track != 0 && IsMouseCaptured)
                Read(e.GetPosition(this));
        };
        MouseLeftButtonUp += (s, e) =>
        {
            track = 0;
            if (IsMouseCaptured)
                ReleaseMouseCapture();
        };
        LostMouseCapture += (s, e) => track = 0;
        GotKeyboardFocus += (s, e) => InvalidateVisual();
        LostKeyboardFocus += (s, e) => InvalidateVisual();
        KeyDown += (s, e) =>
        {
            bool h = Hue && (e.Key == Key.Left || e.Key == Key.Right), l = Level && (e.Key == Key.Down || e.Key == Key.Up);
            if (!h && !l)
                return;
            if (Begin != null)
                Begin();
            double sat, val;
            Hsv.From(Rgb, ref hue, out sat, out val);
            if (h)
                Rgb = Ink.Rgb(Hsv.ColorAt(hue + (e.Key == Key.Right ? .01 : -.01), Math.Max(.05, sat), Math.Max(.1, val)));
            if (l)
                Light = BenchValue.SnapLevel(Light + (e.Key == Key.Up ? Step : -Step),Step);
            Emit();
            e.Handled = true;
        };
        if (wheel == null)
            wheel = MakeWheel();
    }

    private static BitmapSource MakeWheel()
    {
        const int n = 160;
        byte[] a = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                double dx = (x + .5 - n / 2) / (n / 2.0), dy = (y + .5 - n / 2) / (n / 2.0), r = Math.Sqrt(dx * dx + dy * dy);
                if (r > 1)
                    continue;
                var c = Hsv.ColorAt(Math.Atan2(dy, dx) / (Math.PI * 2), r, 1);
                int i = (y * n + x) * 4;
                a[i] = c.B;
                a[i + 1] = c.G;
                a[i + 2] = c.R;
                a[i + 3] = (byte)Math.Min(255, (1 - r) * n * 255);
            }

        var b = BitmapSource.Create(n, n, 96, 96, PixelFormats.Bgra32, null, a, n * 4);
        b.Freeze();
        return b;
    }

    private void Read(Point p)
    {
        double x = p.X - 56, y = p.Y - 56, angle = Math.Atan2(y, x) * 180 / Math.PI;
        if (track == 1)
        {
            hue = angle / 360;
            Rgb = Ink.Rgb(Hsv.ColorAt(hue, Math.Min(1, Math.Sqrt(x * x + y * y) / 39), 1));
        }
        else
        {
            double a = (angle - 125 + 720) % 360, at = a <= 290 ? a : (a < 325 ? 290 : 0);
            Light = BenchValue.SnapLevel(at / 290 * 100,Step);
        }

        Emit();
    }

    private void Emit()
    {
        InvalidateVisual();
        if (ValueChanged != null)
            ValueChanged(Rgb, Light);
    }

    private static Point Polar(double a, double r)
    {
        a *= Math.PI / 180;
        return new Point(56 + Math.Cos(a) * r, 56 + Math.Sin(a) * r);
    }

    protected override void OnRender(DrawingContext d)
    {
        var c = new Point(56, 56);
        d.DrawEllipse(Ink.Black, Ink.P(Ink.Line), c, 54, 54);
        for (int n = 0; n <= 50; n++)
        {
            double a = 125 + 290 * n / 50.0;
            var p = Ink.P(Level && n <= Light / 2 ? Ink.Paper : Ink.Line, n % 5 == 0 ? 1.6 : 1);
            d.DrawLine(p, Polar(a, n % 5 == 0 ? 45 : 48), Polar(a, 52));
        }

        if (Hue)
        {
            d.DrawImage(wheel, new Rect(17, 17, 78, 78));
            double s, v;
            Hsv.From(Rgb, ref hue, out s, out v);
            Point p = Polar(hue * 360, 39 * s);
            d.DrawEllipse(null, Ink.P(Brushes.Black, 3), p, 4, 4);
            d.DrawEllipse(null, Ink.P(Brushes.White, 1.4), p, 4, 4);
        }
        else
        {
            d.DrawEllipse(Ink.Panel, Ink.P(Ink.Line), c, 36, 36);
            Ink.Text(d, Level ? Light.ToString() + "%" : "—", Level ? 44 : 51, 49, Ink.Soft, 15);
        }

        if (Level)
            d.DrawEllipse(Ink.Mark, Ink.P(Ink.Black), Polar(125 + 290 * Light / 100.0, 47), 2.5, 2.5);
        if (IsKeyboardFocused)
            d.DrawRectangle(null, Ink.P(Ink.Mark), new Rect(1, 1, 110, 110));
    }
}

internal sealed class FilmFrame : FrameworkElement
{
    internal BenchProfile Profile;
    internal bool Selected, Hovering;
    internal double Phase;
    internal FilmFrame()
    {
        Height = 43;
        Width = 126;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext d)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 8)
            return;
        double k = (h - 6) / 34;
        d.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
        d.DrawRectangle(Ink.Black, null, new Rect(0, 0, w, h));
        var edge = Ink.P(Selected ? Ink.Mark : Ink.Line, Selected ? 1.5 : 1);
        Ink.L(d, edge, 0, h - 1, w, h - 1);
        for (int x = 5; x < w - 2; x += 11)
            d.DrawRectangle(Ink.Line, null, new Rect(x, 2, 3, 1));
        var values = Profile == null ? new List<BenchLink>() : Profile.Lights;
        d.PushTransform(new TranslateTransform(6, 4));
        d.PushTransform(new ScaleTransform(k, k));
        var wire = Ink.P(Ink.Dim, .8);
        Ink.L(d, wire, 1, 5, 29, 8);
        Ink.L(d, wire, 29, 8, 29, 31);
        Ink.L(d, wire, 29, 31, 1, 27);
        Ink.L(d, wire, 1, 27, 1, 5);
        Ink.L(d, wire, 1, 5, 9, 1);
        Ink.L(d, wire, 9, 1, 36, 4);
        Ink.L(d, wire, 36, 4, 29, 8);
        Ink.L(d, wire, 36, 4, 36, 26);
        Ink.L(d, wire, 36, 26, 29, 31);
        int idx = 0;
        foreach (var link in values)
        {
            var v = link.Value;
            double br = v.Mode == "Off" ? 0 : v.Level / 100d;
            if (v.Mode == "Breath" || v.Mode == "Chase" || v.Mode == "Flash")
                br *= .62 + .38 * Math.Sin(Phase + idx * .7);
            var brush = br == 0 ? Ink.Line : Ink.ColorBrush(v.Mode == "Rainbow" ? Ink.Rgb(Hsv.ColorAt((Phase * .12 + idx * .16) % 1, .7, 1)) : v.Rgb, br);
            var p = Ink.P(brush, 1.8);
            RigZone role;
            if (!BenchNames.Role(link.Role, out role))
                role = RigZone.Header3;
            switch (role)
            {
                case RigZone.Gpu:
                    Ink.L(d, p, 3, 20, 26, 23);
                    break;
                case RigZone.Board:
                    Ink.L(d, p, 4, 9, 4, 17);
                    break;
                case RigZone.Ram1:
                case RigZone.Ram2:
                    double x = role == RigZone.Ram1 ? 20 : 23;
                    Ink.L(d, p, x, 10, x, 17);
                    break;
                case RigZone.Screen:
                    d.DrawEllipse(brush, null, new Point(12, 13), 3, 3);
                    break;
                default:
                    Ink.L(d, p, 31, 11 + ((int)role - 4) * 4, 34, 9 + ((int)role - 4) * 4);
                    break;
            }

            idx++;
        }

        d.Pop();
        d.Pop();
        double left = 11 + 38 * k, span = w - left - 4;
        if (span > 10 && values.Count > 0)
        {
            for (int i = 0; i < values.Count; i++)
            {
                var v = values[i].Value;
                double part = span / values.Count;
                double level = v.Mode == "Off" ? 0 : v.Level / 100d;
                var b = level > 0 ? Ink.ColorBrush(v.Rgb, level) : Ink.Faint;
                double y = h * .73;
                d.DrawRectangle(b, null, new Rect(left + i * part, y - (h * .38 * level), Math.Max(1, part - 1.5), Math.Max(1, h * .38 * level)));
            }
        }

        d.Pop();
    }
}

internal sealed class BenchField : FrameworkElement
{
    internal Func<RigZone, Point> Project;
    internal Func<RigZone,bool> VisiblePart;
    internal BenchProfile Profile;
    internal string Selected;
    internal Point? Callout;
    internal bool LensOpen;
    internal double Azimuth;
    internal bool Flat;
    internal RigZone? Hovered;
    internal string HoverLabel;
    private DrawingGroup marks;
    private Size marksSize;
    internal BenchField()
    {
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext d)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 60)
            return;
        var strong = Ink.P(Ink.Line);
        var size=new Size(w,h);
        if(marks==null || marksSize!=size)
        {
            marks=new DrawingGroup();marksSize=size;
            using(var engraving=marks.Open())
            {
                var thin=Ink.P(Ink.Faint);
                double x0=14,x1=w-14,y0=16,y1=h-12;
                foreach(double x in new[]{x0,x1})foreach(double y in new[]{y0,y1})
                {
                    Ink.L(engraving,strong,x,y,x+(x==x0?12:-12),y);
                    Ink.L(engraving,strong,x,y,x,y+(y==y0?12:-12));
                }
                for(double y=h/2%24+28;y<h-30;y+=24)
                {
                    Ink.L(engraving,thin,x0,y,x0+((int)(y/24)%4==0?8:4),y);
                    Ink.L(engraving,thin,x1-4,y,x1,y);
                }
            }
            marks.Freeze();
        }
        d.DrawDrawing(marks);

        if (h > 270 && w > 510)
        {
            double cx = w - 76, cy = h - 45;
            Ink.L(d, strong, cx - 15, cy + 1, cx + 14, cy + 1);
            Ink.L(d, strong, cx, cy + 9, cx, cy - 12);
            if (!Flat)
            {
                double a = Azimuth * Math.PI / 180;
                Ink.L(d, Ink.P(Ink.Mark), cx, cy, cx + 14 * Math.Cos(a), cy - 11 * Math.Sin(a));
                Ink.Text(d, ((Math.Round(Azimuth)%360+360)%360) + "°", cx + 19, cy - 6, Ink.Dim);
            }
            else
                Ink.Text(d, "XY", cx + 17, cy - 6, Ink.Dim);
        }

        if (Project == null || Profile == null)
            return;
        if (Hovered.HasValue && !String.IsNullOrEmpty(HoverLabel))
        {
            var hot = Project(Hovered.Value);
            d.DrawEllipse(null, Ink.P(Ink.Soft), hot, 7, 7);
            var caption = new FormattedText(HoverLabel, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Ink.Mono, 11, Ink.Paper, Ink.PixelsPerDip);
            double ax = Ink.Fit(hot.X + 12, 4, w - caption.Width - 12), ay = Ink.Fit(hot.Y + 10, 5, h - 22);
            d.DrawRectangle(Ink.Black, null, new Rect(ax - 3, ay - 1, caption.Width + 6, caption.Height + 2));
            d.DrawText(caption, new Point(ax, ay));
        }

        Point? prior = null;
        int i = 0;
        var routePen = Ink.P(Ink.Mark, 1.4);
        foreach (string key in Profile.Route)
        {
            var l = Profile.Get(key);
            RigZone z;
            if (l == null || !BenchNames.Role(l.Role, out z))
                continue;
            i++;
            if(VisiblePart!=null && !VisiblePart(z)){prior=null;continue;}
            var p = Project(z);
            if (prior.HasValue)
                d.DrawLine(routePen, prior.Value, p);
            prior = p;
            d.DrawEllipse(Ink.Panel, routePen, p, 7, 7);
            Ink.Text(d, i.ToString(), p.X - 3, p.Y - 6, Ink.Paper);
        }

        var selected = Profile.Get(Selected);
        RigZone role;
        if (!LensOpen || !Callout.HasValue || selected == null || !BenchNames.Role(selected.Role, out role))
            return;
        var start = Project(role);
        var end = Callout.Value;
        if ((end - start).Length < 18)
            return;
        double sign = end.X > start.X ? 1 : -1;
        d.DrawLine(strong, start, new Point(end.X - sign * 16, end.Y));
        d.DrawLine(strong, new Point(end.X - sign * 16, end.Y), end);
        d.DrawEllipse(Ink.Black, Ink.P(Ink.Paper, 1.2), start, 3.5, 3.5);
    }
}

internal sealed class Schematic : FrameworkElement
{
    private static readonly Rect[] Shapes =
    {
        new Rect(12, 65, 72, 14),
        new Rect(62, 15, 5, 38),
        new Rect(70, 15, 5, 38),
        new Rect(9, 13, 5, 43),
        new Rect(80, 12, 9, 4),
        new Rect(81, 46, 9, 4),
        new Rect(17, 82, 9, 4),
        new Rect(32, 24, 23, 23)
    };
    internal BenchProfile Profile;
    internal string Selected;
    internal double Phase;
    internal event Action<RigZone> Pick;
    internal event Action<RigZone?> Hover;
    private string pictureInput;
    private int pictureAngle=-1;
    private ImageBrush pictureBrush;
    private DrawingGroup boardDrawing;
    private Size boardDrawingSize;
    internal Schematic()
    {
        Focusable = true;
        Cursor = Cursors.Cross;
        Relabel();
        MouseLeftButtonDown += (s, e) =>
        {
            Focus();
            var hit = Hit(e.GetPosition(this));
            if (hit.HasValue && Pick != null)
                Pick(hit.Value);
        };
        MouseMove += (s, e) =>
        {
            if (Hover != null)
                Hover(Hit(e.GetPosition(this)));
        };
        MouseLeave += (s, e) =>
        {
            if (Hover != null)
                Hover(null);
        };
    }

    internal void Relabel() { AutomationProperties.SetName(this,Ui.T("Схема ПК. Выбери деталь для настройки света.")); }
    private RigZone? Hit(Point point)
    {
        foreach (var z in Rig.Zones)
        {
            Rect box = Bounds(z);
            box.Inflate(4, 4);
            if (box.Contains(point))
                return z;
        }

        return null;
    }

    private double Scale
    {
        get
        {
            return Math.Max(.1, Math.Min((ActualWidth - 42) / 112, (ActualHeight - 24) / 109));
        }
    }

    private Rect Bounds(RigZone z)
    {
        var r = Shapes[(int)z];
        double k = Scale;
        return new Rect(ActualWidth / 2 + (r.X - 50) * k, ActualHeight / 2 + (r.Y - 50) * k, r.Width * k, r.Height * k);
    }

    internal Point Project(RigZone z)
    {
        var r = Bounds(z);
        return new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
    }

    protected override void OnRender(DrawingContext d)
    {
        d.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        double k = Scale, x = ActualWidth / 2 - 50 * k, y = ActualHeight / 2 - 50 * k;
        var current = Profile == null ? null : Profile.Get(Selected);
        RigZone role;
        if (current != null && !BenchNames.Role(current.Role, out role))
        {
            var cap = current.Capabilities;
            int n = cap != null && cap.Individual ? Math.Min(96, cap.LedCount) : 1;
            double size = Math.Min(ActualWidth * .55, 320);
            var box = new Rect((ActualWidth - size) / 2, ActualHeight / 2 - 16, size, 32);
            d.DrawRectangle(Ink.Panel, Ink.P(Ink.Soft), box);
            var colors=BenchColors.Sections(current.Value,cap==null?1:cap.LedCount,n);
            for (int i = 0; i < n; i++)
            {
                var fill = current.Value.Mode == "Off" ? Ink.Faint : Ink.ColorBrush(colors[i], current.Value.Level / 100d);
                d.DrawRectangle(fill, null, new Rect(box.X + 4 + i * (size - 8) / n, box.Y + 6, Math.Max(.5, (size - 8) / n - 1), 20));
            }

            return;
        }

        if(boardDrawing==null || boardDrawingSize!=RenderSize)
        {
            boardDrawing=new DrawingGroup();boardDrawingSize=RenderSize;
            using(var baseLayer=boardDrawing.Open())DrawBoard(baseLayer,x,y,k);
            boardDrawing.Freeze();
        }
        d.DrawDrawing(boardDrawing);
        var fine=Ink.P(Ink.Line);
        var detail=Ink.P(Ink.Dim,.75);
        foreach (var z in Rig.Zones)
        {
            var r = Bounds(z);
            string roleName=z.ToString();
            var l = current!=null && current.Role==roleName ? current : Profile == null ? null : Profile.Lights.LastOrDefault(a => a.Role == roleName);
            var v = l == null ? null : l.Value;
            double power = v == null ? 0 : v.Level / 100.0;
            int rgb = v == null ? 0 : BenchColors.Rgbw(v.Rgb,v.White);
            if (v != null)
            {
                double t = Phase * (.25 + v.Speed * .18);
                if (v.Mode == "Breath")
                    power *= .5 + .5 * Math.Cos(t * 2 * Math.PI);
                if (v.Mode == "Flash")
                    power *= t % 1 < .5 ? 1 : .06;
                if (v.Mode == "Chase")
                    power *= .55 + .45 * Math.Cos(t * 2 * Math.PI + (v.Reverse ? 1 : -1) * (int)z);
                if (v.Mode == "Rainbow")
                    rgb = Ink.Rgb(Hsv.ColorAt(t * .3, .75, 1));
            }

            Brush fill = v == null || v.Mode == "Off" || v.Level==0 ? Ink.Faint : Ink.ColorBrush(rgb, Math.Min(1, .08 + .86 * power));
            var border = Ink.P(l != null && l.Key == Selected ? Ink.Mark : l == null ? Ink.Line : Ink.Soft, l != null && l.Key == Selected ? 2 : 1);
            if (z == RigZone.Screen)
            {
                d.DrawEllipse(v!=null&&v.Mode=="Picture"?Brushes.Black:fill, border, Project(z), r.Width / 2, r.Height / 2);
                if(v!=null && v.Mode=="Picture" && v.Level>0)
                    d.DrawEllipse(ScreenPhoto(v),border,Project(z),r.Width/2,r.Height/2);
                d.DrawEllipse(null, Ink.P(Ink.Line), Project(z), r.Width * .39, r.Height * .39);
            }
            else
                d.DrawRectangle(fill, border, r);
            if (z == RigZone.Gpu)
                for (int n = 0; n < 3; n++)
                {
                    var c = new Point(r.X + r.Width * (.18 + .32 * n), r.Y + r.Height / 2);
                    double rad = r.Height * .36;
                    d.DrawEllipse(Ink.Panel, detail, c, rad, rad);
                    for (int j = 0; j < 7; j++)
                    {
                        double a = j * Math.PI * 2 / 7;
                        Ink.L(d, fine, c.X + rad * .24 * Math.Cos(a), c.Y + rad * .24 * Math.Sin(a), c.X + rad * .85 * Math.Cos(a + .47), c.Y + rad * .85 * Math.Sin(a + .47));
                    }
                }

            if (z == RigZone.Ram1 || z == RigZone.Ram2)
                for (int n = 1; n < 5; n++)
                    Ink.L(d, fine, r.X + r.Width * .22, r.Y + r.Height * n / 5, r.X + r.Width * .75, r.Y + r.Height * n / 5);
        }

        if (IsKeyboardFocused)
            d.DrawRectangle(null, Ink.P(Ink.Mark), new Rect(x - 3, y - 3, 100 * k + 6, 100 * k + 6));
    }

    private static void DrawBoard(DrawingContext d,double x,double y,double k)
    {
        d.DrawRectangle(Ink.B("#232421"), Ink.P(Ink.Dim, 1.4), new Rect(x, y, 100 * k, 100 * k));
        d.DrawRectangle(null, Ink.P(Ink.Line), new Rect(x + 6 * k, y + 7 * k, 87 * k, 82 * k));
        var fine = Ink.P(Ink.Line);
        for (int i = 0; i < 4; i++)
        {
            double cx = x + (i % 2 == 0 ? 3 : 97) * k, cy = y + (i < 2 ? 3 : 97) * k;
            d.DrawEllipse(null, fine, new Point(cx, cy), 1.3 * k, 1.3 * k);
            Ink.L(d, fine, cx - k * .65, cy + k * .65, cx + k * .65, cy - k * .65);
        }

        for (int i = 0; i < 8; i++)
        {
            double a = x + (18 + i * 2.3) * k;
            Ink.L(d, fine, a, y + 11 * k, a, y + 21 * k);
            Ink.L(d, fine, a, y + 21 * k, a + 3 * k, y + 24 * k);
        }

        for (int i = 0; i < 6; i++)
        {
            double cy = y + (53 + i * 1.55) * k;
            Ink.L(d, fine, x + 24 * k, cy, x + 49 * k, cy);
            Ink.L(d, fine, x + 49 * k, cy, x + (53 + i * .36) * k, cy - 4 * k);
        }

        for (int i = 0; i < 2; i++)
        {
            var pipe = new PathGeometry();
            var fig = new PathFigure
            {
                StartPoint = new Point(x + (41 + i * 3) * k, y + 26 * k)
            };
            fig.Segments.Add(new BezierSegment(new Point(x + (38 + i * 3) * k, y + (14 - i) * k), new Point(x + (16 + i) * k, y + (32 - i) * k), new Point(x + (19 + i) * k, y + 4 * k), true));
            pipe.Figures.Add(fig);
            d.DrawGeometry(null, Ink.P(Ink.Line, k * 1.5), pipe);
        }

        for (int n = 0; n < 13; n++)
            Ink.L(d, Ink.P(Ink.Line), x + (9 + n * 6) * k, y + 93 * k, x + (12 + n * 6) * k, y + 93 * k);
    }

    private Brush ScreenPhoto(BenchValue value)
    {
        if(pictureBrush==null || pictureInput!=Profile.Image || pictureAngle!=value.Rotation)
        {
            byte[] original=Profile.Image==null?null:Convert.FromBase64String(Profile.Image);
            var photo=new BitmapImage();
            using(var stream=new System.IO.MemoryStream(P22Picture.SceneFrame(new LightStyle{Mode=LightMode.Picture,Rotation=value.Rotation},original)))
            {
                photo.BeginInit();photo.StreamSource=stream;photo.CacheOption=BitmapCacheOption.OnLoad;photo.EndInit();photo.Freeze();
            }
            pictureBrush=new ImageBrush(photo) {Stretch=Stretch.Fill};
            pictureInput=Profile.Image;pictureAngle=value.Rotation;
        }
        pictureBrush.Opacity=value.Level/100d;
        return pictureBrush;
    }
}
