// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

internal sealed partial class BenchWindow
{
    private BenchProfile removedScene;
    private int removedSceneIndex;

    private void SceneLibraryPage()
    {
        ShowSheet("scene-library",Ui.T("Библиотека сцен"));
        var ordering=new WrapPanel{Margin=new Thickness(0,0,0,7)};
        var left=Tool("prev","",Ui.T("Переместить сцену влево"),()=>MoveScene(-1));
        var right=Tool("next","",Ui.T("Переместить сцену вправо"),()=>MoveScene(1));
        left.IsEnabled=filmIndex>0;right.IsEnabled=filmIndex<reels.Count-1;
        ordering.Children.Add(left);ordering.Children.Add(right);
        var remove=Tool("close",Ui.T("Убрать сцену"),Ui.T("Убрать текущую сцену из ленты"),RemoveScene);
        remove.IsEnabled=reels.Count>1;
        ordering.Children.Add(remove);
        if(removedScene!=null)
        {
            var restore=Tool("undo",Ui.T("Вернуть сцену"),Ui.T("Вернуть убранную сцену"),RestoreScene);
            restore.IsEnabled=reels.Count<SceneLibrary.MaximumScenes;ordering.Children.Add(restore);
        }
        rows.Children.Add(ordering);
        Line(Session.Profile.DisplayName+" · "+(filmIndex+1)+" / "+reels.Count);
        MenuRow("export",Ui.T("Экспортировать ленту…"),Ui.T("Сохранить все сцены одним файлом"),ExportSceneLibrary);
        MenuRow("import",Ui.T("Добавить из файла…"),Ui.T("Просмотреть и добавить сцены из библиотеки"),ImportSceneLibrary);
    }

    private List<BenchProfile> SceneLibrarySnapshot()
    {
        return reels.Select((scene,i)=>(i==filmIndex?Session.Profile:scene).Copy()).ToList();
    }

    private async void ExportSceneLibrary()
    {
        var dialog=new SaveFileDialog{Title=Ui.T("Экспортировать ленту…"),Filter=Ui.T("Библиотека Blackout|*.blackout-reel"),
            DefaultExt=".blackout-reel",FileName="Blackout-scenes"};
        if(dialog.ShowDialog(this)!=true)return;
        var snapshot=new SceneLibrary{Scenes=SceneLibrarySnapshot()};
        try
        {
            await Task.Run(()=>snapshot.Save(dialog.FileName));
            if(!closed)Message(Ui.T("Лента экспортирована"),false,"sent");
        }
        catch(Exception e){if(!closed)Message(e.GetBaseException().Message,true);}
    }

    private async void ImportSceneLibrary()
    {
        var dialog=new OpenFileDialog{Title=Ui.T("Добавить из файла…"),Filter=Ui.T("Библиотека Blackout|*.blackout-reel")};
        if(dialog.ShowDialog(this)!=true)return;
        int ticket=generation;
        try
        {
            var library=await Task.Run(()=>SceneLibrary.Load(dialog.FileName));
            if(!closed && ticket==generation)PreviewSceneMerge(library);
        }
        catch(Exception e){if(!closed && ticket==generation)Message(e.GetBaseException().Message,true);}
    }

    private void PreviewSceneMerge(SceneLibrary library)
    {
        var snapshot=SceneLibrarySnapshot();
        var merge=library.Plan(snapshot);
        bool slots=merge.Add.Count+snapshot.Count<=SceneLibrary.MaximumScenes;
        bool fits=slots && FitsSceneLibrary(snapshot,merge);
        ShowSheet("scene-merge",Ui.T("Сцены к добавлению"));
        var add=Tool("import",Ui.T("Добавить сцены"),Ui.T("Добавить все сцены из предпросмотра"),()=>AddSceneLibrary(library));
        add.BorderBrush=Ink.Mark;add.HorizontalAlignment=HorizontalAlignment.Left;
        add.IsEnabled=merge.Add.Count>0 && fits;
        DockPanel.SetDock(add,Dock.Top);panel.Children.Insert(panel.Children.Count-1,add);
        Line(String.Format(CultureInfo.CurrentUICulture,Ui.T("Новых сцен {0} · Совпадений {1}"),merge.Add.Count,merge.Duplicates));
        if(!slots)
            Line(String.Format(CultureInfo.CurrentUICulture,Ui.T("В ленте свободно мест: {0}"),Math.Max(0,SceneLibrary.MaximumScenes-reels.Count)),Ink.Error);
        else if(!fits)Line(Ui.T("Библиотека превышает 24 МБ."),Ink.Error);
        foreach(var scene in merge.Add)Line(scene.DisplayName);
    }

    private void AddSceneLibrary(SceneLibrary library)
    {
        var snapshot=SceneLibrarySnapshot();
        var merge=library.Plan(snapshot);
        if(merge.Add.Count==0 || !FitsSceneLibrary(snapshot,merge)){PreviewSceneMerge(library);return;}
        reels.AddRange(merge.Add);
        CloseSheet();RebuildFilm();Edited(false);
        Message(String.Format(CultureInfo.CurrentUICulture,Ui.T("Добавлено сцен: {0}"),merge.Add.Count),false,"sent");
    }

    private static bool FitsSceneLibrary(List<BenchProfile> current,SceneLibrary.Merge merge)
    {
        return current.Count+merge.Add.Count<=SceneLibrary.MaximumScenes &&
            BenchJson.Bytes(current.Concat(merge.Add).ToList()).Length<=SceneLibrary.MaximumBytes;
    }

    private void MoveScene(int direction)
    {
        int next=filmIndex+direction;
        if(next<0 || next>=reels.Count)return;
        reels.RemoveAt(filmIndex);reels.Insert(next,Session.Profile.Copy());filmIndex=next;
        RebuildFilm();Edited(false);SceneLibraryPage();
    }

    private void RemoveScene()
    {
        if(reels.Count<2)return;
        removedScene=Session.Profile.Copy();removedSceneIndex=filmIndex;
        reels.RemoveAt(filmIndex);
        filmIndex=Math.Min(filmIndex,reels.Count-1);
        CancelRoute();viewingSent=false;
        Session.Open(reels[filmIndex]);
        Session.ForgetSceneHistory(removedScene.Name);
        CloseLens();
        RebuildFilm();Edited(false);SceneLibraryPage();
    }

    private void RestoreScene()
    {
        if(removedScene==null || reels.Count>=SceneLibrary.MaximumScenes)return;
        var library=new SceneLibrary{Scenes=new List<BenchProfile>{removedScene}};
        var candidate=library.Plan(SceneLibrarySnapshot()).Add.FirstOrDefault();
        if(candidate!=null)
        {
            int index=Math.Min(reels.Count,removedSceneIndex);
            reels.Insert(index,candidate);
            if(index<=filmIndex)filmIndex++;
        }
        removedScene=null;RebuildFilm();Edited(false);SceneLibraryPage();
    }
}
