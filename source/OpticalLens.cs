// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

internal sealed class OpticalLens : Border
{
    private readonly DockPanel shell = new DockPanel(), head = new DockPanel();
    private readonly StackPanel content = new StackPanel();
    private readonly TextBlock title = Ink.Label("", 13, Ink.Paper), detail = Ink.Label("", 10, Ink.Soft);
    private readonly TextBlock invalid = Ink.Label("", 11, Ink.Error);
    private readonly ScrollViewer scroll = new ScrollViewer
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly Button pin, shut;
    private BenchLink link;
    private ZoneCaps caps;
    private bool advanced, building, choosingMode, compact, shortLens;
    private Viewbox dialView;
    private StackPanel dialFields;
    private ColumnDefinition dialColumn;
    private Button priorMode,nextMode;
    private int pixel = -1;
    private Point drag;
    internal bool Pinned;
    internal event Action Commit, Change, Close, OpenPhoto, CopyColor, PasteColor;
    internal event Action<Point> MoveBy;
    internal Func<int[]> SceneColors;
    internal OpticalLens()
    {
        Width = 239;
        Padding = new Thickness(2, 1, 3, 3);
        SnapsToDevicePixels = true;
        head.Margin = new Thickness(13, 5, 4, 4);
        head.Cursor = Cursors.SizeAll;
        head.LastChildFill = true;
        shut = Ink.Key("×", Ui.T("Закрыть линзу · Esc"), () =>
        {
            if (Close != null)
                Close();
        });
        shut.Padding = new Thickness(6, 1, 6, 1);
        BenchGlyph.On(shut, "close");
        DockPanel.SetDock(shut, Dock.Right);
        head.Children.Add(shut);
        pin = Ink.Key("◇", Ui.T("Закрепить или освободить линзу"), () => TogglePin());
        pin.Padding = new Thickness(6, 1, 6, 1);
        PaintPin();
        pin.KeyDown += (s,e) =>
        {
            if (e.Key!=Key.Left && e.Key!=Key.Right && e.Key!=Key.Up && e.Key!=Key.Down) return;
            if (!Pinned) TogglePin();
            if (MoveBy!=null) MoveBy(new Point(e.Key==Key.Left ? -12 : e.Key==Key.Right ? 12 : 0,e.Key==Key.Up ? -12 : e.Key==Key.Down ? 12 : 0));
            e.Handled=true;
        };
        DockPanel.SetDock(pin, Dock.Right);
        head.Children.Add(pin);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.FontWeight = FontWeights.SemiBold;
        head.Children.Add(title);
        DockPanel.SetDock(head, Dock.Top);
        shell.Children.Add(head);
        head.MouseLeftButtonDown += (s, e) =>
        {
            if (e.Handled)
                return;
            drag = e.GetPosition(Parent as UIElement);
            head.CaptureMouse();
            e.Handled = true;
        };
        head.MouseMove += (s, e) =>
        {
            if (!head.IsMouseCaptured)
                return;
            var now = e.GetPosition(Parent as UIElement);
            var delta = now - drag;
            drag = now;
            if (delta.Length > 0)
            {
                Pinned = true;
                PaintPin();
                if (MoveBy != null)
                    MoveBy(new Point(delta.X, delta.Y));
            }
        };
        head.MouseLeftButtonUp += (s, e) =>
        {
            if (head.IsMouseCaptured)
                head.ReleaseMouseCapture();
        };
        detail.Margin = new Thickness(13, 0, 8, 5);
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        DockPanel.SetDock(detail, Dock.Top);
        shell.Children.Add(detail);
        invalid.Margin = new Thickness(10, 0, 6, 2);
        invalid.TextWrapping = TextWrapping.Wrap;
        invalid.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(invalid, Dock.Top);
        shell.Children.Add(invalid);
        content.Margin = new Thickness(8, 1, 8, 7);
        scroll.Content = content;
        shell.Children.Add(scroll);
        Child = shell;
    }

