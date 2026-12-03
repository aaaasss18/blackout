// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

// All symbols share a 24-unit instrument engraving. The clickable surface belongs to the button.
internal static class BenchGlyph
{
    private static readonly Dictionary<string, Geometry> shapes = new Dictionary<string, Geometry>();
    internal static readonly Brush Confirmed = Ink.B("#B0C8AE");
    static BenchGlyph()
    {
        Add("plus","M4,12 H20 M12,4 V20");
        Add("rgb","M16.5,8 A4.5,4.5 0 1 1 7.5,8 A4.5,4.5 0 1 1 16.5,8 M12.5,15.5 A4.5,4.5 0 1 1 3.5,15.5 A4.5,4.5 0 1 1 12.5,15.5 M20.5,15.5 A4.5,4.5 0 1 1 11.5,15.5 A4.5,4.5 0 1 1 20.5,15.5");
        Add("compare","M3,4 H21 V20 H3 Z M12,4 V20 M6,8 H9 M15,8 H18 M15,16 H18");
        Add("target","M4,9 V4 H9 M15,4 H20 V9 M20,15 V20 H15 M9,20 H4 V15 M12,8 V16 M8,12 H16");
        Add("fan","M20,12 A8,8 0 1 1 4,12 A8,8 0 1 1 20,12 M13,12 A1,1 0 1 1 11,12 A1,1 0 1 1 13,12 M12,10 C17,5 19,9 16,11 L14,12 M13,13 C18,17 14,20 12,17 L11,14 M10,13 C5,16 4,11 7,10 L10,11");
        Add("orbit","M17,4 H21 V8 M21,4 L17,8 M19,11 A8,8 0 1 1 13,4 M3,12 H13 M10,9 L13,12 L10,15");
        Add("open-side","M4,4 H20 V20 H4 Z M8,7 V17 M11,7 H17 V12 H11 Z M11,16 H17");
        Add("case-side","M4,4 H20 V20 H4 Z M7,7 H17 V17 H7 Z");
        Add("rear","M5,3 H19 V21 H5 Z M16,9 A4,4 0 1 1 8,9 A4,4 0 1 1 16,9 M8,16 H16 M8,18 H15");
        Add("pulse","M2,13 H7 L10,6 L14,19 L17,11 H22");
        Add("temp","M10,13 V5 A2,2 0 1 1 14,5 V13 A4,4 0 1 1 10,13 M12,9 V16 M17,5 H20 M17,9 H19");
        Add("minus","M4,12 H20");
        Add("menu", "M3,6 H21 M3,12 H15 M3,18 H20");
        Add("search", "M16,10 A6,6 0 1 1 4,10 A6,6 0 1 1 16,10 M14.5,14.5 L21,21");
        Add("resetview", "M4,10 A8,8 0 1 1 5,17 M3,4 V10 H9 M10,12 H14 M12,10 V14");
        Add("play", "M7,4 L20,12 L7,20 Z");
        Add("stop", "M5,5 H19 V19 H5 Z");
        Add("gpu", "M2,5 V19 M2,7 H21 V16 H4 M7,16 V19 H14 V16 M12,11.5 A2.5,2.5 0 1 0 7,11.5 A2.5,2.5 0 1 0 12,11.5 M18.5,11.5 A2,2 0 1 0 14.5,11.5 A2,2 0 1 0 18.5,11.5");
        Add("ram", "M2,7 H22 V16 H16 L15,18 H12 L11,16 H2 Z M5,10 V13 M9,10 V13 M13,10 V13 M17,10 V13 M5,17 V19 M8,17 V19 M18,17 V19 M21,17 V19");
        Add("board", "M3,3 H20 V21 H3 Z M6,6 H12 V12 H6 Z M15,6 V14 M17.5,6 V14 M6,16 H12 M6,18.5 H14");
        Add("screen", "M20,10 A8,8 0 1 1 4,10 A8,8 0 1 1 20,10 M8,19 V21 M16,19 V21 M8,10 A4,4 0 0 1 12,6");
        Add("strip", "M2,8 H16 C21,8 22,15 17,17 H5 M5,11 V13 M9,11 V13 M13,11 V13 M18,11.5 V13");
        Add("device", "M7,3 V7 M12,3 V7 M17,3 V7 M7,17 V21 M12,17 V21 M17,17 V21 M3,9 H6 M3,15 H6 M18,9 H21 M18,15 H21 M6,6 H18 V18 H6 Z");
        Add("devices", "M3,4 H21 V15 H3 Z M8,19 H16 M12,15 V19 M6,11 H9");
        Add("ready", "M18.5,12 A6.5,6.5 0 1 1 5.5,12 A6.5,6.5 0 1 1 18.5,12");
        Add("sent", "M3,12 L8,17 L20,5 M14,18 H21");
        Add("same", "M4,9 H20 M4,15 H20");
        Add("draft", "M4,16 L4,20 L8,19 L19,8 L15,4 Z M13,6 L17,10");
        Add("pending", "M6,4 H18 M6,20 H18 M7.5,5 Q7.5,9 12,12 Q16.5,15 16.5,19 M16.5,5 Q16.5,9 12,12 Q7.5,15 7.5,19");
        Add("locked", "M5,10 H19 V20 H5 Z M8,10 V7 A4,4 0 0 1 16,7 V10 M12,14 V17");
        Add("unlock", "M5,10 H19 V20 H5 Z M8,10 V7 A4,4 0 0 1 15.8,5.5 M12,14 V17");
        Add("offline", "M5,5 L19,19 M6,9 L4,11 L9,16 L11,14 M16,10 L18,8 M13,7 L15,5 M3,19 L7,15");
        Add("busy", "M7,4 V15 A3,3 0 0 0 10,18 H16 M4,7 L7,4 L10,7 M17,20 V9 A3,3 0 0 0 14,6 H12");
        Add("unknown", "M8,8 A4,4 0 1 1 14,11.5 Q12,13 12,15 M12,18.5 V19");
        Add("error", "M12,3 L22,20 H2 Z M12,9 V13 M12,16 V17");
        Add("power", "M12,2 V11 M7.5,5.5 A8,8 0 1 0 16.5,5.5");
        Add("send", "M3,13 L20.5,4 L15,21 L11,14 Z M11,14 L19.5,5");
        Add("keyboard", "M2,5 H22 V18 H2 Z M5,9 H6 M9,9 H10 M13,9 H14 M17,9 H18 M6,14 H17");
        Add("scene", "M3,6 H21 V19 H3 Z M3,10 H21 M7,6 L5,10 M12,6 L10,10 M17,6 L15,10");
        Add("export","M4,13 V20 H20 V13 M12,16 V3 M8,7 L12,3 L16,7");
        Add("import","M4,13 V20 H20 V13 M12,3 V15 M8,11 L12,15 L16,11");
        Add("route", "M5,16 L10,8 L19,14 M7,18 A2,2 0 1 1 3,18 A2,2 0 1 1 7,18 M12,6 A2,2 0 1 1 8,6 A2,2 0 1 1 12,6 M22,15 A2,2 0 1 1 18,15 A2,2 0 1 1 22,15");
        Add("cube", "M3,7 L12,2 L21,7 V17 L12,22 L3,17 Z M3,7 L12,12 L21,7 M12,12 V22");
        Add("flat", "M3,4 H21 V20 H3 Z M7,8 H12 V13 H7 Z M16,8 V14 M7,16 H12");
        Add("undo", "M4,9 H14 A5.5,5.5 0 0 1 14,20 H11 M9,4 L4,9 L9,14");
        Add("redo", "M20,9 H10 A5.5,5.5 0 0 0 10,20 H13 M15,4 L20,9 L15,14");
        Add("pin", "M9,3 L18,7 L16,9 L14,14 L15,17 L6,13 L9,12 L11,6 Z M9,15 L6,21");
        Add("pinned", "M7,3 H17 L15,6 V12 L18,15 H6 L9,12 V6 Z M12,15 V22");
        Add("close", "M6,6 L18,18 M18,6 L6,18");
        Add("prev", "M15,5 L8,12 L15,19");
        Add("next", "M9,5 L16,12 L9,19");
        Add("down", "M5,9 L12,16 L19,9");
        Add("up", "M5,15 L12,8 L19,15");
        Add("refresh", "M4,10 A8,8 0 0 1 18,6 L20,8 M20,3 V8 H15 M20,14 A8,8 0 0 1 6,18 L4,16 M4,21 V16 H9");
        Add("journal", "M5,3 H19 V21 H5 Z M8,7 H16 M8,11 H16 M8,15 H13");
        Add("adapters", "M7,2 V7 M15,2 V7 M5,7 H17 V10 A6,6 0 0 1 5,10 Z M11,16 V21 H18");
        Add("info", "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M12,11 V17 M12,7 V7.7");
        Add("photo", "M3,4 H21 V20 H3 Z M3,17 L8,11 L13,16 L16,13 L21,18 M17,8 A1,1 0 1 1 15,8 A1,1 0 1 1 17,8");
        Add("copy", "M8,8 H20 V21 H8 Z M16,5 V3 H4 V16 H5");
        Add("paste", "M8,5 H5 V21 H19 V5 H16 M9,3 H15 V7 H9 Z M8,12 H16 M8,16 H14");
        Add("tune", "M3,6 H9 M13,6 H21 M3,12 H15 M19,12 H21 M3,18 H6 M10,18 H21 M10,3 V9 M16,9 V15 M7,15 V21");
    }

