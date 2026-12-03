// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

internal sealed partial class BenchWindow
{
    private StackPanel rows;
    private DockPanel panel;
    private ScrollViewer page;
    private TextBox search;
    private readonly List<Button> choices = new List<Button>();
    private int choice;
    private void Shortcut(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        bool entry = e.OriginalSource is TextBox || Keyboard.FocusedElement is TextBox;
        if (e.Key == Key.Escape)
        {
            if (sheetKind != null)
                CloseSheet();
            else if (routeCancel != null)
                CancelRoute();
            else if (routeEdit)
                ToggleRoute();
            else
                CloseLens();
            e.Handled = true;
            return;
        }

        if (sheetKind != null) return;
        if (e.Key == Key.Space && mods == ModifierKeys.None && !entry && !(Keyboard.FocusedElement is Button))
        {
            Commands(); e.Handled = true; return;
        }
        if (mods == ModifierKeys.Control)
        {
            if (e.Key == Key.Z && !entry)
                Undo(false);
            else if (e.Key == Key.Y && !entry)
                Undo(true);
            else if (e.Key == Key.C && !entry && lensOpen)
                CopyZoneColor();
            else if (e.Key == Key.V && !entry && lensOpen)
                PasteZoneColor();
            else if (e.Key == Key.S)
                Export();
            else if (e.Key == Key.O)
                Import();
            else
                return;
            e.Handled = true;
            return;
        }

        if (!entry && e.Key == Key.Enter && routeEdit && !(Keyboard.FocusedElement is Button))
        { ToggleRoute(); e.Handled = true; }
    }

