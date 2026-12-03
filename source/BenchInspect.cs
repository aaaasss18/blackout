// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Media.Imaging;

[DataContract] internal sealed class ViewBookmark
{
    [DataMember] public double Yaw,Pitch,Scale,X,Y,Z;
    internal RigView.CameraPose Pose
    {
        get {return new RigView.CameraPose{Yaw=Yaw,Pitch=Pitch,Scale=Scale,Pan=new Vector3D(X,Y,Z)};}
    }
    internal bool Valid
    {
        get{return new[]{Yaw,Pitch,Scale,X,Y,Z}.All(v=>!Double.IsNaN(v)&&!Double.IsInfinity(v))
            && Math.Abs(Yaw)<=360 && Math.Abs(Pitch)<=90 && Scale>=.62 && Scale<=2.35 && Math.Abs(X)<=4 && Math.Abs(Y)<=4 && Math.Abs(Z)<=4;}
    }
    internal ViewBookmark() { }
    internal ViewBookmark(RigView.CameraPose pose)
    {
        Yaw=Math.IEEERemainder(pose.Yaw,360);Pitch=pose.Pitch;Scale=pose.Scale;X=pose.Pan.X;Y=pose.Pan.Y;Z=pose.Pan.Z;
    }
}

internal sealed partial class BenchWindow
{
    private bool viewingSent;
    private Border compareBadge;
    private Button exitCompare;
    private TextBlock compareText;
    private ViewBookmark bookmark;
    private string BookmarkPath{get{return Path.Combine(LocalState.Folder,"view-bookmark.json");}}

    private void SetupInspection()
    {
        compareText=Ink.Label("",12,Ink.Paper,true);
        compareText.Margin=new Thickness(9,0,5,0);
        compareText.TextTrimming=TextTrimming.CharacterEllipsis;
        exitCompare=Tool("compare",Ui.T("К черновику"),Ui.T("Вернуться к редактору сцены"),()=>ToggleSent(false));
        var row=new DockPanel();
        DockPanel.SetDock(exitCompare,Dock.Right);row.Children.Add(exitCompare);row.Children.Add(compareText);
        compareBadge=new Border {Child=row,BorderBrush=Ink.Mark,BorderThickness=new Thickness(0,1,0,0),Background=Ink.Panel,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(7,0,7,13),
            Visibility=Visibility.Collapsed};
        stage.Children.Add(compareBadge);
        if(proof)return;
        try
        {
            if(File.Exists(BookmarkPath)&&new FileInfo(BookmarkPath).Length<4096)
            {
                var value=BenchJson.Read<ViewBookmark>(File.ReadAllBytes(BookmarkPath));
                if(value!=null&&value.Valid)bookmark=value;
            }
        }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
        catch(SerializationException) { }
    }

    private BenchProfile DisplayedProfile()
    {
        if(!viewingSent)
        {
            compareBadge.Visibility=Visibility.Collapsed;
            return Session.Profile;
        }
        var snapshot=Session.SentPreview(Selected);
        if(snapshot.Lights.Count==0)
        {
            viewingSent=false;compareBadge.Visibility=Visibility.Collapsed;
            return Session.Profile;
        }
        compareText.Text=Ui.T("Передано")+" "+snapshot.Lights.Count+"/"+Session.Profile.Lights.Count;
        compareText.ToolTip=Ui.T("Видны только зоны с подтверждённой передачей в этом сеансе.");
        compareBadge.Visibility=Visibility.Visible;
        return snapshot;
    }

    private void ToggleSent(bool show)
    {
        CloseSheet();
        if(show)CloseLens();
        viewingSent=show;
        Refresh(false);
    }
    private void RelabelInspection()
    {
        BenchGlyph.On(exitCompare,"compare",Ui.T("К черновику"));
        BenchGlyph.Describe(exitCompare,Ui.T("Вернуться к редактору сцены"));
    }

    private void BookmarkCamera()
    {
        if(rig==null)return;
        bookmark=new ViewBookmark(rig.Pose);
        try
        {
            if(!proof)BenchJson.WriteFile(BookmarkPath,bookmark);
            Message(Ui.T("Ракурс сохранён"));
            CameraAngles();
        }
        catch(Exception e) {Message(e.GetBaseException().Message,true);}
    }

    private void InspectionAngles()
    {
        RigZone role;
        var selected=Session.Profile.Get(Selected);
        if(selected!=null && BenchNames.Role(selected.Role,out role))
        {
            var part=role;
            MenuRow("target",Ui.T("Приблизить выбранное"),selected.DisplayLabel,
                ()=>{CloseSheet();rig.FocusPart(part);},false);
        }
        var actions=new WrapPanel {Margin=new Thickness(0,5,0,0)};
        if(bookmark!=null)actions.Children.Add(Tool("pin",Ui.T("Мой ракурс"),Ui.T("Открыть сохранённый ракурс"),()=>
        {
            CloseSheet();if(rig!=null)rig.Recall(bookmark.Pose);
        }));
        actions.Children.Add(Tool("pin",Ui.T("Запомнить ракурс"),Ui.T("Сохранить положение и масштаб камеры"),BookmarkCamera));
        rows.Children.Add(actions);
    }

    private void PictureFit(byte[][] options)
    {
        ShowSheet("picture",Ui.T("Изображение на экран"));
        sheet.Width=354;
        var grid=new UniformGrid {Columns=2};
        rows.Children.Add(grid);
        for(int i=0;i<options.Length;i++)
        {
            int index=i;
            string caption=i==0?Ui.T("Заполнить экран"):Ui.T("Вписать целиком");
            BitmapImage picture;
            using(var stream=new MemoryStream(options[i]))
            {
                picture=new BitmapImage();
                picture.BeginInit();picture.StreamSource=stream;picture.CacheOption=BitmapCacheOption.OnLoad;
                picture.DecodePixelWidth=98;picture.EndInit();picture.Freeze();
            }
            var pick=Ink.Key("",caption,()=>
            {
                CloseSheet();
                Session.Checkpoint();
                Session.Profile.Image=Convert.ToBase64String(options[index]);
                Edited();
            });
            pick.Margin=new Thickness(1,2,4,1);pick.BorderBrush=Ink.Line;
            var content=new StackPanel();
            double width=stage.ActualHeight<245?52:76;
            var sample=new Image {Source=picture,Width=width,Height=width,Margin=new Thickness(0,4,0,7)};
            sample.Clip=new EllipseGeometry(new Point(width/2,width/2),width/2,width/2);
            content.Children.Add(sample);
            var label=Ink.Label(caption,12,Ink.Paper);label.TextWrapping=TextWrapping.Wrap;label.TextAlignment=TextAlignment.Center;
            content.Children.Add(label);
            pick.Content=content;
            grid.Children.Add(pick);
        }
    }
}