    protected override void OnRender(DrawingContext d)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20)
            return;
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(.5, 10), true, true);
            g.PolyLineTo(new[] { new Point(10, .5), new Point(w - 1, .5), new Point(w - 1, h - 10), new Point(w - 11, h - .5), new Point(.5, h - .5) }, true, false);
        }

        d.DrawGeometry(Ink.Panel, Ink.P(Ink.Line), shape);
        Ink.L(d, Ink.P(Ink.Mark, 1.3), 1, 11, 11, 1);
        Ink.L(d, Ink.P(Ink.Faint), 11, 47, w - 11, 47);
        for (int i = 0; i < 4; i++)
            Ink.L(d, Ink.P(Ink.Line), w - 32 + i * 4, h - 4, w - 30 + i * 4, h - 6);
        if (IsKeyboardFocusWithin)
            d.DrawLine(Ink.P(Ink.Mark), new Point(14, 1.5), new Point(42, 1.5));
    }

    internal void Relabel()
    {
        BenchGlyph.Describe(shut,Ui.T("Закрыть линзу"));
        PaintPin();
    }

    internal void SetCompact(bool value,bool shortLayout)
    {
        if(compact==value && shortLens==shortLayout)return;
        compact=value;
        shortLens=shortLayout;
        ApplyDensity();
    }

    private void ApplyDensity()
    {
        detail.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        if(dialView!=null)dialView.MaxWidth=dialView.MaxHeight=shortLens?62:compact?78:112;
        if(dialColumn!=null)dialColumn.Width=shortLens?new GridLength(66):new GridLength(1.16,GridUnitType.Star);
        if(dialFields!=null)
        {
            dialFields.Orientation=shortLens?Orientation.Horizontal:Orientation.Vertical;
            if(dialFields.Children.Count>1)
                ((FrameworkElement)dialFields.Children[1]).Margin=shortLens?new Thickness(6,0,0,0):new Thickness();
        }
        if(priorMode!=null)priorMode.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        if(nextMode!=null)nextMode.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
    }

    internal void TogglePin()
    {
        Pinned = !Pinned;
        PaintPin();
        if (MoveBy != null)
            MoveBy(new Point());
    }

    private void PaintPin()
    {
        BenchGlyph.On(pin, Pinned ? "pinned" : "pin", "", Pinned ? Ink.Mark : Ink.Soft);
        BenchGlyph.Describe(pin, Pinned ? Ui.T("Освободить линзу") : Ui.T("Закрепить линзу"));
    }

    internal void Set(BenchLink l, Endpoint e, bool reset = false)
    {
        if (l == null)
            return;
        if (reset || link == null || link.Key != l.Key)
        {
            pixel = -1;
            advanced = false; choosingMode = false;
            scroll.ScrollToTop();
        }

        link = l;
        caps = e == null ? l.Capabilities : e.Zone;
        title.Text = l.DisplayLabel;
        title.ToolTip = l.DisplayLabel;
        detail.Text = e == null ? Ui.T("Профиль · устройство отсутствует") : e.Device.DisplayName;
        detail.ToolTip = detail.Text;
        Build();
    }

    private void Tick()
    {
        if (Commit != null)
            Commit();
    }

    private void Announce()
    {
        if (Change != null)
            Change();
    }

    private void Mutate(Action action, bool redraw = true)
    {
        Tick();
        action();
        if (redraw)
            Build();
        Announce();
    }

    private int SelectedColor()
    {
        var p = pixel < 0 || link.Value.Pixels == null ? null : link.Value.Pixels.FirstOrDefault(i => i.Index == pixel);
        return p == null ? link.Value.Rgb : p.Rgb;
    }

    private int SelectedWhite()
    {
        var p = pixel < 0 || link.Value.Pixels == null ? null : link.Value.Pixels.FirstOrDefault(i => i.Index == pixel);
        return p == null ? link.Value.White : p.White;
    }

    private void SetColor(int rgb, int white)
    {
        if (pixel < 0)
        {
            link.Value.Rgb = rgb;
            link.Value.White = white;
            return;
        }

        if (link.Value.Pixels == null)
            link.Value.Pixels = new System.Collections.Generic.List<PixelValue>();
        var px = link.Value.Pixels.FirstOrDefault(i => i.Index == pixel);
        if (px == null)
        {
            px = new PixelValue
            {
                Index = pixel
            };
            link.Value.Pixels.Add(px);
        }

        px.Rgb = rgb;
        px.White = white;
    }

    private static Button Step(string name, string description, Action action)
    {
        var b = Ink.Key(name, description, action);
        if (name == "‹" || name == "›") BenchGlyph.On(b, name == "‹" ? "prev" : "next");
        b.Padding = new Thickness(6, 0, 6, 0);
        return b;
    }

    private void Build()
    {
        building = true;
        try
        {
            invalid.Visibility = Visibility.Collapsed;
            content.Children.Clear();
            dialView=null;dialFields=null;dialColumn=null;priorMode=nextMode=null;
            if (caps == null || caps.Modes == null || caps.Modes.Count == 0)
            {
                content.Children.Add(Ink.Label(Ui.T("Возможности неизвестны"), 12, Ink.Soft));
                return;
            }

            var s = link.Value;
            var m = caps.Mode(s.Mode);
            var mode = new DockPanel();
            string modeName = m == null ? BenchNames.Mode(s.Mode) : m.Name ?? BenchNames.Mode(m.Id);
            if (caps.Modes.Count > 1)
            {
                var back = Step("‹", Ui.T("Предыдущий режим"), () => Cycle(-1));
                var next = Step("›", Ui.T("Следующий режим"), () => Cycle(1));
                priorMode=back;nextMode=next;
                DockPanel.SetDock(back, Dock.Left); DockPanel.SetDock(next, Dock.Right);
                mode.Children.Add(back); mode.Children.Add(next);
                var current = Ink.Key("", Ui.T("Выбрать эффект"), () => { choosingMode = !choosingMode; Build(); });
                current.Padding = new Thickness(2,4,2,4);
                current.BorderBrush = Ink.Line; current.FontWeight = FontWeights.SemiBold;
                var face = new DockPanel();
                var chevron=BenchGlyph.Icon(choosingMode ? "up" : "down", Ink.Soft,12);
                chevron.Margin=new Thickness(4,0,0,0); DockPanel.SetDock(chevron,Dock.Right);
                face.Children.Add(chevron);
                var label=Ink.Label(modeName,12,Ink.Paper);
                label.TextTrimming=TextTrimming.CharacterEllipsis; face.Children.Add(label);
                current.Content=face;
                mode.Children.Add(current);
            }
            else
            {
                choosingMode=false;
                var fixedMode=Ink.Label(modeName,12,Ink.Paper);
                fixedMode.Margin=new Thickness(5); mode.Children.Add(fixedMode);
            }
            content.Children.Add(mode);
            if (choosingMode)
            {
                foreach (var option in caps.Modes)
                {
                    var wanted = option;
                    var text = wanted.Name ?? BenchNames.Mode(wanted.Id);
                    var pick = Ink.Key("", text, () => SetMode(wanted));
                    BenchGlyph.On(pick, wanted.Id == s.Mode ? "sent" : "ready", text);
                    pick.HorizontalContentAlignment = HorizontalAlignment.Left;
                    content.Children.Add(pick);
                }
                return;
            }
            if (m == null)
            {
                content.Children.Add(Ink.Label(Ui.T("Режим недоступен на этой зоне"), 11, Ink.Error));
                return;
            }

            if (m.Color || m.Brightness)
            {
                var face = new Grid
                {
                    Margin = new Thickness(0, 6, 0, 2)
                };
                var dial = new LensDial
                {
                    Level = m.Brightness,
                    Hue = m.Color,
                    Light = s.Level,
                    Rgb = SelectedColor(),
                    Step = m.LevelStep
                };
                dialColumn=new ColumnDefinition();
                face.ColumnDefinitions.Add(dialColumn);
                face.ColumnDefinitions.Add(new ColumnDefinition());
                dialView=new Viewbox { Child = dial, MaxWidth = 112, MaxHeight = 112, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
                face.Children.Add(dialView);
                var fields = dialFields = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(7, 0, 0, 0)
                };
                TextBox hex = null, level = null;
                if (m.Color)
                {
                    var colorField=new StackPanel();
                    fields.Children.Add(colorField);
                    hex = Field(colorField, Ui.T("Цвет HEX"), SelectedColor().ToString("X6"), v =>
                    {
                        int rgb;
                        if (v.TrimStart('#').Length != 6 || !Int32.TryParse(v.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb))
                            return false;
                        Mutate(() => SetColor(rgb, SelectedWhite()));
                        return true;
                    });
                }

                if (m.Brightness)
                {
                    var levelField=new StackPanel();
                    fields.Children.Add(levelField);
                    level = Number(levelField, Ui.T("Яркость, %"), s.Level, 0, 100, number => Mutate(() => s.Level = BenchValue.SnapLevel(number,m.LevelStep)));
                }
                dial.Begin += Tick;
                dial.ValueChanged += (rgb, b) =>
                {
                    if (m.Color)
                        SetColor(rgb, SelectedWhite());
                    if (m.Brightness)
                        s.Level = b;
                    if (hex != null)
                        hex.Text = rgb.ToString("X6");
                    if (level != null)
                        level.Text = s.Level.ToString();
                    Announce();
                };
                Grid.SetColumn(fields, 1);
                face.Children.Add(fields);
                content.Children.Add(face);
                if(m.Color && SceneColors!=null)
                {
                    var colors=SceneColors();
                    if(colors.Length>1)
                    {
                        var swatches=new WrapPanel {Margin=new Thickness(0,2,0,4)};
                        foreach(int rgb in colors)
                        {
                            int choice=rgb;
                            var swatch=Ink.Key("",Ui.T("Цвет из сцены #")+choice.ToString("X6"),()=>
                            {
                                if(SelectedColor()!=choice)Mutate(()=>SetColor(choice,SelectedWhite()));
                            });
                            swatch.Padding=new Thickness(2,2,2,2);swatch.Margin=new Thickness(0,0,3,0);
                            swatch.BorderBrush=SelectedColor()==choice?Ink.Mark:Ink.Faint;
                            swatch.Content=new Border {Width=19,Height=12,Background=Ink.ColorBrush(choice)};
                            swatches.Children.Add(swatch);
                        }
                        content.Children.Add(swatches);
                    }
                }
            }

            if (m.Speed || m.Direction || s.Mode == "Picture")
            {
                var motion = new StackPanel
                {
                    Orientation = Orientation.Horizontal
                };
                content.Children.Add(motion);
                if (m.Speed)
                {
                    var b = new StackPanel
                    {
                        Width = 92
                    };
                    Number(b, Ui.T("Скорость 1–") + m.SpeedSteps, s.Speed, 1, m.SpeedSteps, n => Mutate(() => s.Speed = n));
                    motion.Children.Add(b);
                }

                if (m.Direction)
                {
                    var dir = Step(s.Reverse ? Ui.T("←  Назад") : Ui.T("Вперёд  →"), Ui.T("Сменить направление"), () => Mutate(() => s.Reverse = !s.Reverse));
                    dir.Margin = new Thickness(6, 5, 0, 0);
                    motion.Children.Add(dir);
                }

                if (s.Mode == "Picture")
                {
                    motion.Children.Add(Step(Ui.T("Изображение…"), Ui.T("Открыть изображение для экрана"), () =>
                    {
                        if (OpenPhoto != null)
                            OpenPhoto();
                    }));
                    motion.Children.Add(Step(s.Rotation * 90 + "° ↻", Ui.T("Повернуть изображение на 90°"), () => Mutate(() => s.Rotation = (s.Rotation + 1) % 4)));
                }
            }

            if (!m.Brightness && s.Mode != "Off")
                content.Children.Add(Ink.Label(Ui.T("Яркость фиксирована"), 11, Ink.Soft));
            if (m.Id.StartsWith("fx-", StringComparison.Ordinal))
            {
                var caption = Ink.Label(Ui.T("Аппаратный эффект исполняет контроллер. Здесь показан базовый цвет."), 11, Ink.Soft);
                caption.TextWrapping = TextWrapping.Wrap;
                content.Children.Add(caption);
            }

            if (m.Color || m.Direction || caps.Modes.Count > 1)
            {
                var more = Ink.Key((advanced ? "−   " : "+   ") + (m.Color ? Ui.T("Точные каналы") : Ui.T("Точные значения")), Ui.T("Числовые значения параметров зоны"), () =>
                {
                    advanced = !advanced;
                    Build();
                });
                BenchGlyph.On(more, advanced ? "up" : "down", m.Color ? Ui.T("Точные каналы") : Ui.T("Точные значения"));
                more.HorizontalContentAlignment = HorizontalAlignment.Left;
                more.Padding = new Thickness(3, 3, 3, 3);
                content.Children.Add(more);
                if (advanced)
                {
                    if (m.Color)
                    {
                        var buffer = new DockPanel();
                        var paste = Ink.Key("", Ui.T("Вставить цвет зоны · Ctrl+V"), () => { if (PasteColor != null) PasteColor(); });
                        var copy = Ink.Key("", Ui.T("Скопировать цвет зоны · Ctrl+C"), () => { if (CopyColor != null) CopyColor(); });
                        BenchGlyph.On(copy, "copy"); BenchGlyph.On(paste, "paste");
                        DockPanel.SetDock(paste, Dock.Right); DockPanel.SetDock(copy, Dock.Right);
                        buffer.Children.Add(paste); buffer.Children.Add(copy);
                        buffer.Children.Add(Ink.Label(Ui.T("Цвет зоны"), 11, Ink.Soft));
                        content.Children.Add(buffer);
                    }
                    if (caps.Individual && s.Mode == "Solid")
                    {
                        Number(content, Ui.T("LED  ·  0 = вся зона"), pixel + 1, 0, caps.LedCount, n =>
                        {
                            pixel = n - 1;
                            Build();
                        });
                        var leds = new PixelRuler(caps.LedCount, s, pixel);
                        leds.Pick += n =>
                        {
                            pixel = n;
                            Build();
                        };
                        content.Children.Add(leds);
                    }

                    if (m.Color)
                    {
                        var channels = new System.Windows.Controls.Primitives.UniformGrid
                        {
                            Rows = 1
                        };
                        content.Children.Add(channels);
                        int col = SelectedColor();
                        foreach (string name in caps.Format == "RGBW" ? new[]
                        {
                            "R",
                            "G",
                            "B",
                            "W"
                        }

                        : new[]
                        {
                            "R",
                            "G",
                            "B"
                        }

                        )
                        {
                            string ch = name;
                            int shift = ch == "R" ? 16 : ch == "G" ? 8 : 0;
                            var cell = new StackPanel
                            {
                                Margin = new Thickness(0, 0, 3, 0)
                            };
                            channels.Children.Add(cell);
                            Number(cell, ch, ch == "W" ? SelectedWhite() : (col >> shift) & 255, 0, 255, n => Mutate(() =>
                            {
                                if (ch == "W")
                                    SetColor(SelectedColor(), n);
                                else
                                    SetColor((SelectedColor() & ~(255 << shift)) | (n << shift), SelectedWhite());
                            }));
                        }
                    }

                    if (m.Direction)
                        Number(content, Ui.T("Направление · 0 вперёд / 1 назад"), s.Reverse ? 1 : 0, 0, 1, n => Mutate(() => s.Reverse = n == 1));
                    if (s.Mode == "Picture")
                        Field(content, Ui.T("Поворот · 0 / 90 / 180 / 270°"), (s.Rotation * 90).ToString(), v =>
                        {
                            int deg;
                            if (!Int32.TryParse(v, out deg) || deg < 0 || deg > 270 || deg % 90 != 0)
                                return false;
                            Mutate(() => s.Rotation = deg / 90);
                            return true;
                        });
                    if (caps.Modes.Count > 1)
                        Number(content, Ui.T("Режим · 1–") + caps.Modes.Count, caps.Modes.IndexOf(m) + 1, 1, caps.Modes.Count, n => Mutate(() =>
                        {
                            s.Mode = caps.Modes[n - 1].Id;
                            s.Fit(caps);
                            pixel = -1;
                        }));
                }
            }
        }
        finally
        {
            ApplyDensity();
            building = false;
        }
    }

    private void Cycle(int step)
    {
        int i = caps.Modes.FindIndex(candidate => candidate.Id == link.Value.Mode);
        SetMode(caps.Modes[(i + step + caps.Modes.Count) % caps.Modes.Count]);
    }

    private void SetMode(ModeCaps m)
    {
        choosingMode = false;
        if (link.Value.Mode == m.Id) { Build(); return; }
        Mutate(() =>
        {
            link.Value.Mode = m.Id;
            link.Value.Fit(caps);
            pixel = -1;
        });
    }

    private TextBox Number(Panel parent, string label, int value, int min, int max, Action<int> change)
    {
        return Field(parent, label, value.ToString(), text =>
        {
            int n;
            if (!Int32.TryParse(text, out n) || n < min || n > max)
                return false;
            change(n);
            return true;
        });
    }

    private TextBox Field(Panel parent, string label, string initial, Func<string, bool> submit)
    {
        parent.Children.Add(Ink.Label(label, 10, Ink.Soft));
        var box = new TextBox
        {
            Text = initial,
            MinWidth = 22,
            Margin = new Thickness(0, 0, 0, 3),
            ToolTip = label + Ui.T(" · Enter подтверждает")
        };
        AutomationProperties.SetName(box, label);
        parent.Children.Add(box);
        Action accept = () =>
        {
            if (building || !box.IsLoaded || box.Text == initial)
                return;
            string v = box.Text.Trim();
            if (submit(v))
                initial = v;
            else
            {
                box.BorderBrush = Ink.Error;
                invalid.Text = Ui.T("Проверь поле «") + label + "»";
                invalid.Visibility = Visibility.Visible;
                box.ToolTip = invalid.Text;
                box.SelectAll();
            }
        };
        box.KeyDown += (a, b) =>
        {
            if (b.Key == Key.Enter)
            {
                accept();
                b.Handled = true;
            }
        };
        box.LostKeyboardFocus += (a, b) => accept();
        return box;
    }

    private sealed class PixelRuler : FrameworkElement
    {
        private readonly int count, selected;
        private readonly BenchValue state;
        internal event Action<int> Pick;
        internal PixelRuler(int n, BenchValue s, int active)
        {
            count = n;
            state = s;
            selected = active;
            Height = 20;
            Cursor = Cursors.Cross;
            ToolTip = Ui.T("Выбрать LED по его положению. Точный индекс — в поле выше.");
            MouseLeftButtonDown += (sender, e) =>
            {
                if (Pick != null)
                    Pick((int)Ink.Fit(e.GetPosition(this).X / Math.Max(1, ActualWidth) * count, 0, count - 1));
            };
        }

        protected override void OnRender(DrawingContext d)
        {
            int bins = Math.Min(128, count);
            double span = ActualWidth / Math.Max(1, bins);
            for (int i = 0; i < bins; i++)
            {
                int index = i * count / bins;
                var p = state.Pixels == null ? null : state.Pixels.FirstOrDefault(px => px.Index >= index && px.Index < (i + 1) * count / bins);
                int rgb = p == null ? state.Rgb : p.Rgb, w = p == null ? state.White : p.White;
                rgb = (Math.Min(255, (rgb >> 16) + w) << 16) | (Math.Min(255, ((rgb >> 8) & 255) + w) << 8) | Math.Min(255, (rgb & 255) + w);
                d.DrawRectangle(Ink.ColorBrush(rgb, state.Level / 100d), null, new Rect(i * span, 4, Math.Max(.5, span - 1), 9));
            }

            if (selected >= 0)
            {
                double x = (selected + .5) * ActualWidth / count;
                Ink.L(d, Ink.P(Ink.Paper, 2), x, 14, x, 18);
            }
        }
    }
}
