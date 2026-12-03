// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

internal sealed partial class BenchWindow : Window
{
    private readonly bool proof;
    internal readonly BenchSession Session = new BenchSession();
    internal AdapterHub Hub;
    private readonly RamSession memory = new RamSession();
    private readonly Grid root = new Grid(), stage = new Grid(), viewHost = new Grid(), footer = new Grid();
    private readonly Canvas floating = new Canvas
    {
        ClipToBounds = true
    };
    private readonly BenchField field = new BenchField();
    internal readonly OpticalLens Lens = new OpticalLens
    {
        Visibility = Visibility.Collapsed
    };
    private readonly Border sheet = new Border
    {
        Visibility = Visibility.Collapsed,
        Background = Ink.Panel,
        BorderBrush = Ink.Line,
        BorderThickness = new Thickness(1),
        Padding = new Thickness(12),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly StackPanel topLeft = new StackPanel
    {
        Orientation = Orientation.Horizontal
    }, tools = new StackPanel
    {
        Orientation = Orientation.Horizontal
    }, film = new StackPanel
    {
        Orientation = Orientation.Horizontal
    };
    private readonly TextBlock name = Ink.Label("", 14, Ink.Paper), status = Ink.Label("", 11, Ink.Soft), mark = Ink.Label("BLACKOUT", 15, Ink.Paper);
    private readonly Button command, kill, format, route, transfer, moreSend, undoKey, redoKey, activity;
    private readonly Button scenesKey, devicesKey;
    private readonly DockPanel statusBar;
    private readonly Border filmRail;
    private bool compactFooter;
    private readonly ScrollViewer filmScroll = new ScrollViewer
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly List<BenchProfile> reels = new List<BenchProfile>();
    private readonly List<FilmFrame> frames = new List<FilmFrame>();
    private readonly List<Func<string>> log = new List<Func<string>>();
    private List<TransferReceipt> lastTransfer;
    private string feedbackShape = "ready";
    private readonly Dictionary<string, string> plugins = new Dictionary<string, string>();
    private Dictionary<string, string> bindings = new Dictionary<string, string>();
    private readonly DispatcherTimer storage = new DispatcherTimer(), filmTime = new DispatcherTimer(), healthTime = new DispatcherTimer(), planTime = new DispatcherTimer();
    private RigView rig;
    private RigView.CameraPose? savedCamera;
    private Schematic plan;
    private FrameworkElement viewport;
    internal string Selected;
    private int generation, quality = -1, filmIndex, scale = 100;
    private double fx;
    private readonly ModeCaps[] previewModes = new ModeCaps[8];
    private readonly Color? [, ] previewPixels = new Color? [8, 4];
    private bool simulation, flat, reduce, expanded, routeEdit, lensOpen, openRgb, opening, closed, dirty, persist, loading, ready, tx, pendingOff, checking;
    private Point lensPos;
    private bool previewQueued;
    private readonly TranslateTransform lensPosition = new TranslateTransform();
    private string sheetKind;
    private CancellationTokenSource routeCancel;
    private int EffectiveQuality
    {
        get
        {
            return quality >= 0 ? quality : (RenderCapability.Tier >> 16) >= 2 ? 1 : 0;
        }
    }

    private string ScenePath
    {
        get
        {
            return Path.Combine(LocalState.Folder, simulation ? "simulation.bench" : "desk.bench");
        }
    }

    private string FilmPath
    {
        get
        {
            return Path.Combine(LocalState.Folder, simulation ? "simulation-reel.json" : "desk-reel.json");
        }
    }

    internal BenchWindow() : this(false)
    {
    }

    internal BenchWindow(bool test, bool startInSimulator = false)
    {
        proof = test;
        Title = Ui.T("Blackout · Оптический стенд");
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(Ui.English ? "en-US" : "ru-RU");
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Blackout.ico"))
        {
            var frames = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames;
            Icon = frames.OrderBy(f => Math.Abs(f.PixelWidth - 64)).First();
        }
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ink.Black;
        Foreground = Ink.Paper;
        Width = Math.Min(1280, SystemParameters.WorkArea.Width);
        Height = Math.Min(820, SystemParameters.WorkArea.Height);
        MinWidth = 300;
        MinHeight = 222;
        SizeToContent = SizeToContent.Manual;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Blackout.Bench.xaml"))
            Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(stream));
        if (!test)
        {
            reduce = LocalState.ReadInt("BenchReduce", SystemParameters.ClientAreaAnimation ? 0 : 1) != 0;
            quality = (int)Ink.Fit(LocalState.ReadInt("BenchQuality", -1), -1, 2);
            scale = (int)Ink.Fit(LocalState.ReadInt("BenchScale", 100), 75, 150);
        }

        if (!test)
            try
            {
                string f = Path.Combine(LocalState.Folder, "bindings.json");
                if (File.Exists(f) && new FileInfo(f).Length <= 1024 * 1024)
                    bindings = BenchJson.Read<Dictionary<string, string>>(File.ReadAllBytes(f)) ?? new Dictionary<string, string>();
            }
            catch (Exception e)
            {
                Record(Ui.T("Локальные привязки · ") + e.Message);
            }

        flat = !test && (LocalState.ReadInt("BenchFlat", 0) != 0 || (RenderCapability.Tier >> 16) == 0);
        root.LayoutTransform = new ScaleTransform(scale / 100d, scale / 100d);
        root.Background = Ink.Black;
        Content = root;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var toolbar = new DockPanel
        {
            Margin = new Thickness(13, 5, 13, 5),
            LastChildFill = true
        };
        var top = new Border
        {
            Child = toolbar,
            BorderBrush = Ink.Line,
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        root.Children.Add(top);
        command = Ink.Key(Ui.T("Меню"), Ui.T("Меню и поиск · Пробел"), () => TogglePage("commands",Commands));
        command.BorderBrush = Ink.Line;

        DockPanel.SetDock(command, Dock.Right);
        toolbar.Children.Add(command);
        kill = Ink.Key(Ui.T("Погасить"), Ui.T("Погасить все доступные устройства"), () => Transmit("stop"));
        kill.Background = Ink.B("#32322C");
        kill.FontWeight = FontWeights.SemiBold;
        kill.Margin = new Thickness(5, 0, 8, 0);
        DockPanel.SetDock(kill, Dock.Right);
        toolbar.Children.Add(kill);
        var sig = new Image
        {
            Source = Icon,
            Width = 26,
            Height = 27,
            Margin = new Thickness(0, 0, 7, 0)
        };
        topLeft.Children.Add(sig);
        mark.FontFamily = new FontFamily("Bahnschrift, Segoe UI");
        mark.FontWeight = FontWeights.Bold;
        mark.Margin = new Thickness(0, 0, 13, 0);
        topLeft.Children.Add(mark);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.Margin = new Thickness(9, 0, 0, 0);
        name.Foreground = Ink.Soft;
        var ident = new DockPanel();
        DockPanel.SetDock(topLeft, Dock.Left);
        ident.Children.Add(topLeft);
        ident.Children.Add(name);
        toolbar.Children.Add(ident);
        Grid.SetRow(stage, 1);
        stage.ClipToBounds = true;
        root.Children.Add(stage);
        var light = new RadialGradientBrush
        {
            Center = new Point(.5, .42),
            GradientOrigin = new Point(.5, .44),
            RadiusX = .7,
            RadiusY = .78
        };
        light.GradientStops.Add(new GradientStop(Color.FromRgb(47, 47, 43), 0));
        light.GradientStops.Add(new GradientStop(Color.FromRgb(26, 27, 25), .65));
        light.GradientStops.Add(new GradientStop(Color.FromRgb(21, 22, 20), 1));
        stage.Background = light;
        stage.Children.Add(viewHost);
        stage.Children.Add(field);
        SetupInspection();
        format = Ink.Key("", Ui.T("Вид, камера и качество изображения"), () => TogglePage("view",ViewOptions));
        route = Ink.Key(Ui.T("Маршрут"), Ui.T("Редактировать или воспроизвести маршрут"), () => { if (routeCancel != null) CancelRoute(); else if (routeEdit) ToggleRoute(); else TogglePage("routepage",RouteMenu); });
        BenchGlyph.On(route, "route", Ui.T("Маршрут"));
        tools.Margin = new Thickness(25, 12, 0, 0);
        tools.HorizontalAlignment = HorizontalAlignment.Left;
        tools.VerticalAlignment = VerticalAlignment.Top;
        tools.Children.Add(format);
        tools.Children.Add(route);
        SetupCooling();
        stage.Children.Add(tools);
        stage.Children.Add(floating);
        floating.Children.Add(Lens);
        Lens.RenderTransform = lensPosition;
        stage.Children.Add(sheet);
        Lens.Commit += () => Session.Checkpoint();
        Lens.Change += QueuePreviewChange;
        Lens.Close += () => CloseLens();
        Lens.MoveBy += delta =>
        {
            lensPos += new Vector(delta.X, delta.Y);
            PositionLens();
        };
        Lens.OpenPhoto += ChooseImage;
        Lens.CopyColor += CopyZoneColor;
        Lens.PasteColor += PasteZoneColor;
        Lens.SceneColors=()=>Session.Profile.Lights.Where(l=>l.Value.Mode!="Off"&&l.Value.Mode!="Picture")
            .Select(l=>l.Value.Rgb).Distinct().Take(4).ToArray();
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var strip = new DockPanel
        {
            LastChildFill = true,
            Margin = new Thickness(12, 4, 12, 2)
        };
        var stripTitle = Ink.Key(Ui.T("Сцены"), Ui.T("Монтажная лента · создать, назвать или экспортировать сцену"), () => TogglePage("scenes",ScenesMenu));
        scenesKey = stripTitle;
        BenchGlyph.On(stripTitle, "scene", Ui.T("Сцены"));
        stripTitle.FontFamily = new FontFamily("Consolas");
        stripTitle.Foreground = Ink.Soft;
        stripTitle.Margin = new Thickness(0, 0, 7, 0);
        DockPanel.SetDock(stripTitle, Dock.Left);
        strip.Children.Add(stripTitle);
        moreSend = Tool("down", "", Ui.T("Варианты передачи"), () => TogglePage("send",SendMenu));
        moreSend.VerticalAlignment = VerticalAlignment.Center;
        moreSend.Padding = new Thickness(4,0,4,0);
        moreSend.Background = Ink.B("#2D2D28"); moreSend.BorderBrush = Ink.Mark;
        DockPanel.SetDock(moreSend, Dock.Right); strip.Children.Add(moreSend);
        transfer = Ink.Key(Ui.T("Передать"), Ui.T("Передать изменения на устройства"), () => Transmit("apply_state"));
        transfer.Background = Ink.B("#36362E");
        transfer.BorderBrush = Ink.Mark;
        transfer.VerticalAlignment = VerticalAlignment.Center;
        transfer.Padding = new Thickness(12, 7, 12, 7);
        transfer.Margin = new Thickness(9, 0, 0, 0);
        DockPanel.SetDock(transfer, Dock.Right);
        strip.Children.Add(transfer);
        filmScroll.Content = film;
        filmScroll.ScrollChanged += (s, e) =>
        {
            if (e.ViewportWidthChange != 0) SizeFilm();
            if (e.ViewportWidthChange != 0 || e.ExtentWidthChange != 0) RevealFilmSelection();
        };
        filmScroll.PreviewMouseWheel += (s, e) =>
        {
            filmScroll.ScrollToHorizontalOffset(filmScroll.HorizontalOffset - e.Delta * .7);
            e.Handled = true;
        };
        strip.Children.Add(filmScroll);
        filmRail = new Border { Child = strip, BorderBrush = Ink.Line, BorderThickness = new Thickness(0, 1, 0, 0) };
        Grid.SetColumnSpan(filmRail,2);
        footer.Children.Add(filmRail);
        var lower = new DockPanel
        {
            Margin = new Thickness(15, 0, 13, 2)
        };
        var devices = Ink.Key(Ui.T("Устройства"), Ui.T("Список устройств и состояние передачи"), () => TogglePage("diagnostics",Diagnostics));
        devicesKey = devices;
        statusBar = lower;
        BenchGlyph.On(devices, "devices", Ui.T("Устройства"));
        devices.Foreground = Ink.Soft;
        devices.FontSize = 11;
        devices.Padding = new Thickness(5, 0, 5, 0);
        DockPanel.SetDock(devices, Dock.Right);
        lower.Children.Add(devices);
        redoKey = Ink.Key("", Ui.T("Повторить изменение · Ctrl+Y"), () => Undo(true));
        undoKey = Ink.Key("", Ui.T("Отменить изменение · Ctrl+Z"), () => Undo(false));
        BenchGlyph.On(redoKey, "redo"); BenchGlyph.On(undoKey, "undo");
        foreach (var control in new[] { redoKey, undoKey })
        {
            control.Padding = new Thickness(4, 0, 4, 0);
            DockPanel.SetDock(control, Dock.Right);
            lower.Children.Add(control);
        }
        activity = Ink.Key("", Ui.T("Состояние передачи · открыть устройства"), Diagnostics);
        activity.Padding = new Thickness(4,0,4,0);
        BenchGlyph.On(activity, "ready");
        DockPanel.SetDock(activity, Dock.Left);
        lower.Children.Add(activity);
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        lower.Children.Add(status);
        Grid.SetRow(lower, 1);
        Grid.SetColumnSpan(lower, 2);
        footer.Children.Add(lower);
        storage.Interval = TimeSpan.FromMilliseconds(600);
        storage.Tick += (s, e) =>
        {
            storage.Stop();
            SaveLocal();
        };
        filmTime.Interval = TimeSpan.FromMilliseconds(135);
        filmTime.Tick += (s, e) =>
        {
            fx += .36;
            foreach (var f in frames.Where(LiveFrame))
            {
                f.Phase = fx;
                f.InvalidateVisual();
            }
        };
        healthTime.Interval = TimeSpan.FromSeconds(7);
        healthTime.Tick += async (s, e) =>
        {
            if (checking || tx || loading || Hub == null)
                return;
            checking = true;
            var owner = Hub;
            try
            {
                var changes = await Session.CheckEffects(owner);
                if (owner == Hub && !closed && changes.Count != 0)
                {
                    foreach (var c in changes)
                        Record(c);
                    Message(String.Join(" / ", changes), true);
                    Refresh(true);
                }
            }
            catch (Exception ex)
            {
                if (owner == Hub && !closed)
                    Message(ex.GetBaseException().Message, true);
            }
            finally
            {
                checking = false;
            }
        };
        planTime.Tick += (s, e) =>
        {
            if (plan != null)
            {
                plan.Phase += planTime.Interval.TotalSeconds;
                plan.InvalidateVisual();
            }
        };
        stage.SizeChanged += (s, e) => LayoutStage();
        viewHost.PreviewMouseDown += (s,e) => { if(sheetKind!=null) CloseSheet(); };
        SizeChanged += (s, e) => LayoutStage();
        StateChanged += (s, e) => Animation();
        IsVisibleChanged += (s, e) => Animation();
        PreviewKeyDown += Shortcut;
        SourceInitialized += (s, e) =>
        {
            try
            {
                int on = 1;
                memory.OwnerWindow = new WindowInteropHelper(this).Handle;
                DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, 4);
            }
            catch (DllNotFoundException)
            {
            }
        };
        RenderCapability.TierChanged += GraphicsTierChanged;
        Dispatcher.UnhandledException += GraphicsFailure;
        Closed += (s, e) =>
        {
            closed = true;
            ResetCooling();
            memory.Dispose();
            generation++;
            RenderCapability.TierChanged -= GraphicsTierChanged;
            Dispatcher.UnhandledException -= GraphicsFailure;
            CancelRoute();
            healthTime.Stop();
            planTime.Stop();
            storage.Stop();
            filmTime.Stop();
            if (rig != null)
                rig.Activate(false, false);
            SaveLocal();
            if (Hub != null)
                Hub.Dispose();
        };
        Session.Transferring += receipt =>
        {
            if (closed) return;
            if (!Dispatcher.CheckAccess() || sheetKind == "diagnostics") UpdateDeviceStatus(receipt.DeviceKey);
        };
        Session.Open(new BenchProfile { Name = StudioScene.PresetNames[3], StockName = StudioScene.PresetNames[3] }, false);
        MakeView();
        if (!proof)
            Loaded += (s, e) =>
            {
                if (!ready && !loading)
                    Connect(startInSimulator);
            };
        Message(Ui.T("Поиск устройств…"));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    private static bool Dynamic(string m)
    {
        return m == "Breath" || m == "Flash" || m == "Rainbow" || m == "Chase";
    }

    private async void Connect(bool sim)
    {
        if (tx)
            return;
        SaveLocal();
        CancelRoute();
        CloseSheet();
        ResetCooling();
        int ticket = ++generation;
        loading = true;
        ready = false;
        simulation = sim;
        if (Hub != null)
            Hub.Dispose();
        var hub = new AdapterHub();
        Hub = hub;
        if (sim)
            hub.Add(new Simulator());
        else
        {
            hub.Add(new ProcessBench("native", LocalState.Executable, true, memory));
            hub.Add(new WindowsBench());
            if (openRgb)
                hub.Add(new OpenRgbAdapter());
            foreach (var item in plugins)
                hub.Add(new ProcessBench(item.Key, item.Value));
        }

        CloseLens();
        Message(sim ? Ui.T("Открываю симулятор…") : Ui.T("Опрос подключённых контроллеров…"));
        transfer.IsEnabled = kill.IsEnabled = false;
        try
        {
            var found = await hub.Scan();
            if (closed || ticket != generation)
                return;
            Initialize(found, sim, true);
        }
        catch (Exception e)
        {
            if (ticket == generation && !closed)
            {
                Message(e.GetBaseException().Message, true);
                loading = false;
            }
        }
    }

    internal void Initialize(List<BenchDevice> found, bool sim, bool readDisk = false)
    {
        viewingSent=false;
        simulation = sim;
        loading = false;
        ready = true;
        SetBenchTitle();
        Session.Inventory(found);
        removedScene=null;
        reels.Clear();
        for (int n = 0; n < 4; n++)
            reels.Add(Session.Preset(n));
        filmIndex = 3;
        BenchProfile open = reels[3];
        if (readDisk && !proof)
            try
            {
                if (File.Exists(FilmPath) && new FileInfo(FilmPath).Length <= 24 * 1024 * 1024)
                {
                    var stored = BenchJson.Read<List<BenchProfile>>(File.ReadAllBytes(FilmPath));
                    if (stored.Count > 0 && stored.Count <= 24)
                    {
                        for(int i = 0; i < stored.Count; i++)
                        {
                            stored[i].Validate();
                            if (i < StudioScene.PresetNames.Length && stored[i].StockName == null && stored[i].Name == StudioScene.PresetNames[i])
                                stored[i].StockName = stored[i].Name;
                        }
                        reels.Clear();
                        reels.AddRange(stored);
                    }
                }

                if (File.Exists(ScenePath))
                {
                    open = BenchProfile.Load(ScenePath);
                    filmIndex = reels.FindIndex(p => p.Name == open.Name);
                    if (filmIndex >= 0 && reels[filmIndex].StockName == open.Name) open.StockName = open.Name;
                    if (filmIndex < 0)
                    {
                        reels.Add(open);
                        filmIndex = reels.Count - 1;
                    }
                }
                else
                {
                    filmIndex = Math.Min(3, reels.Count - 1);
                    open = reels[filmIndex];
                }
            }
            catch (Exception e)
            {
                Record(Ui.T("Локальная сцена · ") + e.Message);
                filmIndex = Math.Min(3, reels.Count - 1);
                open = reels[filmIndex];
            }

        Session.UseKnownBindings(open, bindings);
        Session.Open(open, false);
        Selected = Session.Profile.Lights.FirstOrDefault() == null ? null : Session.Profile.Lights[0].Key;
        RebuildFilm();
        Refresh(false);
        ShowInventoryStatus();
        if (Session.Issues().Count > 0)
            Mapping();
    }

    private void ShowInventoryStatus()
    {
        int count = Session.Devices.Count(d => d.Ready);
        Message((simulation ? Ui.T("Симулятор") : Ui.T("Оборудование")) + " · " + (count == 0 ? Ui.T("нет доступных устройств. Симулятор в настройках.") : count + " " + Plural(count)) + Ui.T("   /   Предпросмотр"));
    }

    private static string Plural(int n)
    {
        if (Ui.English) return n == 1 ? "device" : "devices";
        return n % 10 == 1 && n % 100 != 11 ? Ui.T("устройство") : n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14) ? Ui.T("устройства") : Ui.T("устройств");
    }