    private void ShowSheet(string id, string title)
    {
        if (sheetKind == null) sheetOpener = Keyboard.FocusedElement as UIElement;
        sheetKind = id;
        sheet.Visibility = Visibility.Visible;
        Hover(null);
        Lens.Visibility = Visibility.Collapsed;
        field.LensOpen = false;
        field.InvalidateVisual();
        panel = new DockPanel();
        var header = new DockPanel
        {
            Margin = new Thickness(0, 0, 0, 6)
        };
        var exit = Ink.Key("×", Ui.T("Закрыть · Esc"), CloseSheet);
        BenchGlyph.On(exit, "close");
        exit.Padding = new Thickness(8, 0, 8, 0);
        DockPanel.SetDock(exit, Dock.Right);
        header.Children.Add(exit);
        if (id=="commands")
        {
            var langs=MenuLanguages();
            DockPanel.SetDock(langs,Dock.Right);
            header.Children.Add(langs);
        }
        Action back = ParentPage(id);
        if (back != null)
        {
            var previous = Tool("prev", "", Ui.T("Назад"), back);
            DockPanel.SetDock(previous,Dock.Left);
            header.Children.Add(previous);
        }
        var t = Ink.Label(title, 16, Ink.Paper);
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        t.ToolTip = title;
        t.FontWeight = FontWeights.SemiBold;
        header.Children.Add(t);
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        rows = new StackPanel();
        page = new ScrollViewer
        {
            Content = rows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        panel.Children.Add(page);
        sheet.Width = id == "commands" || id == "send" || id == "routepage" ? 370 : 466;
        sheet.Child = panel;
        KeyboardNavigation.SetTabNavigation(sheet, KeyboardNavigationMode.Cycle);
        Animation();
        LayoutStage();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (sheetKind == id && !sheet.IsKeyboardFocusWithin)
                sheet.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }));
    }

    private void CloseSheet()
    {
        if (sheetKind == null)
            return;
        sheetKind = null;
        sheet.Visibility = Visibility.Collapsed;
        sheet.Child = null;
        search = null;
        menuHomeGrid = null;
        if (lensOpen)
            Lens.Visibility = Visibility.Visible;
        PositionLens();
        Animation();
        var opener = sheetOpener; sheetOpener = null;
        if (opener == null || !opener.IsVisible || !opener.IsEnabled || !opener.Focus())
            if (viewport != null) viewport.Focus();
    }

    private void Line(string s, Brush color = null)
    {
        var t = Ink.Label(s, 12, color ?? Ink.Soft);
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(3, 4, 6, 4);
        rows.Children.Add(t);
    }

    private Button Item(string label, string note, Action action)
    {
        var body = new StackPanel();
        var title = Ink.Label(label, 13, Ink.Paper);
        title.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(title);
        if (!String.IsNullOrEmpty(note))
        {
            var n = Ink.Label(note, 11, Ink.Soft, true);
            n.TextWrapping = TextWrapping.Wrap;
            n.Margin = new Thickness(0, 1, 0, 0);
            body.Children.Add(n);
        }

        var b = Ink.Key("", label + (String.IsNullOrEmpty(note) ? "" : " · " + note), action);
        b.Content = body;
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.Padding = new Thickness(5, 5, 5, 5);
        b.BorderBrush = Ink.Faint;
        rows.Children.Add(b);
        return b;
    }

    private sealed class CommandOption
    {
        internal string Name, Hint;
        internal Action Run;
        internal CommandOption(string n, string h, Action a)
        {
            Name = n;
            Hint = h;
            Run = a;
        }
    }

    private IEnumerable<CommandOption> Options()
    {
        yield return new CommandOption(Ui.T("Погасить всю подсветку"), Ui.T("Все подключённые устройства"), () => Transmit("stop"));
        yield return new CommandOption(Ui.T("Передать сцену"), Ui.T("Изменённые зоны"), () => Transmit("apply_state"));
        yield return new CommandOption(Ui.T("Передать сцену заново"), Ui.T("Все зоны текущей сцены"), () => Transmit("apply_state", false, true));
        if (lensOpen)
        {
            yield return new CommandOption(Ui.T("Передать выбранную зону"), Ui.T("Только выбранная деталь"), () => Transmit("apply_state", true));
            yield return new CommandOption(Ui.T("Скопировать цвет зоны"), Ui.T("Ctrl+C · HEX в буфер обмена"), CopyZoneColor);
            yield return new CommandOption(Ui.T("Вставить цвет в зону"), Ui.T("Ctrl+V · HEX из буфера обмена"), PasteZoneColor);
        }
        yield return new CommandOption(Ui.T("Устройства и диагностика"), Ui.T("Состояние, возможности и ответы адаптеров"), Diagnostics);
        yield return new CommandOption(Ui.T("Вентиляторы"),Ui.T("Охлаждение и нагрузка"),OpenFans);
        yield return new CommandOption(Ui.T("Режимы охлаждения"),Ui.T("Режимы для группы вентиляторов"),SystemCoolingPage);
        yield return new CommandOption(Ui.T("Привязки вентиляторов"),Ui.T("Привязки роторов к датчикам"),FanLayoutPage);
        yield return new CommandOption(Ui.T("Датчики"),Ui.T("Нагрузка и датчики"),OpenSensors);
        yield return new CommandOption(Ui.T("Настройки"),Ui.T("Графика, язык и подключения"),SettingsPage);
        yield return new CommandOption(Ui.English ? Ui.RussianName : "English", Ui.T("Язык интерфейса"), () => SwitchLanguage(!Ui.English));
        yield return new CommandOption(Ui.T("Сцены и файлы"), Ui.T("Монтажная лента, новые сцены и профили"), ScenesMenu);
        yield return new CommandOption(Ui.T("Библиотека сцен"),Ui.T("Управлять порядком и перенести всю ленту"),SceneLibraryPage);
        yield return new CommandOption(Ui.T("Сопоставить профиль"), Ui.T("Устройства этого компьютера и сохранённые связи"), () => Mapping());
        yield return new CommandOption(Ui.T("Привязать к модели"), Ui.T("Назначить устройству деталь цифрового двойника"), Roles);
        yield return new CommandOption(Ui.T("Редактировать маршрут"), Ui.T("Выбирай детали по порядку"), ToggleRoute);
        yield return new CommandOption(Ui.T("Воспроизвести маршрут"), Ui.T("Последовательно отправить настройки зонам"), PlayRoute);
        yield return new CommandOption(Ui.T("Очистить маршрут"), Ui.T("Удалить точки из черновика"), () =>
        {
            Session.Checkpoint();
            Session.Profile.Route.Clear();
            Edited();
        });
        yield return new CommandOption(Ui.T("Вид и движение"), Ui.T("Качество, масштаб и анимация"), ViewOptions);
        yield return new CommandOption(flat ? Ui.T("Перейти в 3D") : Ui.T("Перейти в 2D"), Ui.T("Сменить вид текущей сцены"), () => SwitchView(!flat));
        yield return new CommandOption(Ui.T("Подключения и адаптеры"), Ui.T("Локальный адаптер или OpenRGB по выбору"), Adapters);
        yield return new CommandOption(simulation ? Ui.T("Вернуться к оборудованию") : Ui.T("Открыть симулятор"), simulation ? Ui.T("Обнаружить реальные устройства") : Ui.T("Отдельный виртуальный стенд"), () => Connect(!simulation));
        yield return new CommandOption(Ui.T("Обновить устройства"), Ui.T("Повторить обнаружение"), () => Connect(simulation));
        yield return new CommandOption(Ui.T("Открыть профиль"), Ui.T("Ctrl+O · локальный файл"), Import);
        yield return new CommandOption(Ui.T("Экспортировать профиль"), Ui.T("Ctrl+S · с привязками, маршрутом и изображением"), Export);
        yield return new CommandOption(Ui.T("Отменить изменение"), "Ctrl+Z", () => Undo(false));
        yield return new CommandOption(Ui.T("Повторить изменение"), "Ctrl+Y", () => Undo(true));
        yield return new CommandOption(Ui.T("Вернуть предыдущую передачу"), Ui.T("Доступно после двух успешных передач в этой сессии"), () => Transmit("restore"));
        if (rig != null)
        {
            yield return new CommandOption(Ui.T("Разнести компоненты"), Ui.T("Разборка модели в предпросмотре"), () =>
            {
                expanded = !expanded;
                rig.Separate(expanded);
            });
            yield return new CommandOption(Ui.T("Вернуть камеру"), "Home", () => rig.Reset());
            yield return new CommandOption(Ui.T("Вид сбоку"), Ui.T("Открытая сторона корпуса"), () => rig.Side());
        }

        if (lensOpen)
            yield return new CommandOption(Lens.Pinned ? Ui.T("Освободить линзу") : Ui.T("Закрепить линзу"), Ui.T("Перетащи линзу за заголовок"), () => Lens.TogglePin());
        for (int i = 0; i < reels.Count; i++)
        {
            int n = i;
            yield return new CommandOption(Ui.T("Профиль ") + reels[n].DisplayName, Ui.T("Открыть в предпросмотре"), () => ChooseScene(n));
        }

        foreach (var link in Session.Profile.Lights)
        {
            var l = link;
            var e = Session.Resolve(l);
            yield return new CommandOption(Ui.T("Выбрать ") + l.DisplayLabel, e == null ? Ui.T("Устройство из профиля") : e.Device.DisplayName, () =>
            {
                if (routeEdit)
                    RoutePoint(l);
                else
                    Select(l.Key);
            });
        }

        foreach (var d in Session.Devices.Where(d => !d.Ready))
        {
            var dev = d;
            yield return new CommandOption(dev.DisplayName, BenchNames.State(dev.Health), () => DevicePage(dev));
        }
    }

    internal void Commands()
    {
        ShowSheet("commands", Ui.T("Меню"));
        search = new TextBox
        {
            Margin = new Thickness(0, 0, 0, 5),
            ToolTip = Ui.T("Действие, устройство, «яркость 40» или «цвет #FFAA55»")
        };
        AutomationProperties.SetName(search, Ui.T("Поиск действий и устройств"));
        var searchLine = new Grid { Margin = new Thickness(0,0,0,6) };
        search.MinHeight = 38; search.Padding = new Thickness(35,4,8,4); search.Margin = new Thickness(0);
        searchLine.Children.Add(search);
        var loupe = BenchGlyph.Icon("search",Ink.Soft,17);
        loupe.HorizontalAlignment=HorizontalAlignment.Left; loupe.Margin=new Thickness(10,0,0,0); loupe.IsHitTestVisible=false;
        searchLine.Children.Add(loupe);
        var hint = Ink.Label(Ui.T("Найти действие или устройство"), 12, Ink.Dim);
        hint.Margin = new Thickness(36,0,5,0); hint.IsHitTestVisible = false; searchLine.Children.Add(hint);
        search.TextChanged += (s,e) => hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        DockPanel.SetDock(searchLine, Dock.Top);
        panel.Children.Insert(1, searchLine);
        search.TextChanged += (s, e) => Filter();
        search.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Down || e.Key == Key.Up)
            {
                if (choices.Count == 0)
                    return;
                choice = (choice + (e.Key == Key.Down ? 1 : -1) + choices.Count) % choices.Count;
                Highlight();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && choices.Count > 0)
            {
                choices[choice].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                e.Handled = true;
            }
        };
        Filter();
        search.Focus();
    }

    private void Filter()
    {
        rows.Children.Clear();
        menuHomeGrid = null;
        choices.Clear();
        choice = 0;
        string q = search.Text.Trim();
        if (q.Length == 0) { MenuHome(); page.ScrollToTop(); return; }
        CommandOption parsed = Typed(q);
        if (parsed != null)
            AddChoice(parsed);
        var words = q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var matching = Options().Where(c => words.All(word => (c.Name + " " + c.Hint).IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0));
        foreach (var c in matching.OrderByDescending(c => c.Name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase)).Take(12))
            AddChoice(c);
        if (choices.Count == 0)
            Line(Ui.T("Ничего не найдено. Попробуй название устройства или действия."));
        Highlight();
        page.ScrollToTop();
    }

    private void AddChoice(CommandOption c)
    {
        choices.Add(Item(c.Name, c.Hint, () =>
        {
            CloseSheet();
            c.Run();
        }));
    }

    private void Highlight()
    {
        for (int n = 0; n < choices.Count; n++)
            choices[n].Background = n == choice ? Ink.Faint : Brushes.Transparent;
        if (choices.Count > 0)
            choices[choice].BringIntoView();
    }

    private CommandOption Typed(string q)
    {
        string[] parts = q.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
            return null;
        string verb = parts[0].ToLowerInvariant(), arg = parts[1].Trim();
        int n;
        if (verb == Ui.T("яркость") && Int32.TryParse(arg.TrimEnd('%'), out n) && n >= 0 && n <= 100)
            return new CommandOption(Ui.T("Установить яркость ") + n + "%", lensOpen ? Ui.T("Выбранная зона") : Ui.T("Все зоны с регулировкой яркости"), () => Bulk(n, null));
        if ((verb == Ui.T("цвет") || (Ui.English && verb == "color")) && arg.TrimStart('#').Length == 6 && Int32.TryParse(arg.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out n))
            return new CommandOption(Ui.T("Установить цвет #") + n.ToString("X6"), lensOpen ? Ui.T("Выбранная зона") : Ui.T("Все зоны с постоянным цветом"), () => Bulk(null, n));
        return null;
    }

    private void Bulk(int? level, int? color,bool all=false)
    {
        int changed = 0, compatible=0;
        foreach (var l in Session.Profile.Lights.Where(l => all || !lensOpen || l.Key == Selected))
        {
            var e = Session.Resolve(l);
            var z = e == null ? l.Capabilities : e.Zone;
            if (z == null)
                continue;
            var m = z.Mode(color.HasValue ? "Solid" : l.Value.Mode);
            if (m == null || (level.HasValue && !m.Brightness) || (color.HasValue && !m.Color))
                continue;
            compatible++;
            if(level.HasValue&&l.Value.Level==BenchValue.SnapLevel(level.Value,m.LevelStep))continue;
            if(color.HasValue&&l.Value.Mode=="Solid"&&l.Value.Rgb==color&&l.Value.Pixels==null)continue;
            if (changed++ == 0)
                Session.Checkpoint();
            if (color.HasValue)
            {
                l.Value.Mode = m.Id;
                l.Value.Rgb = color.Value;
                l.Value.Pixels = null;
            }

            if (level.HasValue)
                l.Value.Level = level.Value;
            l.Value.Fit(z);
        }

        if (changed > 0)
        {
            viewingSent=false;
            Edited();
        }
        Message(changed>0 ? Ui.T("Изменено зон · ")+changed : compatible>0 ? Ui.T("Без изменений") : Ui.T("Параметр недоступен в текущем режиме"));
    }

    private void ScenesMenu()
    {
        ShowSheet("scenes", Ui.T("Монтажная лента"));
        Item(Ui.T("Новая сцена"), Ui.T("Копия текущего черновика"), () => NameScene(true));
        Item(Ui.T("Переименовать сцену"), Session.Profile.DisplayName, () => NameScene(false));
        Item(Ui.T("Яркость сцены"), Ui.T("Установить уровень для поддерживаемых зон"), SceneLevelPage);
        MenuRow("scene",Ui.T("Библиотека сцен"),Ui.T("Управлять порядком и перенести всю ленту"),SceneLibraryPage);
        Item(Ui.T("Открыть профиль…"), "Ctrl+O", Import);
        Item(Ui.T("Экспортировать профиль…"), "Ctrl+S", Export);
        for (int i = 0; i < reels.Count; i++)
        {
            int index = i;
            Item(reels[i].DisplayName, i == filmIndex ? Ui.T("Текущая сцена") : "", () =>
            {
                CloseSheet();
                ChooseScene(index);
            });
        }
    }

    private void SceneLevelPage()
    {
        ShowSheet("scene-level",Ui.T("Яркость сцены"));
        var group=new WrapPanel {Margin=new Thickness(0,1,0,8)};
        foreach(int n in new[]{15,35,60,100})
        {
            int level=n;
            var choose=Ink.Key(level+"%",Ui.T("Установить яркость ") +level+"%",()=>{CloseSheet();Bulk(level,null,true);});
            choose.Margin=new Thickness(0,0,4,0);choose.BorderBrush=Ink.Faint;group.Children.Add(choose);
        }
        rows.Children.Add(group);
        Item(Ui.T("Ввести процент…"),Ui.T("Все зоны с регулировкой яркости"),()=>Prompt(Ui.T("Яркость, %"),"50",value=>
        {
            int level;
            if(!Int32.TryParse(value.TrimEnd('%'),out level)||level<0||level>100)throw new InvalidDataException(Ui.T("Нужен процент от 0 до 100."));
            CloseSheet();
            Bulk(level,null,true);
        }));
    }

    private void Prompt(string title, string initial, Action<string> done)
    {
        ShowSheet("input", title);
        var box = new TextBox
        {
            Text = initial,
            Margin = new Thickness(0, 4, 0, 8)
        };
        AutomationProperties.SetName(box, title);
        rows.Children.Add(box);
        Action submit = () =>
        {
            try
            {
                done(box.Text.Trim());
            }
            catch (Exception e)
            {
                Line(e.GetBaseException().Message, Ink.Error);
            }
        };
        Item(Ui.T("Подтвердить"), "Enter", submit);
        box.KeyDown += (s, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                submit();
            }
        };
        box.Focus();
        box.SelectAll();
    }

    private void NameScene(bool copy)
    {
        Prompt(copy ? Ui.T("Название новой сцены") : Ui.T("Название сцены"), Session.Profile.DisplayName + (copy ? Ui.T(" · копия") : ""), s =>
        {
            if (s.Length == 0 || s.Length > 100 || s.Any(Char.IsControl) || reels.Where((p, i) => copy || i != filmIndex).Any(p => (p.Name.Equals(s, StringComparison.CurrentCultureIgnoreCase) || p.DisplayName.Equals(s,StringComparison.CurrentCultureIgnoreCase))))
                throw new InvalidDataException(Ui.T("Нужно уникальное название до 100 символов."));
            if (copy)
            {
                if (reels.Count >= 24)
                    throw new InvalidDataException(Ui.T("В ленте уже 24 сцены."));
                reels[filmIndex] = Session.Profile.Copy();
                var next = Session.Profile.Copy();
                next.StockName = null; next.Name = s;
                reels.Add(next);
                filmIndex = reels.Count - 1;
                Session.Open(next);
            }
            else
            {
                Session.Checkpoint();
                Session.Profile.StockName = null; Session.Profile.Name = s;
            }

            reels[filmIndex] = Session.Profile.Copy();
            CloseSheet();
            RebuildFilm();
            Edited();
        });
    }

    private void Export()
    {
        CloseSheet();
        var dialog = new SaveFileDialog
        {
            Title = Ui.T("Экспорт профиля Blackout"),
            Filter = Ui.T("Профиль Blackout|*.blackout"),
            DefaultExt = ".blackout",
            FileName = String.Concat(Session.Profile.DisplayName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c))
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            Session.Profile.Save(dialog.FileName);
            Message(Ui.T("Профиль экспортирован · ") + Path.GetFileName(dialog.FileName));
        }
        catch (Exception e)
        {
            Message(e.Message, true);
        }
    }

    private void Import()
    {
        var f = new OpenFileDialog
        {
            Title = Ui.T("Открыть профиль"),
            Filter = Ui.T("Профиль Blackout|*.blackout;*.bench;*.json|Все файлы|*.*")
        };
        if (f.ShowDialog(this) != true)
            return;
        try
        {
            LoadProfile(BenchProfile.Load(f.FileName));
        }
        catch (Exception e)
        {
            Message(e.GetBaseException().Message, true);
        }
    }

    internal void LoadProfile(BenchProfile incoming)
    {
        incoming.Validate();
        viewingSent=false;
        Session.UseKnownBindings(incoming, bindings);
        if (reels.Count == 0)
            reels.Add(Session.Profile.Copy());
        reels[filmIndex] = Session.Profile.Copy();
        int index = reels.FindIndex(p => p.Name == incoming.Name);
        if (index < 0)
        {
            if (reels.Count >= 24)
                throw new InvalidDataException(Ui.T("В ленте уже 24 сцены."));
            reels.Add(incoming);
            index = reels.Count - 1;
        }

        filmIndex = index;
        Session.Open(incoming);
        CloseSheet();
        CloseLens();
        RebuildFilm();
        Edited(false);
        if (Session.Issues().Count > 0)
            Mapping();
        else
            Message(Ui.T("Профиль открыт в предпросмотре · идентификаторы совпали"));
    }

    private void ChoiceStrip(string label, string[] captions, string[] descriptions, int selected, Action<int> choose)
    {
        var heading = Ink.Label(label,11,Ink.Soft);
        heading.Margin = new Thickness(6,9,0,1);
        rows.Children.Add(heading);
        var group = new WrapPanel();
        for(int i=0; i<captions.Length; i++)
        {
            int index=i;
            var key=Ink.Key(captions[i],descriptions[i],()=> { if(index != selected) choose(index); });
            key.Margin=new Thickness(0,0,3,0);
            key.Background=i==selected ? Ink.Faint : Brushes.Transparent;
            key.BorderBrush=i==selected ? Ink.Mark : Ink.Line;
            AutomationProperties.SetItemStatus(key,i==selected ? Ui.T("Выбрано") : "");
            group.Children.Add(key);
        }
        rows.Children.Add(group);
    }

    private void ViewOptions()
    {
        ShowSheet("view",Ui.T("Вид и камера"));
        ChoiceStrip(Ui.T("Представление"),new[]{"3D","2D"},new[]{Ui.T("Объёмная модель"),Ui.T("Плоская схема")},flat?1:0,i=>{ SwitchView(i==1); ViewOptions(); });
        if (rig != null)
        {
            var cameras = new WrapPanel { Margin=new Thickness(0,5,0,2) };
            cameras.Children.Add(Tool("resetview", Ui.T("Исходный вид"), Ui.T("Вернуть положение камеры и масштаб"), () => { CloseSheet(); rig.Reset(); }));
            cameras.Children.Add(Tool("flat", Ui.T("Вид сбоку"), Ui.T("Посмотреть со стороны открытой стенки"), () => { CloseSheet(); rig.Side(); }));
            cameras.Children.Add(Tool("orbit",Ui.T("Ракурсы"),Ui.T("Выбрать сторону корпуса"),CameraAngles));
            cameras.Children.Add(Tool("cube",expanded ? Ui.T("Собрать корпус"):Ui.T("Разнести детали"),Ui.T("Раздвинуть компоненты для выбора"),()=>{
                CloseSheet(); expanded=!expanded; rig.Separate(expanded);
            }));
            rows.Children.Add(cameras);
            ChoiceStrip(Ui.T("Детализация"),new[]{Ui.T("Авто"),Ui.T("Экономный"),Ui.T("Баланс"),Ui.T("Качество")},
                new[]{Ui.T("По возможностям графики"),Ui.T("Упрощённая геометрия · эффекты до 18 кадров/с"),Ui.T("Средняя детализация · эффекты до 30 кадров/с"),Ui.T("Точные контуры · эффекты до 60 кадров/с")},
                quality+1,i=>{ quality=i-1; if(!proof) LocalState.WriteInt("BenchQuality",quality); MakeView(); ViewOptions(); });
        }
        MenuRow("tune",Ui.T("Язык, масштаб и движение"),Ui.T("Настроить язык, масштаб и анимации"),InterfaceOptions);
    }

    private void Roles()
    {
        ShowSheet("roles", Ui.T("Привязать к модели"));
        foreach (var l in Session.Profile.Lights)
        {
            var link = l;
            Item(l.DisplayLabel, RoleName(l.Role), () => RolePage(link));
        }

        if (Session.Profile.Lights.Count == 0)
            Line(Ui.T("Добавь обнаруженную зону через сопоставление или открой симулятор."));
    }

    private static string RoleName(string s)
    {
        RigZone z;
        return BenchNames.Role(s, out z) ? Ui.T(Rig.Names[(int)z]) : Ui.T("Внешнее устройство");
    }

    private void RolePage(BenchLink l)
    {
        ShowSheet("role", l.DisplayLabel);
        var cap = Session.Resolve(l) == null ? l.Capabilities : Session.Resolve(l).Zone;
        foreach (string s in Rig.Zones.Where(z => cap == null || cap.Format != "Display" || z == RigZone.Screen).Select(z => z.ToString()).Concat(new[] { "External" }))
        {
            string role = s;
            Item(RoleName(s) + (l.Role == s ? "  •" : ""), "", () =>
            {
                Session.Checkpoint();
                l.Role = role;
                CloseSheet();
                Select(l.Key);
                Edited();
            });
        }
    }

    internal void Mapping()
    {
        ShowSheet("map", Ui.T("Сопоставление устройств"));
        var issues = Session.Issues();
        if (issues.Count == 0)
            Line(Ui.T("Все используемые зоны сопоставлены. Профиль готов к передаче."));
        foreach (var issue in issues)
        {
            var i = issue;
            Item(i.Message, i.New ? Ui.T("Включить в профиль или пропустить") : Ui.T("Выбрать совместимую зону или пропустить"), () => MapOne(i));
        }

        foreach (var l in Session.Profile.Lights.Where(l => l.Binding == "skip" || Session.Resolve(l) != null))
        {
            var link = l;
            Item(l.DisplayLabel, l.Binding == "skip" ? Ui.T("Пропущено") : Ui.T("Связано · ") + Session.Resolve(l).Device.DisplayName, () => MapOne(new MapIssue { Source = link.Key, Message = link.DisplayLabel }));
        }
    }

    private void MapOne(MapIssue i)
    {
        if (i.New)
        {
            var e = Session.Endpoints[i.Target];
            ShowSheet("mapone", e.Device.DisplayZone(e.Zone));
            Item(Ui.T("Добавить эту зону"), e.Device.DisplayName, () =>
            {
                Session.AcceptNew(e, true);
                Edited(false);
                Mapping();
            });
            Item(Ui.T("Оставить вне профиля"), Ui.T("Запомнить выбор для этого устройства"), () =>
            {
                Session.AcceptNew(e, false);
                Edited(false);
                Mapping();
            });
            return;
        }

        var l = Session.Profile.Get(i.Source);
        ShowSheet("mapone", l.DisplayLabel);
        Line(Ui.T("Выбери принимающую зону. Здесь доступны зоны со всем набором параметров сохранённого света."));
        foreach (var e in Session.Endpoints.Values.Where(e => e.Device.Ready && BenchSession.Compatibility(l, e) == null && !Session.Profile.Lights.Any(x => x != l && Session.Resolve(x) == e)))
        {
            var ep = e;
            Item(e.Device.DisplayName + " / " + e.Device.DisplayZone(e.Zone), e.Zone.Format, () => RememberBinding(l, ep));
        }

        Item(Ui.T("Пропустить эту запись"), Ui.T("Настройки сохранятся в профиле"), () => RememberBinding(l, null));
    }

    private void RememberBinding(BenchLink l, Endpoint e)
    {
        Session.Bind(l, e);
        if (e == null)
            bindings.Remove(l.Key);
        else
            bindings[l.Key] = e.Key;
        if (!proof)
            try
            {
                BenchJson.WriteFile(Path.Combine(LocalState.Folder, "bindings.json"), bindings);
            }
            catch (IOException ex)
            {
                Record(ex.Message);
            }

        Edited(false);
        Mapping();
    }

    private void Adapters()
    {
        ShowSheet("adapters", Ui.T("Локальные адаптеры"));
        Item(Ui.T("Встроенные контроллеры"), Ui.T("Прямые подключения и динамическое освещение Windows"), Diagnostics);
        Item(openRgb ? Ui.T("Отключить OpenRGB") : Ui.T("Подключить OpenRGB"), Ui.T("Необязательно · только локальный SDK на порту 6742 · до закрытия"), () =>
        {
            openRgb = !openRgb;
            Connect(false);
        });
        Item(Ui.T("Подключить локальный адаптер…"), Ui.T("Выбор программы запускает её с твоими правами в этой сессии"), () =>
        {
            var f = new OpenFileDialog
            {
                Title = Ui.T("Выбери доверенный адаптер Blackout v1"),
                Filter = Ui.T("Локальная программа|*.exe")
            };
            if (f.ShowDialog(this) != true)
                return;
            string path = Path.GetFullPath(f.FileName);
            Prompt(Ui.T("Идентификатор из описания адаптера"), Path.GetFileNameWithoutExtension(path), id =>
            {
                if (!BenchJson.Identifier(id) || new[]
                {
                    "native",
                    "windows",
                    "sim",
                    "openrgb"
                }.Contains(id) || plugins.ContainsKey(id))
                    throw new InvalidDataException(Ui.T("Идентификатор зарезервирован или уже используется."));
                var driver = new ProcessBench(id, path);
                plugins[driver.Id] = path;
                Connect(false);
            });
        });
        foreach (var pair in plugins)
        {
            var key = pair.Key;
            Item(Ui.T("Отключить ") + key, pair.Value, () =>
            {
                plugins.Remove(key);
                Connect(false);
            });
        }

        Item(simulation ? Ui.T("Перейти к оборудованию") : Ui.T("Открыть симулятор"), Ui.T("Переключить набор устройств"), () => Connect(!simulation));
        Item(Ui.T("Память контроллеров · ") + (persist ? Ui.T("включена") : Ui.T("выключена")), Ui.T("Запросить сохранение при следующей передаче там, где это умеет встроенный контроллер"), () =>
        {
            persist = !persist;
            Adapters();
        });
        if (!LocalState.Portable && !simulation && Session.Devices.Any(d => d.Zones.Any(z => z.Format == "Display")))
            Item(Ui.T("Гасить P22 при входе · ") + (LocalState.P22AtLogon ? Ui.T("да") : Ui.T("нет")), Ui.T("Один запуск при входе в Windows"), () =>
            {
                try
                {
                    LocalState.P22AtLogon = !LocalState.P22AtLogon;
                    Adapters();
                }
                catch (Exception e)
                {
                    Line(e.Message, Ink.Error);
                }
            });
    }
}