    private static void Add(string id, string path)
    {
        var geometry = Geometry.Parse(path);
        geometry.Freeze();
        shapes.Add(id, geometry);
    }

    internal static string Device(BenchDevice d)
    {
        if (d.Zones.Any(z => z.Format == "Display")) return "screen";
        foreach (var name in new[] { "Board", "Ram1", "Ram2", "Gpu", "Header1", "Header2", "Header3" })
            if (d.Zones.Any(z => z.Role == name)) return Role(name);
        return "device";
    }
    internal static string Role(string role)
    {
        if (role == "Board") return "board";
        if (role == "Gpu") return "gpu";
        if (role == "Screen") return "screen";
        if (role == "Ram1" || role == "Ram2") return "ram";
        return role != null && role.StartsWith("Header", StringComparison.Ordinal) ? "strip" : "device";
    }

    internal static Image Icon(string id, Brush ink, double size = 17)
    {
        var pen = new Pen(ink, 1.65) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 24, 24));
            dc.DrawGeometry(null, pen, shapes[id]);
        }
        var source = new DrawingImage(group);
        source.Freeze();
        return new Image { Width = size, Height = size, Source = source, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
    }

    internal static void On(Button button, string id, string caption = "", Brush tone = null)
    {
        string tag = id + "/" + caption;
        var existing = button.Content as StackPanel;
        Brush brush = tone ?? Ink.Paper;
        if (existing != null && Equals(existing.Tag, tag) && ReferenceEquals(((Image)existing.Children[0]).Tag, brush)) return;
        var line = new StackPanel { Orientation = Orientation.Horizontal, Tag = tag };
        var image = Icon(id, brush);
        image.Tag = brush;
        line.Children.Add(image);
        if (!String.IsNullOrEmpty(caption))
            line.Children.Add(new TextBlock { Text = caption, Margin = new Thickness(7,0,0,0), VerticalAlignment = VerticalAlignment.Center });
        button.Content = line;
    }

    internal static void Describe(FrameworkElement element, string text)
    {
        element.ToolTip = text;
        AutomationProperties.SetName(element, text);
        AutomationProperties.SetHelpText(element, text);
    }
}