    private void SaveLocal()
    {
        if (proof || !dirty || !ready)
            return;
        try
        {
            Session.Profile.Save(ScenePath);
            if (filmIndex >= 0 && filmIndex < reels.Count)
                reels[filmIndex] = Session.Profile.Copy();
            BenchJson.WriteFile(FilmPath, reels);
            dirty = false;
        }
        catch (Exception e)
        {
            Message(Ui.T("Не удалось сохранить локальную сцену · ") + e.Message, true);
        }
    }

    private void QueuePreviewChange()
    {
        dirty = true;
        if (previewQueued) return;
        previewQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            previewQueued = false;
            if (!closed && ready) Edited(false);
        }));
    }

    private void Edited(bool refreshLens = true)
    {
        dirty = true;
        if (!proof)
        {
            storage.Stop();
            storage.Start();
        }

        Refresh(refreshLens);
        Message(Ui.T("Предпросмотр"), false, "draft", simulation ? Ui.T("Изменения видны в симуляторе") : Ui.T("Изменения готовы к передаче на оборудование"));
    }

    private void Record(string text)
    {
        Record(() => Ui.Diagnostic(text));
    }

    private void Record(Func<string> entry)
    {
        if (log.Count == 80)
            log.RemoveAt(0);
        log.Add(entry);
    }

    private void Message(string message, bool error = false, string icon = "ready", string tip = null, bool record = true)
    {
        lastTransfer = null;
        status.Text = message;
        status.Foreground = error ? Ink.Error : Ink.Soft;
        status.ToolTip = tip ?? message;
        var shape = error && icon == "ready" ? "error" : icon;
        feedbackShape = shape;
        BenchGlyph.On(activity, shape, "", StatusInk(shape));
        BenchGlyph.Describe(activity, (tip ?? message) + Ui.T(" · Открыть устройства"));
        if (error && record)
            Record(message);
    }

    private void Refresh(bool updateLens)
    {
        if (Session.Profile == null)
            return;
        name.Text = Session.Profile.DisplayName + (simulation ? Ui.T("   /   Симулятор") : "");
        var displayed=DisplayedProfile();
        field.Profile = displayed;
        field.Selected = Selected;
        field.Flat = flat;
        var selected = displayed.Get(Selected);
        RigZone z = RigZone.Gpu;
        bool sample = !fanWorkspace && selected != null && !BenchNames.Role(selected.Role, out z);
        if (sample)
            z = RigZone.Header1;
        if (rig != null)
            try
            {
                PreparePreview(displayed);
                rig.Update(Session.View(fanWorkspace?null:Selected,displayed), z, sample ? new ExternalDevice { Name = selected.DisplayLabel } : null);
            }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                Fallback(ex.Message);
            }

        if (plan != null)
        {
            plan.Profile = displayed;
            plan.Selected = fanWorkspace?null:Selected;
            plan.InvalidateVisual();
        }

        if (updateLens && lensOpen && selected != null)
            Lens.Set(selected, Session.Resolve(selected));
        if (selected == null && lensOpen)
            CloseLens();
        if (filmIndex >= 0 && filmIndex < frames.Count)
        {
            frames[filmIndex].Profile = Session.Profile;
            frames[filmIndex].InvalidateVisual();
        }

        field.InvalidateVisual();
        PositionLens();
        moreSend.IsEnabled = ready && !tx;
        transfer.IsEnabled = ready && !tx && !viewingSent && Session.Profile.Lights.Any(l => Session.Resolve(l) != null);
        kill.IsEnabled = ready && Session.Endpoints.Values.Any(e => e.Device.Ready);
        undoKey.IsEnabled = Session.CanUndo;
        redoKey.IsEnabled = Session.CanRedo;
        redoKey.Visibility = compactFooter && !Session.CanRedo ? Visibility.Collapsed : Visibility.Visible;
        RouteCaption();
        Animation();
    }

    private void MakeView()
    {
        if (rig != null)
        {
            rig.Activate(false, false);
            savedCamera = rig.Pose;
        }
        viewHost.Children.Clear();
        rig = null;
        plan = null;
        if (!flat)
        {
            try
            {
                rig = new RigView(EffectiveQuality)
                {
                    ShowTag = false
                };
                if(savedCamera.HasValue) rig.RestorePose(savedCamera.Value);
                if(expanded) rig.Separate(true);
                field.Azimuth = rig.Pose.Yaw;
                rig.Pick += Pick;
                rig.FanPicked += ModelFan;
                rig.FanHover += fan =>
                {
                    FanHoverCaption(fan);
                };
                rig.Hover += Hover;
                rig.AngleChanged += a => field.Azimuth = a;
                rig.Projected += () =>
                {
                    if(lensOpen)PositionLens();
                    field.InvalidateVisual();
                };
                rig.PreviewCapabilities = role => previewModes[(int)role];
                rig.PixelPreview = (role, i, c) => previewPixels[(int)role, i] ?? c;
                viewport = rig;
                field.Project = rig.Project;
                field.VisiblePart=rig.IsPartVisible;
            }
            catch (Exception e)
            {
                flat = true;
                rig = null;
                Record(Ui.T("3D недоступно · ") + e.Message);
            }
        }

        if (flat)
        {
            plan = new Schematic();
            plan.Pick += Pick;
            plan.Hover += Hover;
            viewport = plan;
            field.Project = plan.Project;
            field.VisiblePart=null;
        }

        viewHost.Children.Add(viewport);
        BenchGlyph.On(format, flat ? "flat" : "cube", flat ? "2D" : "3D");
        CoolingCaption();
        UpdateModelFans();
        Refresh(false);
    }

    private void PreparePreview(BenchProfile profile)
    {
        Array.Clear(previewModes, 0, previewModes.Length);
        Array.Clear(previewPixels, 0, previewPixels.Length);
        foreach (var l in profile.Lights.OrderBy(l => l.Key == Selected ? 1 : 0))
        {
            RigZone role;
            if (!BenchNames.Role(l.Role, out role))
            {
                if (l.Key != Selected)
                    continue;
                role = RigZone.Header1;
            }

            var e = Session.Resolve(l);
            var z = e == null ? l.Capabilities : e.Zone;
            if (z == null)
                continue;
            previewModes[(int)role] = z.Mode(l.Value.Mode);
            for (int i = 0; i < 4; i++)
                previewPixels[(int)role, i] = null;
            if (!z.Individual || l.Value.Mode!="Solid" || l.Value.Pixels == null)
                continue;
            var colors=BenchColors.Sections(l.Value,z.LedCount,4);
            for(int i=0;i<colors.Length;i++)
            {
                int rgb=colors[i];
                previewPixels[(int)role,i]=Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);
            }
        }
    }

    internal void SwitchView(bool two)
    {
        flat = two;
        if (!proof)
            LocalState.WriteInt("BenchFlat", flat ? 1 : 0);
        MakeView();
        Message(flat ? Ui.T("Схема · те же зоны и параметры") : Ui.T("Объёмный стенд · мышь вращает, колесо приближает"));
    }

    internal void Fallback(string reason)
    {
        flat = true;
        MakeView();
        Message(Ui.T("3D недоступно · открыта 2D-схема. ") + reason, true);
    }

    private void GraphicsTierChanged(object sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (closed || flat)
                return;
            if ((RenderCapability.Tier >> 16) == 0)
                Fallback(Ui.T("Аппаратное ускорение недоступно."));
            else if (quality < 0)
                MakeView();
        }));
    }

    private void GraphicsFailure(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var fault = e.Exception.GetBaseException() as COMException;
        if (closed || flat || fault == null)
            return;
        uint hr = unchecked((uint)fault.ErrorCode);
        if (hr != 0x887A0005 && hr != 0x887A0006 && hr != 0x887A0007 && hr != 0x88760868 && hr != 0x88980406)
            return;
        e.Handled = true;
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        Fallback(Ui.T("Графический драйвер сообщил об отключении."));
    }

    internal void Select(string key)
    {
        var l = Session.Profile.Get(key);
        if (l == null)
            return;
        fanWorkspace=false;
        viewingSent=false;
        Selected = key;
        lensOpen = true;
        Lens.Visibility = sheetKind == null ? Visibility.Visible : Visibility.Collapsed;
        Lens.Set(l, Session.Resolve(l), true);
        Refresh(false);
        PositionLens();
        if (IsVisible && !reduce && SystemParameters.ClientAreaAnimation)
        {
            Lens.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(.55, 1, TimeSpan.FromMilliseconds(140)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
        }
    }

    private void Hover(RigZone? z)
    {
        if (field.Hovered == z)
            return;
        field.Hovered = z;
        field.HoverLabel = null;
        if (z.HasValue)
        {
            var l = Session.Profile.Lights.FirstOrDefault(x => x.Role == z.Value.ToString());
            field.HoverLabel = l == null ? Ui.T(Rig.Names[(int)z.Value]) + Ui.T(" · без привязки") : l.DisplayLabel;
        }

        field.InvalidateVisual();
    }

    internal void Pick(RigZone zone)
    {
        var matches = Session.Profile.Lights.Where(x => x.Role == zone.ToString()).ToList();
        if (matches.Count == 0)
        {
            Message(Ui.T(Rig.Names[(int)zone]) + Ui.T(" · выбери привязку в меню устройств."));
            return;
        }

        var l = matches.FirstOrDefault(x => x.Key == Selected) ?? matches[0];
        if (routeEdit)
        {
            RoutePoint(l);
            return;
        }

        Select(l.Key);
    }

    private void CloseLens()
    {
        lensOpen = false;
        Lens.Visibility = Visibility.Collapsed;
        field.LensOpen = false;
        PositionTools();
        RefreshSensorDock();
        field.InvalidateVisual();
    }

    private void PositionLens()
    {
        if (!lensOpen || sheetKind != null || opening || stage.ActualWidth < 1)
            return;
        opening = true;
        try
        {
            double w = stage.ActualWidth, h = stage.ActualHeight;
            Lens.Width = Math.Min(w - 12, Math.Min(239, Math.Max(178, w * .46)));
            double lw=Lens.Width;
            var l = Session.Profile.Get(Selected);
            RigZone z = RigZone.Gpu;
            bool located = l != null && field.Project != null && BenchNames.Role(l.Role, out z);
            bool visible=located && (rig==null || rig.IsPartVisible(z));
            var p = located ? field.Project(z) : new Point(w * .5, h * .5);
            bool follows=!Lens.Pinned && (visible || !located);
            double x=lensPos.X;
            if (follows)
            {
                Rect body = located && rig != null ? rig.BoundsOf(z) : Rect.Empty;
                double clearance = w > 860 ? Math.Max(60, w * .10) : 24;
                double left = (body.IsEmpty ? p.X : body.Left) - lw - clearance, right = (body.IsEmpty ? p.X : body.Right) + clearance;
                bool rightFits = right + lw <= w - 7, leftFits = left >= 7;
                x = rightFits && (!leftFits || p.X >= w * .5) ? right : leftFits ? left : rightFits ? right : (p.X < w * .5 ? w - lw - 7 : 7);
                if (!rightFits && !leftFits)
                {
                    double roomR = w - p.X - lw, roomL = p.X - lw;
                    x = roomR >= roomL ? w - lw - 7 : 7;
                }
            }
            x=Ink.Fit(x,6,w-lw-6);
            double leftInset=w<550?15:25;
            bool beside=x>=leftInset+tools.ActualWidth+6 || ToolsFitRight(w,x+lw);
            double toolTop=root.ActualHeight<435?3:12;
            double minTop=beside?6:Math.Max(6,Math.Min(h-68,toolTop+tools.ActualHeight+6));
            Lens.MaxHeight=Math.Max(62,h-minTop-6);
            Lens.SetCompact(Lens.MaxHeight<250,Lens.MaxHeight<180 && lw>=210);
            if(!Lens.IsMeasureValid || Lens.DesiredSize.Height<=0)
                Lens.Measure(new Size(lw,Lens.MaxHeight));
            double lh=Lens.DesiredSize.Height;
            lensPos=new Point(x,Ink.Fit(follows?p.Y-lh*.4:lensPos.Y,minTop,h-lh-6));
            lensPosition.X = Math.Round(lensPos.X);
            lensPosition.Y = Math.Round(lensPos.Y);
            PositionTools();
            field.LensOpen = visible;
            field.Callout = new Point(p.X < lensPos.X + lw / 2 ? lensPos.X : lensPos.X + lw, Ink.Fit(p.Y, lensPos.Y + 12, lensPos.Y + Math.Max(15, lh - 12)));
            field.InvalidateVisual();
        }
        finally
        {
            opening = false;
        }
    }

    private void PositionTools()
    {
        double w=root.ActualWidth;
        bool right=lensOpen && sheetKind==null && lensPos.X+Lens.Width/2<w/2 && ToolsFitRight(w,lensPos.X+Lens.Width);
        tools.HorizontalAlignment=right?HorizontalAlignment.Right:HorizontalAlignment.Left;
        tools.Margin=right?new Thickness(0,4,13,0):new Thickness(w<550?15:25,root.ActualHeight<435?3:12,0,0);
    }

    private bool ToolsFitRight(double width,double lensRight)
    {
        return width-lensRight>=tools.ActualWidth+19;
    }

    private void LayoutStage()
    {
        double w = root.ActualWidth, h = root.ActualHeight;
        if (w <= 1 || h <= 1)
            return;
        Ink.PixelsPerDip = VisualTreeHelper.GetDpi(root).PixelsPerDip;
        mark.Visibility = w < 478 ? Visibility.Collapsed : Visibility.Visible;
        name.Visibility = w < 610 ? Visibility.Collapsed : Visibility.Visible;
        bool compact = h < 435 && w >= 450;
        if(compactTools!=(w<560))
        {
            compactTools=w<560;
            RouteCaption();
            CoolingCaption();
        }
        if (compactFooter != compact)
        {
            compactFooter = compact;
            Grid.SetColumnSpan(filmRail, compact ? 1 : 2);
            Grid.SetRow(statusBar, compact ? 0 : 1);
            Grid.SetColumn(statusBar, compact ? 1 : 0);
            Grid.SetColumnSpan(statusBar, compact ? 1 : 2);
            statusBar.LastChildFill = !compact;
            statusBar.Margin = compact ? new Thickness(0,1,6,0) : new Thickness(15,0,13,2);
            status.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            redoKey.Visibility = compact && !Session.CanRedo ? Visibility.Collapsed : Visibility.Visible;
            BenchGlyph.On(scenesKey, "scene", compact ? "" : Ui.T("Сцены"));
            BenchGlyph.On(devicesKey, "devices", compact ? "" : Ui.T("Устройства"));
        }
        BenchGlyph.On(command, "menu", w < 420 ? Ui.T("Меню") : Ui.T("Меню · Пробел"));
        BenchGlyph.On(kill, "power", Ui.T("Погасить"));
        BenchGlyph.On(transfer, "send", Ui.T("Передать"));
        PositionTools();
        bool room = w >= 620 && stage.ActualHeight >= 330;
        sheet.Padding = stage.ActualHeight < 220 ? new Thickness(12,4,12,4) : new Thickness(12);
        if(sheetKind=="commands")
        {
            bool wideMenu=stage.ActualHeight<260 && w>=435;
            sheet.Width=wideMenu ? 445 : 370;
            if(menuHomeGrid!=null) menuHomeGrid.Columns=wideMenu ? 2 : 1;
        }
        bool coolingPage=sheetKind=="cooling"||sheetKind=="fan"||sheetKind=="fan-curve"||sheetKind=="fan-map"||sheetKind=="fan-source"||sheetKind=="fan-speed"||
            sheetKind=="fan-layout"||sheetKind=="cooling-modes"||sheetKind=="sensor"||sheetKind=="picture";
        bool topRight = room && (sheetKind == "commands" || coolingPage), bottomRight = room && sheetKind == "send";
        bool stageTools = room && (sheetKind == "view" || sheetKind == "routepage" || sheetKind=="angles");
        sheet.HorizontalAlignment = topRight || bottomRight ? HorizontalAlignment.Right : stageTools ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        sheet.VerticalAlignment = topRight || stageTools ? VerticalAlignment.Top : bottomRight ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        sheet.Margin = topRight ? new Thickness(0,coolingPage?54:8,13,0) : bottomRight ? new Thickness(0,0,13,8) : stageTools ? new Thickness(18,55,0,0) : new Thickness(0);
        sheet.MaxWidth = Math.Max(100, stage.ActualWidth - 12 - sheet.Margin.Left - sheet.Margin.Right);
        sheet.MaxHeight = Math.Max(75, stage.ActualHeight - 8 - sheet.Margin.Top - sheet.Margin.Bottom);
        if(sheetKind=="fan-curve"&&fanCurvePanel!=null)fanCurvePanel.SetCompact(stage.ActualHeight<265);
        if(sheetKind=="sensor"&&sensorTrace!=null)sensorTrace.Height=stage.ActualHeight<245?48:73;
        SizeFilm();

        PositionLens();
        RefreshSensorDock();
        field.InvalidateVisual();
    }

    private void Animation()
    {
        bool active = IsVisible && WindowState != WindowState.Minimized && sheetKind == null && !closed;
        if (rig != null)
            rig.Activate(active || IsVisible && WindowState!=WindowState.Minimized && (sheetKind=="cooling" || sheetKind=="fan" || sheetKind=="fan-curve" || sheetKind=="fan-speed" ||
                sheetKind=="fan-layout" || sheetKind=="cooling-modes") && !closed, !reduce);
        CoolingCaption();
        CoolingAnimation();
        if (active && !reduce && frames.Any(LiveFrame))
            filmTime.Start();
        else
            filmTime.Stop();
        if (active && ready && Hub != null && Session.ActiveEffects().Count > 0)
            healthTime.Start();
        else
            healthTime.Stop();
        if (active && plan != null && !reduce && Session.Profile.Lights.Any(l => Dynamic(l.Value.Mode)))
        {
            planTime.Interval = TimeSpan.FromMilliseconds(EffectiveQuality == 0 ? 120 : 65);
            planTime.Start();
        }
        else
            planTime.Stop();
    }

    private bool LiveFrame(FilmFrame f)
    {
        return (f.Selected || f.Hovering) && f.Profile.Lights.Any(l => Dynamic(l.Value.Mode));
    }

    private void SizeFilm()
    {
        double width = root.ActualWidth < 700 ? 93 : 126;
        double available = filmScroll.ViewportWidth;
        const double spacing = 8; // Button padding and trailing margin.
        if (available >= 72 && frames.Count * (width + spacing) > available)
        {
            int slots = Math.Max(1, (int)Math.Min(Math.Floor(available/72), Math.Ceiling(available/(width+spacing))));
            width = Math.Min(width, Math.Floor(available/slots) - spacing);
        }
        foreach (var frame in frames)
        {
            frame.Width = width;
            frame.Height = root.ActualHeight < 465 ? 29 : 42;
        }
    }

    private void RevealFilmSelection()
    {
        if (filmIndex >= 0 && filmIndex < film.Children.Count && filmScroll.ViewportWidth > 0)
            ((Button)film.Children[filmIndex]).BringIntoView();
    }

    private void RebuildFilm()
    {
        film.Children.Clear();
        frames.Clear();
        for (int i = 0; i < reels.Count; i++)
        {
            int idx = i;
            var p = i == filmIndex ? Session.Profile : reels[i];
            var frame = new FilmFrame
            {
                Profile = p,
                Selected = i == filmIndex
            };
            frames.Add(frame);
            var column = new StackPanel();
            column.SetBinding(FrameworkElement.WidthProperty, new System.Windows.Data.Binding("Width") { Source = frame });
            column.Children.Add(frame);
            var caption = Ink.Label(p.DisplayName, 11, i == filmIndex ? Ink.Paper : Ink.Soft);
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            caption.Margin = new Thickness(3, 1, 0, 0);
            column.Children.Add(caption);
            var b = Ink.Key("", p.DisplayName + Ui.T(" · открыть сцену в предпросмотре"), () => ChooseScene(idx));
            b.Content = column;
            if (frame.Selected) b.Loaded += (s, e) => RevealFilmSelection();
            b.Padding = new Thickness(2, 1, 2, 1);
            b.Margin = new Thickness(0, 0, 4, 0);
            b.MouseEnter += (s, e) =>
            {
                frame.Hovering = true;
                Animation();
            };
            b.MouseLeave += (s, e) =>
            {
                frame.Hovering = false;
                Animation();
            };
            film.Children.Add(b);
        }

        LayoutStage();
    }

    internal void ChooseScene(int index)
    {
        CloseSheet();
        if (index < 0 || index >= reels.Count || index == filmIndex)
            return;
        viewingSent=false;
        CancelRoute();
        reels[filmIndex] = Session.Profile.Copy();
        filmIndex = index;
        Session.Open(reels[index]);
        CloseLens();
        RebuildFilm();
        Edited();
        if (Session.Issues().Count > 0)
            Mapping();
    }

    private void Undo(bool forward)
    {
        if (Session.Travel(forward))
        {
            viewingSent=false;
            int i = reels.FindIndex(p => p.Name == Session.Profile.Name);
            if (i >= 0)
                filmIndex = i;
            RebuildFilm();
            Edited();
            Message(forward ? Ui.T("Изменение повторено") : Ui.T("Изменение отменено"));
        }
    }

    private void ToggleRoute()
    {
        routeEdit = !routeEdit;
        RouteCaption();
        CloseLens();
        Message(routeEdit ? Ui.T("Выбирай детали по порядку. Повторный щелчок убирает точку.") : Ui.T("Маршрут сохранён в сцене"));
    }

    private void RoutePoint(BenchLink l)
    {
        Session.Checkpoint();
        if (!Session.Profile.Route.Remove(l.Key))
            Session.Profile.Route.Add(l.Key);
        Edited(false);
        Message(Ui.T("Маршрут · ") + Session.Profile.Route.Count + Ui.T(" · выбери следующую деталь"));
    }

    private void CancelRoute()
    {
        if (routeCancel != null)
            routeCancel.Cancel();
    }

    private async void PlayRoute()
    {
        if (tx || loading)
            return;
        if (Session.Issues().Count > 0)
        {
            Mapping();
            return;
        }

        if (Session.Profile.Route.Count == 0)
        {
            ToggleRoute();
            return;
        }

        var c = new CancellationTokenSource();
        routeCancel = c;
        tx = true;
        Refresh(false);
        try
        {
            foreach (var key in Session.Profile.Route.ToArray())
            {
                c.Token.ThrowIfCancellationRequested();
                var l = Session.Profile.Get(key);
                if (l == null)
                    continue;
                Select(key);
                var result = await Session.SendReport(Hub, "apply_state", new[] { l }, false, c.Token, true, true);
                foreach (var n in result)
                    Record(n.Describe);
                Message(l.DisplayLabel, !result.All(n => n.Ok), StatusShape(result[0].State), result[0].Describe());
                await Task.Delay(reduce ? 180 : 450, c.Token);
            }
        }
        catch (OperationCanceledException)
        {
            Message(Ui.T("Маршрут остановлен"));
        }
        catch (Exception e)
        {
            Message(e.Message, true);
        }
        finally
        {
            routeCancel = null;
            c.Dispose();
            tx = false;
            if (!closed)
            {
                Refresh(false);
                if (pendingOff)
                {
                    pendingOff = false;
                    Transmit("stop");
                }
            }
        }
    }

    private async void Transmit(string op, bool one = false, bool force = false)
    {
        if (tx)
        {
            if (op == "stop")
            {
                pendingOff = true;
                CancelRoute();
                Message(Ui.T("Выключение следует за текущей командой."));
            }

            return;
        }

        if (loading || Hub == null)
            return;
        if (op != "stop" && Session.Issues().Any(i => !one || i.Source == Selected))
        {
            Mapping();
            return;
        }

        CloseSheet();
        viewingSent=false;
        tx = true;
        Refresh(false);
        Message(op == "stop" ? Ui.T("Выключение…") : Ui.T("Передача…"), false, "pending");
        try
        {
            var selected = op == "stop" ? Session.Endpoints.Values.Where(e => e.Device.Ready).Select(BenchSession.Link).ToList() : Session.Profile.Lights.Where(l => !one || l.Key == Selected).ToList();
            var notes = await Session.SendReport(Hub, op, selected, persist, default(CancellationToken), one, force);
            if (closed) return;
            if (op == "stop")
                foreach (var d in Session.Devices.Where(d => !d.Ready && !notes.Any(n => n.DeviceKey == d.Key)))
                    notes.Add(new TransferReceipt { DeviceKey = d.Key, Device = d, State = d.Health, Detail = d.Detail });
            foreach (var n in notes) Record(n.Describe);
            ShowTransferResult(notes);
        }
        catch (Exception e)
        {
            Message(e.GetBaseException().Message, true);
        }
        finally
        {
            tx = false;
            if (!closed)
            {
                Refresh(false);
                if (pendingOff)
                {
                    pendingOff = false;
                    if (op != "stop")
                        Transmit("stop");
                }
            }
        }
    }

    private void ShowTransferResult(List<TransferReceipt> notes)
    {
        var failed = notes.Where(n => !n.Ok).ToArray();
        if (failed.Length > 0)
        {
            string reason = failed[0].State == "locked" ? Ui.T("Нужен доступ к памяти") : failed.Length == 1 ? BenchNames.State(failed[0].State) : Ui.T("Требуют внимания");
            Message(reason + (notes.Count > 1 ? "  ·  " + failed.Length + Ui.T(" из ") + notes.Count : ""), true,
                StatusShape(failed[0].State), String.Join(Environment.NewLine, failed.Select(n => n.Describe())), false);
        }
        else
        {
            var sent = notes.Where(n => n.State == "sent").ToArray();
            int zones = sent.Sum(n => n.Zones);
            Message(zones == 0 ? Ui.T("Без изменений") : sent.Length + " " + Plural(sent.Length),
                false, zones == 0 ? "same" : "sent", zones == 0 ? Ui.T("Повторная отправка не понадобилась") : Ui.T("Команда принята. Зон: ") + zones);
        }
        lastTransfer = notes;
    }

    private async void ChooseImage()
    {
        var f = new OpenFileDialog
        {
            Filter = Ui.T("Изображения|*.jpg;*.jpeg;*.png;*.bmp"),
            Title = Ui.T("Изображение на экран")
        };
        if (f.ShowDialog(this) != true)
            return;
        var profile=Session.Profile;
        string position=Selected;
        try
        {
            var options=await Task.Run(()=>P22Picture.Frames(f.FileName));
            if(closed || !ReferenceEquals(profile,Session.Profile) || Selected!=position)return;
            PictureFit(options);
        }
        catch (Exception ex)
        {
            if(!closed)Message(ex.GetBaseException().Message, true);
        }
    }

}
