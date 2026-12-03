// SPDX-License-Identifier: GPL-2.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

internal sealed partial class BenchWindow
{
    private void SettingsPage()
    {
        ShowSheet("settings",Ui.T("Настройки"));
        MenuRow("tune",Ui.T("Язык, масштаб и движение"),Ui.T("Настроить язык, масштаб и анимации"),InterfaceOptions);
        MenuRow(flat?"flat":"cube",Ui.T("Вид и графика"),Ui.T("Переключить 2D и 3D, настроить качество"),ViewOptions);
        MenuRow("adapters",Ui.T("Адаптеры и привязки"),Ui.T("Устройства, источники и привязки"),AdvancedMenu);
        MenuRow("locked",Ui.T("Доступ к вентиляторам"),Ui.T("Разрешить регулировку оборотов"),CoolingAccessPage);
        MenuRow("flat",simulation?Ui.T("Вернуться к оборудованию"):Ui.T("Открыть симулятор"),
            Ui.T("Сменить стенд"),()=>Connect(!simulation),false);
    }

    private void InterfaceOptions()
    {
        ShowSheet("interface",Ui.T("Язык, масштаб и движение"));
        var language=new DockPanel {Margin=new Thickness(5,1,0,2)};
        var choices=MenuLanguages();
        DockPanel.SetDock(choices,Dock.Right);language.Children.Add(choices);
        language.Children.Add(Ink.Label(Ui.T("Язык"),12,Ink.Soft));
        rows.Children.Add(language);

        var scaleRow=new DockPanel { Margin=new Thickness(5,1,0,2) };
        var more=Tool("plus","",Ui.T("Увеличить интерфейс"),()=>SetUiScale(scale+5));
        var less=Tool("minus","",Ui.T("Уменьшить интерфейс"),()=>SetUiScale(scale-5));
        more.IsEnabled=scale<150;less.IsEnabled=scale>75;
        DockPanel.SetDock(more,Dock.Right);scaleRow.Children.Add(more);
        var value=Ink.Key(scale+"%",Ui.T("Вернуть масштаб 100%"),()=>SetUiScale(100));
        value.BorderBrush=Ink.Line;
        DockPanel.SetDock(value,Dock.Right);scaleRow.Children.Add(value);
        DockPanel.SetDock(less,Dock.Right);scaleRow.Children.Add(less);
        scaleRow.Children.Add(Ink.Label(Ui.T("Масштаб интерфейса"),12,Ink.Soft));rows.Children.Add(scaleRow);

        ChoiceStrip(Ui.T("Движение"),new[]{Ui.T("Обычное"),Ui.T("Уменьшенное")},
            new[]{Ui.T("Плавные переходы"),Ui.T("Статические переходы и предпросмотр эффектов")},reduce?1:0,
            i=>{reduce=i==1;if(!proof)LocalState.WriteInt("BenchReduce",reduce?1:0);Animation();InterfaceOptions();});
    }

    private void SetUiScale(int value)
    {
        scale=(int)Ink.Fit(value,75,150);
        root.LayoutTransform=new ScaleTransform(scale/100d,scale/100d);
        if(!proof)LocalState.WriteInt("BenchScale",scale);
        InterfaceOptions();
    }
}
