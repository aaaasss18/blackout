// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

internal sealed partial class BenchWindow
{
    private readonly Dictionary<string, ContentControl> deviceIndicators = new Dictionary<string, ContentControl>();

    private BenchLink EditableColor(out ZoneCaps capabilities)
    {
        var link = Session.Profile.Get(Selected);
        var target = Session.Resolve(link);
        capabilities = target == null ? (link == null ? null : link.Capabilities) : target.Zone;
        var mode = capabilities == null ? null : capabilities.Mode(link.Value.Mode);
        return mode != null && mode.Color ? link : null;
    }

    private void CopyZoneColor()
    {
        ZoneCaps caps;
        var l = EditableColor(out caps);
        if (l == null) { Message(Ui.T("Выбери зону с управлением цветом"), true); return; }
        string hex = "#" + l.Value.Rgb.ToString("X6") + (l.Value.White > 0 ? " W=" + l.Value.White.ToString("X2") : "");
        try { Clipboard.SetText(hex); Message(hex + Ui.T(" · скопирован"), false, "copy"); }
        catch (System.Runtime.InteropServices.ExternalException) { Message(Ui.T("Буфер обмена занят. Попробуй ещё раз."), true); }
    }

    private void PasteZoneColor()
    {
        try { PasteZoneColor(Clipboard.GetText()); }
        catch (System.Runtime.InteropServices.ExternalException) { Message(Ui.T("Буфер обмена занят. Попробуй ещё раз."), true); }
    }

