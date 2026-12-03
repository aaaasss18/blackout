// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

internal sealed partial class BenchWindow
{
    private UIElement sheetOpener;
    private UniformGrid menuHomeGrid;
    private void TogglePage(string id, Action open) { if(sheetKind == id) CloseSheet(); else open(); }

    private Action ParentPage(string id)
    {
        switch (id)
        {
            case "scenes": case "diagnostics": case "settings": case "routepage": case "send": return Commands;
            case "advanced": case "interface": case "view": case "fan-access": return SettingsPage;
            case "device": case "journal": return Diagnostics;
            case "adapters": case "roles": case "map": return AdvancedMenu;
            case "mapone": return Mapping;
            case "role": return Roles;
            case "angles": return ViewOptions;
            case "scene-level": case "scene-library": return ScenesMenu;
            case "scene-merge": return SceneLibraryPage;
            case "cooling": return Commands;
            case "fan-layout": case "cooling-modes": return OpenFans;
            case "sensor": return OpenSensors;
            case "fan": return () => CoolingPage();
            case "fan-map": return () => FanPage(fanPageId);
            case "fan-source": return rotorSourceParent??OpenFans;
            case "fan-curve": case "fan-speed": return () => FanPage(fanPageId);
            default: return null;
        }
    }

    private Button MenuRow(string icon, string name, string tip, Action action, bool opens = true, Panel parent = null)
    {
        var key = Ink.Key("", tip, action);
        key.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        key.MinHeight = 43;
        key.Padding = new Thickness(8,2,8,2);
        key.BorderBrush = Ink.Faint;
        var line = new DockPanel();
        var glyph = BenchGlyph.Icon(icon, Ink.Soft, 19);
        glyph.Margin = new Thickness(0,0,12,0);
        DockPanel.SetDock(glyph,Dock.Left); line.Children.Add(glyph);
        if (opens)
        {
            var arrow = BenchGlyph.Icon("next", Ink.Dim, 13);
            DockPanel.SetDock(arrow,Dock.Right); line.Children.Add(arrow);
        }
        line.Children.Add(Ink.Label(name,13,Ink.Paper)); key.Content = line;
        (parent ?? rows).Children.Add(key);
        return key;
    }

    private void MenuHome()
    {
        menuHomeGrid = new UniformGrid { Columns=stage.ActualHeight < 260 && root.ActualWidth >= 435 ? 2 : 1 };
        rows.Children.Add(menuHomeGrid);
        choices.Add(MenuRow("scene", Ui.T("Сцены"), Ui.T("Открыть, создать или экспортировать сцену"), ScenesMenu, true, menuHomeGrid));
        choices.Add(MenuRow("devices", Ui.T("Устройства"), Ui.T("Выбрать устройство и зону"), Diagnostics, true, menuHomeGrid));
        choices.Add(MenuRow("fan",Ui.T("Вентиляторы"),Ui.T("Открыть вентиляторы"),OpenFans,true,menuHomeGrid));
        choices.Add(MenuRow("tune",Ui.T("Настройки"),Ui.T("Графика, язык и подключения"),SettingsPage,true,menuHomeGrid));
    }

