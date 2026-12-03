// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

internal sealed partial class BenchWindow
{
    private bool fanAccessReady,fanAccessBusy,boardAccessReady;
    private BoardCoolingProfile boardProfile;

    private void CoolingAccessPage()
    {
        ShowSheet("fan-access",Ui.T("Доступ к вентиляторам"));
        if(simulation)
        {
            Line(Ui.T("В симуляторе доступны все режимы охлаждения."));
            return;
        }
        Line(fanAccessReady?Ui.T("Доступ настроен. Blackout подключает управление только по запросу."):
            Ui.T("Для драйверов с ограничением записи Windows попросит подтвердить доступ один раз."));
        Line(Ui.T("При закрытии Blackout управление возвращается драйверу."));
        if(!fanAccessReady)
            Item(Ui.T("Разрешить управление"),Ui.T("Одно подтверждение Windows"),()=>ChangeFanAccess(true)).IsEnabled=!fanAccessBusy;
        else
        {
            if(boardProfile!=null&&!boardAccessReady)
                Item(Ui.T("Подключить вентиляторы платы"),boardProfile.Product,()=>ChangeFanAccess(true)).IsEnabled=
                    !fanAccessBusy && (heat==null || !heat.Managed);
            Item(Ui.T("Убрать разрешение"),Ui.T("Показания останутся доступны"),()=>ChangeFanAccess(false)).IsEnabled=
                !fanAccessBusy && (heat==null || !heat.Managed);
        }
        MenuRow("fan",Ui.T("Вентиляторы"),Ui.T("Открыть вентиляторы"),OpenFans);
    }

    private async void ChangeFanAccess(bool enable)
    {
        if(simulation || proof || fanAccessBusy || fanCommandBusy || heat!=null && heat.Managed)return;
        fanAccessBusy=true;
        string previous=sheetKind;
        try
        {
            if(coolingPipe!=null)
            {
                coolingGeneration++;thermalBusy=false;fanCommandBusy=false;queuedCooling=null;
                coolingPipe.Dispose();coolingPipe=null;
            }
            if(previous=="fan-access")CoolingAccessPage();
            bool changed=await CoolingAccess.ChangeGrant(new WindowInteropHelper(this).Handle,enable);
            if(closed)return;
            fanAccessReady=CoolingAccess.Installed();
            boardAccessReady=boardProfile!=null&&CoolingAccess.BoardInstalled();
            if(!changed)
            {
                Message(Ui.T("Windows не обновила доступ к охлаждению."),true);
                return;
            }
            thermalNotice=null;
            if(coolingPipe!=null && (heat==null || !heat.Managed)){coolingPipe.Dispose();coolingPipe=null;}
            Message(enable?Ui.T("Управление вентиляторами разрешено"):Ui.T("Разрешение снято"));
            if(previous=="fan" && sheetKind=="fan")FanPage(fanPageId);
        }
        catch(Win32Exception e)
        {
            if(!closed)
            {
                if(e.NativeErrorCode==1223)Message(Ui.T("Подтверждение Windows отменено."),true);
                else Message(Ui.T("Windows не обновила доступ к охлаждению."),true);
            }
        }
        finally
        {
            fanAccessBusy=false;
            if(!closed && sheetKind=="fan-access")CoolingAccessPage();
            else if(!closed)RefreshThermalPage();
            if(!closed)UpdateCooling(new CoolingCommand());
        }
    }
}