    private void PasteZoneColor(string text)
    {
        ZoneCaps caps;
        var l = EditableColor(out caps);
        if (l == null) { Message(Ui.T("Выбери зону с управлением цветом"), true); return; }
        string hex = (text ?? "").Trim();
        if (hex.StartsWith("#", StringComparison.Ordinal)) hex = hex.Substring(1);
        int rgb, white = 0;
        if ((hex.Length != 6 && hex.Length != 11) || !Int32.TryParse(hex.Substring(0,6), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb)
            || (hex.Length == 11 && (!hex.Substring(6,3).Equals(" W=",StringComparison.OrdinalIgnoreCase)
                || !Int32.TryParse(hex.Substring(9,2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out white))))
        { Message(Ui.T("В буфере нужен цвет вида #FFA45B"), true); return; }
        if (white != 0 && caps.Format != "RGBW") { Message(Ui.T("У выбранной зоны нет белого канала"), true); return; }
        if (l.Value.Rgb == rgb && l.Value.White == white) return;
        Session.Checkpoint();
        l.Value.Rgb = rgb; l.Value.White = white;
        Edited();
    }

    private static string StatusShape(string state)
    {
        switch (state)
        {
            case "timeout": return "error";
            case "ready": case "sent": case "same": case "pending": case "locked":
            case "offline": case "busy": case "unknown": case "draft": return state;
            default: return "error";
        }
    }
    private static Brush StatusInk(string shape)
    {
        if (shape == "sent" || shape == "unlock") return BenchGlyph.Confirmed;
        if (shape == "error" || shape == "offline") return Ink.Error;
        if (shape == "locked" || shape == "busy" || shape == "pending" || shape == "draft") return Ink.Mark;
        return Ink.Soft;
    }

    private string DeviceState(BenchDevice d, out string tip)
    {
        var receipt = Session.Receipt(d);
        if (!d.Ready) { tip = BenchNames.State(d.Health) + ". " + d.DisplayDetail; return d.Health; }
        if (receipt != null && !(receipt.State == "locked" && memory.Connected))
        {
            string time = receipt.Time.ToString("HH:mm:ss");
            if (receipt.Ok && Session.EditedSinceSend(d))
            {
                tip = Ui.T("Предпросмотр отличается от принятой настройки. Последняя операция в ") + time + ".";
                return "draft";
            }
            if (receipt.State == "sent") tip = Ui.T("Команда принята в ") + time + Ui.T(". Зон: ") + receipt.Zones + ".";
            else if (receipt.State == "same") tip = Ui.T("Настройки уже переданы. Повторная проверка в ") + time + ".";
            else if (receipt.State == "pending") tip = Ui.T("Ожидание ответа контроллера.");
            else tip = BenchNames.State(receipt.State) + ". " + receipt.DisplayDetail;
            return receipt.State;
        }
        if (d.Adapter == "native" && d.RequiresMemoryAccess)
        {
            tip = memory.Connected ? Ui.T("Доступ к памяти открыт до закрытия Blackout.") : Ui.T("Доступ к записи в память открывается при первой передаче.");
            return memory.Connected ? "unlock" : "locked";
        }
        tip = Ui.T("Устройство готово. Команд в этом сеансе ещё не было.");
        return "ready";
    }

    private void UpdateDeviceStatus(string key)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => { if (!closed && sheetKind == "diagnostics") UpdateDeviceStatus(key); })); return; }
        ContentControl host;
        if (!deviceIndicators.TryGetValue(key, out host)) return;
        var d = Session.Devices.FirstOrDefault(device => device.Key == key);
        if (d == null) return;
        string tip, state = DeviceState(d, out tip);
        string shape = state == "unlock" ? "unlock" : StatusShape(state);
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        if (!d.Ready || state == "error" || state == "timeout")
        {
            string shortLabel = state == "unknown" ? Ui.T("Нет протокола") : state == "busy" ? Ui.T("Занято") : state == "timeout" ? Ui.T("Тайм-аут") : BenchNames.State(state);
            var label = Ink.Label(shortLabel, 11, StatusInk(shape));
            label.Margin = new Thickness(0,0,6,0);
            line.Children.Add(label);
        }
        line.Children.Add(BenchGlyph.Icon(shape, StatusInk(shape), 19));
        host.Content = line;
        BenchGlyph.Describe(host, tip);
        var button = host.Tag as Button;
        if (button != null) AutomationProperties.SetHelpText(button, tip);
    }

    private Button Tool(string icon, string label, string tip, Action action)
    {
        var b = Ink.Key("", tip, action);
        BenchGlyph.On(b, icon, label);
        return b;
    }

    private BenchLink ZoneLink(BenchDevice device, ZoneCaps zone)
    {
        return Session.Profile.Lights.FirstOrDefault(l => (l.Binding ?? l.Key) == device.Key + "/" + zone.Id);
    }
    private void OpenLink(BenchLink link)
    {
        CloseSheet();
        Select(link.Key);
    }
    private void Diagnostics()
    {
        ShowSheet("diagnostics", simulation ? Ui.T("Устройства · Симулятор") : Ui.T("Устройства"));
        deviceIndicators.Clear();
        foreach (var d in Session.Devices)
        {
            var device = d;
            var row = new DockPanel { LastChildFill = true };
            var info = Tool("info", "", Ui.T("Сведения об устройстве · ") + d.DisplayName, () => DevicePage(device));
            info.Padding = new Thickness(4);
            DockPanel.SetDock(info, Dock.Right);
            row.Children.Add(info);
            var single = d.Ready && d.Zones.Count == 1 ? ZoneLink(d, d.Zones[0]) : null;
            var button = Ink.Key("", d.DisplayName + (single == null ? Ui.T(" · Открыть сведения и зоны") : Ui.T(" · Настроить зону")), () =>
            {
                if (single != null) OpenLink(single); else DevicePage(device);
            });
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(8,1,6,1);
            button.MinHeight = 48;
            var line = new DockPanel { LastChildFill = true };
            var type = BenchGlyph.Icon(BenchGlyph.Device(d), d.Ready ? Ink.Paper : Ink.Dim, 24);
            type.Margin = new Thickness(0,0,12,0);
            DockPanel.SetDock(type, Dock.Left); line.Children.Add(type);
            var indicator = new ContentControl { VerticalAlignment = VerticalAlignment.Center, Tag = button };
            DockPanel.SetDock(indicator, Dock.Right); line.Children.Add(indicator);
            deviceIndicators[d.Key] = indicator;
            UpdateDeviceStatus(d.Key);
            if (d.Zones.Count > 1)
            {
                var zones = Ink.Label(d.Zones.Count.ToString(), 11, Ink.Dim, true);
                zones.Margin = new Thickness(6,0,10,0);
                BenchGlyph.Describe(zones, Ui.T("Зон устройства: ") + d.Zones.Count);
                DockPanel.SetDock(zones, Dock.Right); line.Children.Add(zones);
            }
            var title = Ink.Label(d.DisplayName, 13, Ink.Paper);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            line.Children.Add(title);
            button.Content = line; row.Children.Add(button);
            rows.Children.Add(new Border { Child = row, BorderBrush = Ink.Faint, BorderThickness = new Thickness(0,0,0,1) });
        }
        if (Session.Devices.Count == 0) Line(Ui.T("Контроллеров нет. Симулятор доступен в настройках."));
        var actions = new WrapPanel { Margin = new Thickness(0,8,0,0) };
        actions.Children.Add(Tool("refresh", Ui.T("Обновить"), Ui.T("Найти устройства заново"), () => Connect(simulation)));
        actions.Children.Add(Tool("adapters", Ui.T("Адаптеры"), Ui.T("Подключения этой сессии"), Adapters));
        actions.Children.Add(Tool("cube",Ui.T("Привязки"),Ui.T("Привязать к модели"),Roles));
        actions.Children.Add(Tool("journal", Ui.T("Журнал"), Ui.T("Подробности проверок и передач"), Journal));
        rows.Children.Add(actions);
    }

    private void Journal()
    {
        ShowSheet("journal", Ui.T("Журнал"));
        foreach (var message in log.AsEnumerable().Reverse().Take(20)) Line(message());
        if (Hub != null) lock (Hub.Diagnostics)
            foreach (var entry in Hub.Diagnostics) Line(entry.Key + " · " + (entry.Key == "sim" || entry.Key == "native" ? Ui.Stock(entry.Value) : entry.Value));
    }

    private async void UnlockMemory(BenchDevice d)
    {
        if (proof || simulation || tx || d.Adapter != "native" || !d.RequiresMemoryAccess || !d.Ready || memory.Connected) return;
        tx = true; Refresh(false);
        var owner = Hub;
        try
        {
            var reply = await Task.Run(() => memory.Use(null, true, CancellationToken.None));
            if (closed || owner != Hub) return;
            Record(d.DisplayName + " · " + reply.Detail);
            Message(reply.Ok ? Ui.T("Доступ к памяти открыт") : BenchNames.State(reply.State), !reply.Ok, reply.Ok ? "unlock" : StatusShape(reply.State), reply.Detail);
            if (sheetKind == "device") DevicePage(d);
            if (sheetKind == "diagnostics") UpdateDeviceStatus(d.Key);
        }
        catch (Exception e) { if (!closed) Message(e.GetBaseException().Message, true); }
        finally
        {
            tx = false;
            if (!closed) { Refresh(false); if (pendingOff) { pendingOff = false; Transmit("stop"); } }
        }
    }

    private void DevicePage(BenchDevice d)
    {
        ShowSheet("device", d.DisplayName);
        if (!d.Ready) Line(BenchNames.State(d.Health) + " · " + d.DisplayDetail, Ink.Error);
        if (d.Adapter == "native" && d.RequiresMemoryAccess && d.Ready)
        {
            if (!memory.Connected) rows.Children.Add(Tool("locked", Ui.T("Открыть доступ к памяти"), Ui.T("Одно подтверждение Windows до закрытия Blackout"), () => UnlockMemory(d)));
            else Line(Ui.T("Доступ к памяти открыт до закрытия Blackout."), BenchGlyph.Confirmed);
        }
        foreach (var z in d.Zones)
        {
            var link = ZoneLink(d, z);
            var zone = z;
            string capabilities = zone.Format + (zone.Individual ? " · " + zone.LedCount + Ui.T(" адресных LED") : "") + " · " + String.Join(" / ", zone.Modes.Select(m => m.Name ?? BenchNames.Mode(m.Id)));
            var b = Tool(BenchGlyph.Role(zone.Role), d.DisplayZone(zone), capabilities, () => { if (link != null) OpenLink(link); });
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.MinHeight = 42;
            b.IsEnabled = d.Ready && link != null;
            ToolTipService.SetShowOnDisabled(b, true);
            rows.Children.Add(b);
        }
        var detail = new StackPanel { Visibility = Visibility.Collapsed };
        var inspect = Tool("info", Ui.T("Возможности и идентификатор"), Ui.T("Показать или свернуть технические сведения"), () =>
            detail.Visibility = detail.Visibility == Visibility.Collapsed ? Visibility.Visible : Visibility.Collapsed);
        rows.Children.Add(inspect);
        foreach (string line in new[] { d.Adapter + " · " + d.Key, d.DisplayDetail }.Concat(d.Zones.Select(z => d.DisplayZone(z) + " · " + z.Format + " · " + String.Join(" / ", z.Modes.Select(m => m.Name ?? BenchNames.Mode(m.Id))))))
        {
            var text = Ink.Label(line, 12, Ink.Soft); text.TextWrapping = TextWrapping.Wrap; text.Margin = new Thickness(8,2,5,3); detail.Children.Add(text);
        }
        rows.Children.Add(detail);
        if (Hub != null && d.Health != "unknown") rows.Children.Add(Tool("refresh", Ui.T("Проверить связь"), Ui.T("Получить ответ этого устройства"), async () =>
        {
            var host = panel;
            var reply = await Hub.Call(Hub.Drivers[d.Adapter], new AdapterRequest { Device = d.Id, Op = "health_check" });
            if (closed) return;
            Record(d.DisplayName + " · " + BenchNames.State(reply.State) + " · " + reply.Detail);
            if (host == panel && sheetKind == "device") Line(reply.Detail, reply.Ok ? Ink.Soft : Ink.Error);
        }));
    }
}