    private StackPanel MenuLanguages()
    {
        var languages = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(0,0,6,0) };
        AutomationProperties.SetName(languages,Ui.T("Язык"));
        foreach (bool english in new[] { false, true })
        {
            bool pick = english;
            string endonym = english ? "English" : Ui.RussianName;
            var key = Ink.Key(endonym, endonym, () => SwitchLanguage(pick));
            key.BorderBrush = Ui.English == pick ? Ink.Mark : Brushes.Transparent;
            key.FontWeight = Ui.English == pick ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(key, Ui.English == pick ? Ui.T("Выбрано") : "");
            languages.Children.Add(key);
        }
        return languages;
    }

    private void AdvancedMenu()
    {
        ShowSheet("advanced",Ui.T("Адаптеры и привязки"));
        MenuRow("devices",Ui.T("Сопоставление устройств"),Ui.T("Связать профиль с этим компьютером"),Mapping);
        MenuRow("cube",Ui.T("Привязать к модели"),Ui.T("Выбрать деталь для каждой зоны"),Roles);
        MenuRow("adapters",Ui.T("Адаптеры"),Ui.T("Источники устройств и аппаратное сохранение"),Adapters);
    }

    private void SendMenu()
    {
        ShowSheet("send",Ui.T("Передача на устройства"));
        if(viewingSent || Session.SentPreview(Selected).Lights.Count>0)
            MenuRow("compare",viewingSent?Ui.T("К черновику"):Ui.T("Показать переданное"),
                Ui.T("Сравнить черновик с последней подтверждённой передачей"),()=>ToggleSent(!viewingSent),false);
        if(viewingSent)return;
        MenuRow("send",Ui.T("Передать изменения"),Ui.T("Только изменённые зоны"),() => Transmit("apply_state"),false);
        if(Selected != null && Session.Resolve(Session.Profile.Get(Selected)) != null)
            MenuRow("device",Ui.T("Передать выбранную зону"),Session.Profile.Get(Selected).DisplayLabel,() => Transmit("apply_state",true),false);
        MenuRow("refresh",Ui.T("Передать всё заново"),Ui.T("Повторить передачу всей сцены"),() => Transmit("apply_state",false,true),false);
        var restore = MenuRow("undo",Ui.T("Вернуть предыдущую передачу"),Ui.T("Предыдущее подтверждённое состояние зон"),() => Transmit("restore"),false);
        restore.IsEnabled = Session.CanRestore;
        ToolTipService.SetShowOnDisabled(restore,true);
    }

    private void RouteCaption()
    {
        bool playing = routeCancel != null;
        route.BorderBrush = routeEdit || playing ? Ink.Mark : Brushes.Transparent;
        BenchGlyph.On(route, playing ? "stop" : routeEdit ? "sent" : "route",
            playing ? Ui.T("Остановить") : routeEdit ? Ui.T("Завершить") : compactTools ? "" : Ui.T("Маршрут"), routeEdit || playing ? Ink.Mark : Ink.Soft);
        BenchGlyph.Describe(route,playing ? Ui.T("Остановить маршрут") : routeEdit ? Ui.T("Завершить выбор деталей") : Ui.T("Редактировать или воспроизвести маршрут"));
    }

    private void RouteMenu()
    {
        ShowSheet("routepage",Ui.T("Световой маршрут"));
        foreach (string key in Session.Profile.Route)
        {
            var l=Session.Profile.Get(key);
            if(l!=null) Line(l.DisplayLabel);
        }
        MenuRow("route", Session.Profile.Route.Count == 0 ? Ui.T("Выбрать детали") : Ui.T("Изменить порядок"), Ui.T("Щёлкай детали по порядку"),() => { CloseSheet(); if(!routeEdit) ToggleRoute(); },false);
        if (Session.Profile.Route.Count > 0)
        {
            var play=MenuRow("play",simulation ? Ui.T("Воспроизвести в симуляторе") : Ui.T("Воспроизвести на устройствах"),Ui.T("Последовательно отправить настройки зонам"),() => { CloseSheet(); PlayRoute(); },false);
            play.IsEnabled=!tx;
            MenuRow("close",Ui.T("Очистить маршрут"),Ui.T("Убрать точки из черновика"),() => {Session.Checkpoint(); Session.Profile.Route.Clear(); Edited(false); RouteMenu();},false);
        }
    }

    private void SwitchLanguage(bool english)
    {
        if (Ui.English == english) return;
        bool fromInterface=sheetKind=="interface";
        Ui.Set(english,!proof);
        SetBenchTitle();
        System.Windows.Markup.XmlLanguage lang = System.Windows.Markup.XmlLanguage.GetLanguage(english ? "en-US" : "ru-RU");
        Language = lang;
        BenchGlyph.Describe(command,Ui.T("Меню и поиск · Пробел"));
        BenchGlyph.Describe(kill,Ui.T("Погасить все доступные устройства"));
        BenchGlyph.Describe(format,Ui.T("Вид, камера и качество изображения"));
        BenchGlyph.Describe(transfer,Ui.T("Передать изменения на устройства"));
        BenchGlyph.Describe(moreSend,Ui.T("Варианты передачи"));
        BenchGlyph.Describe(scenesKey,Ui.T("Открыть, создать или экспортировать сцену"));
        BenchGlyph.Describe(devicesKey,Ui.T("Список устройств и состояние передачи"));
        BenchGlyph.Describe(undoKey,Ui.T("Отменить изменение")); BenchGlyph.Describe(redoKey,Ui.T("Повторить изменение"));
        if(angleKey!=null)BenchGlyph.Describe(angleKey,Ui.T("Ракурс корпуса"));
        CoolingCaption();
        BenchGlyph.On(scenesKey,"scene",compactFooter ? "" : Ui.T("Сцены"));
        BenchGlyph.On(devicesKey,"devices",compactFooter ? "" : Ui.T("Устройства"));
        Lens.Relabel();
        RelabelInspection();
        if(rig!=null) rig.Relabel();
        if(plan!=null) plan.Relabel();
        field.Hovered=null; field.HoverLabel=null;
        RebuildFilm(); Refresh(true); LayoutStage();
        if (lastTransfer != null) ShowTransferResult(lastTransfer);
        else if (feedbackShape != "ready" || loading)
            Message(Ui.Diagnostic(status.Text), status.Foreground == Ink.Error, feedbackShape, Ui.Diagnostic(status.ToolTip as string), false);
        else ShowInventoryStatus();
        if(fromInterface)InterfaceOptions();else Commands();
    }

    private void SetBenchTitle()
    {
        Title=Ui.T("Blackout · Оптический стенд")+(simulation?" · "+Ui.T("Симулятор"):"");
    }
}
