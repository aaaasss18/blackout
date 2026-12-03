// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;

internal sealed class RigView : Grid
{
    internal struct CameraPose
    {
        internal double Yaw, Pitch, Scale;
        internal Vector3D Pan;
    }
    internal CameraPose Pose { get { return new CameraPose { Yaw=yaw, Pitch=pitch, Scale=scale, Pan=pan }; } }
    internal void RestorePose(CameraPose pose)
    {
        tween = false; yaw = pose.Yaw; pitch = Clamp(pose.Pitch,-90,90); scale = Clamp(pose.Scale,.62,2.35);
        pan=BoundPan(pose.Pan);
        PositionCamera(); Schedule();
    }
    private readonly RigMesh rig;
    private readonly Viewport3D viewport = new Viewport3D { ClipToBounds = false, IsHitTestVisible=false };
    private readonly ModelVisual3D subject=new ModelVisual3D();
    private readonly OrthographicCamera camera = new OrthographicCamera { UpDirection = new Vector3D(0,1,0), NearPlaneDistance = .1, FarPlaneDistance = 55 };
    private readonly Canvas overlay = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Canvas ground = new Canvas { IsHitTestVisible=false };
    private readonly Ellipse shadow = new Ellipse();
    private readonly MatrixTransform shadowTransform = new MatrixTransform();
    private readonly Polyline line = new Polyline { Stroke=Ink.B("#A5B0B5"), StrokeThickness=1, Opacity=.82 };
    private readonly Ellipse pin = new Ellipse { Width=7,Height=7, Fill=Brushes.White, Stroke=Ink.B("#202428"),StrokeThickness=1.5 };
    private readonly TextBlock label = new TextBlock { Foreground=Brushes.White,FontSize=11,FontWeight=FontWeights.SemiBold };
    private readonly Border tag;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly int quality;
    private static readonly Point3D center = new Point3D(0,-.15,0);
    private Vector3D pan, fromPan, toPan;
    private Point3D Target { get { return center+pan; } }
    private Vector3D viewRight,viewUp;
    private double pixelScale;
    private StudioScene scene;
    private RigZone selected;
    private ExternalDevice external;
    private bool IsSample { get { return external!=null && !external.Position.HasValue; } }
    private bool motion = true, active, pressed, dragged, tween, opening, sceneDynamic, rendering, hasFanMotion;
    private FanReading[][] fanReadings = new FanReading[4][];
    private long lastFanFrame, lastFanRender;
    private double lastComposition, nextFrame, fanExposure;
    private double split,splitFrom,splitTo,splitStart;
    private double yaw=29,pitch=17,scale=1,fromYaw,fromPitch,fromScale,toYaw,toPitch,toScale,startTime;
    private Point down, previous;
    private MouseButton dragButton;
    private FanPart? dragFan, hotFan;
    private bool rotorDrag;
    private double spinAt;
    private long hoverAt;
    private byte[] currentImage;
    private int currentRotation=-1;
    private ImageSource texture;
    internal event Action<RigZone> Pick;
    internal event Action<FanPart> FanPicked;
    internal event Action<FanPart?> FanHover;
    internal event Action<RigZone?> Hover;
    internal event Action<int> ZoomChanged;
    internal event Action<double> AngleChanged;
    internal event Action Projected;
    internal bool ShowTag=true;
    internal bool FanTool;
    internal bool SpinPreviewActive {get{return rig.HasDemo;}}
    internal bool Animating {get{return rendering;}}
    internal DictionaryPixels PixelPreview;
    internal Func<RigZone,ModeCaps> PreviewCapabilities;

    internal RigView(int quality=1)
    {
        this.quality=quality;
        rig=new RigMesh(quality);
        Background=Brushes.Transparent;
        Focusable=true; ClipToBounds=true; Cursor=Cursors.Hand;
        Relabel();
        var lights=new Model3DGroup();
        lights.Children.Add(new AmbientLight(quality==2?Color.FromRgb(107,110,115):Color.FromRgb(124,127,132)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(250,249,246),new Vector3D(-.57,-1,-.86)));
        if(quality>0)lights.Children.Add(new DirectionalLight(Color.FromRgb(122,138,154),new Vector3D(.6,-.21,.62)));
        if(quality==2)lights.Children.Add(new DirectionalLight(Color.FromRgb(133,142,150),new Vector3D(.45,.38,-.72)));
        lights.Freeze();
        viewport.Camera=camera;
        viewport.Children.Add(new ModelVisual3D { Content=lights });
        subject.Content=rig.Model;viewport.Children.Add(subject);
        var shade=new RadialGradientBrush();
        shade.GradientStops.Add(new GradientStop(Color.FromArgb(195,0,0,0),0));
        shade.GradientStops.Add(new GradientStop(Color.FromArgb(92,0,0,0),.53));
        shade.GradientStops.Add(new GradientStop(Color.FromArgb(0,0,0,0),1));
        shadow.Width=shadow.Height=1;
        shadow.RenderTransform=shadowTransform;
        shadow.Fill=shade;ground.Children.Add(shadow);
        Children.Add(ground); Children.Add(viewport); Children.Add(overlay);
        tag=new Border { Child=label,Background=Ink.B("#ED141617"),BorderBrush=Ink.B("#62686B"),
            BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(4),Padding=new Thickness(7,3,7,4) };
        overlay.Children.Add(line); overlay.Children.Add(pin); overlay.Children.Add(tag);
        SizeChanged+=(s,e)=>PositionCamera();
        Loaded+=(s,e)=>Schedule();
        IsVisibleChanged+=(s,e)=>Schedule();
        Unloaded+=(s,e)=>ListenForFrames(false);
        MouseDown+=(s,e)=>
        {
            if(pressed || e.ChangedButton!=MouseButton.Left && e.ChangedButton!=MouseButton.Middle)return;
            dragButton=e.ChangedButton;
            Focus(); down=previous=e.GetPosition(this);
            dragFan=FanTool && dragButton==MouseButton.Left?FanAt(down):null;
            pressed=true;dragged=false;tween=false;CaptureMouse();e.Handled=true;
        };
        MouseMove+=(s,e)=>
        {
            if(!pressed)
            {
                if(clock.ElapsedMilliseconds-hoverAt>=40)
                {
                    hoverAt=clock.ElapsedMilliseconds;
                    FanPart? fan;
                    var zone=ZoneAt(e.GetPosition(viewport),out fan);
                    SetHotFan(FanTool?fan:null);
                    if(Hover!=null)Hover(fan.HasValue && FanTool?null:zone);
                }
                return;
            }
            Point now=e.GetPosition(this);
            if(!dragged && (now-down).Length<4) return;
            dragged=true;
            Vector delta=now-previous;
            if(dragFan.HasValue)
            {
                var fan=dragFan.Value;
                double time=clock.Elapsed.TotalSeconds;
                var hub=ProjectFan(fan);
                if(!rotorDrag){rotorDrag=true;rig.BeginFan(fan);spinAt=time-.02;}
                Vector a=previous-hub,b=now-hub;
                double turn=a.Length<8 || b.Length<8?(delta.X-delta.Y)*1.15:
                    Math.IEEERemainder((Math.Atan2(b.Y,b.X)-Math.Atan2(a.Y,a.X))*180/Math.PI,360);
                double side=Vector3D.DotProduct(rig.FanAxis(fan),-camera.LookDirection);
                rig.MoveFan(fan,Math.Max(-64,Math.Min(64,turn))*(side>=0?-1:1),Math.Max(.012,time-spinAt));
                spinAt=time;previous=now;Schedule();e.Handled=true;return;
            }
            if(dragButton==MouseButton.Middle && pixelScale>0)
                pan=BoundPan(pan+(-delta.X*viewRight+delta.Y*viewUp)/pixelScale);
            else
            {
                yaw-=delta.X*.44;
                pitch=Clamp(pitch+delta.Y*.38,-90,90);
            }
            previous=now; PositionCamera(); e.Handled=true;
        };
        MouseLeave+=(s,e)=>{SetHotFan(null);if(Hover!=null)Hover(null);};
        LostMouseCapture+=(s,e)=>{pressed=false;EndRotorDrag();};
        MouseUp+=(s,e)=>
        {
            if(!pressed || e.ChangedButton!=dragButton) return;
            Point at=e.GetPosition(viewport);pressed=false;EndRotorDrag();ReleaseMouseCapture();
            if(!dragged && dragButton==MouseButton.Left) PickAt(at);
            e.Handled=true;
        };
        PreviewMouseWheel+=(s,e)=> { ZoomAt(e.GetPosition(this),Math.Pow(1.12,e.Delta/120.0)); e.Handled=true; };
        KeyDown+=(s,e)=>
        {
            switch(e.Key)
            {
                case Key.Left: Orbit(-12,0); break;
                case Key.Right: Orbit(12,0); break;
                case Key.Up: Orbit(0,9); break;
                case Key.Down: Orbit(0,-9); break;
                case Key.Add: case Key.OemPlus: Zoom(1.15); break;
                case Key.Subtract: case Key.OemMinus: Zoom(1/1.15); break;
                case Key.Home: Reset(); break;
                default:return;
            }
            e.Handled=true;
        };
        PositionCamera();
    }
    private static double Clamp(double val,double low,double high) { return Math.Max(low,Math.Min(val,high)); }
    private void SetHotFan(FanPart? fan)
    {
        if(Nullable.Equals(hotFan,fan))return;
        hotFan=fan;Cursor=fan.HasValue?Cursors.ScrollAll:Cursors.Hand;
        if(FanHover!=null)FanHover(fan);
    }
    private void EndRotorDrag()
    {
        if(rotorDrag && dragFan.HasValue)
            rig.EndFan(dragFan.Value,motion&&active,clock.Elapsed.TotalSeconds-spinAt);
        rotorDrag=false;dragFan=null;Schedule();
    }

    internal void ShowFan(FanPart fan)
    {
        double yaw=29,pitch=18;
        switch(fan.Bank)
        {
            case FanBank.Intake: yaw=78;pitch=14;break;
            case FanBank.Radiator: yaw=18;pitch=-32;break;
            case FanBank.Graphics: yaw=-19;pitch=-34;break;
            case FanBank.Exhaust: yaw=-82;pitch=15;break;
        }
        AnimateCamera(yaw,pitch,1.22,BoundPan((rig.FanCenter(fan)-center)*.65));
    }
    internal void PreviewFan(FanPart fan)
    {
        if(IsSample)return;
        rig.PreviewFan(fan,motion&&active);
        Schedule();
    }
    internal void CancelFanPreview()
    {
        rig.CancelVisualFanTests();SetHotFan(null);Schedule();
    }
    internal void Relabel()
    {
        AutomationProperties.SetName(this,Ui.T("Модель ПК. Левая кнопка вращает, средняя сдвигает, колесо приближает точку под курсором."));
    }
    internal int ZoomPercent { get { return (int)Math.Round(scale*100); } }
    internal void Orbit(double dx,double dy) { AnimateCamera(yaw+dx,Clamp(pitch+dy,-90,90),scale); }
    internal void Reset() { AnimateCamera(29,17,1,new Vector3D()); }
    internal void Side() { AnimateCamera(0,0,1.02,new Vector3D()); }
    internal void Face(double azimuth,double elevation) { AnimateCamera(azimuth,elevation,1,new Vector3D()); }
    internal void SetAzimuth(double angle) { AnimateCamera(angle,pitch,scale); }
    internal void Zoom(double factor)
    {
        ZoomAt(new Point(ActualWidth/2,ActualHeight/2),factor);
    }
    internal void ZoomAt(Point anchor,double factor)
    {
        // Precision wheels already supply a stream of deltas, just like a drag.
        // Restarting a timed camera move for each delta used to starve its first frames.
        double next = Clamp(scale * factor, .62, 2.35);
        if (next == scale && !tween) return;
        if(pixelScale>0)
        {
            var displacement=(anchor.X-ActualWidth/2)*viewRight+(ActualHeight/2-anchor.Y)*viewUp;
            pan=BoundPan(pan+displacement*((1-scale/next)/pixelScale));
        }
        tween = false;
        scale = next;
        PositionCamera();
        Schedule();
    }
    internal void FocusPart(RigZone zone)
    {
        double around=Math.IEEERemainder(yaw,360);
        if(Math.Abs(around)>85 || Math.Abs(pitch)>63) {around=22;AnimateCamera(around,14,1.76,rig.Anchor(zone)-center);}
        else AnimateCamera(around,pitch,Math.Max(1.76,scale),rig.Anchor(zone)-center);
    }
    internal void Recall(CameraPose pose)
    {
        AnimateCamera(pose.Yaw,Clamp(pose.Pitch,-90,90),Clamp(pose.Scale,.62,2.35),BoundPan(pose.Pan));
    }
    private static Vector3D BoundPan(Vector3D v)
    {
        return v.LengthSquared<=16?v:v*(4/v.Length);
    }
    internal void Separate(bool on)
    {
        splitFrom=split;splitTo=on?1:0;splitStart=clock.Elapsed.TotalSeconds;
        opening=motion && active && IsVisible;
        if(!opening) { split=splitTo;rig.Separate(split);PositionCamera(); }
        Schedule();
    }
    private void AnimateCamera(double angle,double elevation,double zoom,Vector3D? offset=null)
    {
        double arc=((angle-yaw)%360+540)%360-180;
        fromYaw=yaw; fromPitch=pitch; fromScale=scale; toYaw=yaw+arc; toPitch=elevation; toScale=zoom;
        fromPan=pan;toPan=offset??pan;
        startTime=clock.Elapsed.TotalSeconds;
        tween=motion && active && IsVisible;
        if(!tween) { yaw=toYaw; pitch=toPitch; scale=toScale;pan=toPan; PositionCamera(); }
        else nextFrame=-1;
        Schedule();
    }
    internal void Activate(bool value,bool animate)
    {
        bool nextMotion=animate && SystemParameters.ClientAreaAnimation;
        if(active==value && motion==nextMotion) return;
        active=value; motion=nextMotion;
        if(!motion)rig.CancelVisualFanTests();
        if(!active || !motion)
        {
            if(tween) { yaw=toYaw; pitch=toPitch; scale=toScale;pan=toPan; PositionCamera(); }
            tween=false;
            if(opening) { opening=false;split=splitTo;rig.Separate(split);PositionCamera(); }
        }
        if(scene!=null) Recolor(true);
        Schedule();
    }
    internal void Update(StudioScene value,RigZone zone,ExternalDevice device)
    {
        scene=value; selected=zone;external=device; sceneDynamic=scene.Styles.Any(s=>Rig.Dynamic(s.Mode));
        Model3DGroup targetModel=IsSample?rig.Sample:rig.Model;
        bool modelChanged=subject.Content!=targetModel;
        if(modelChanged) subject.Content=targetModel;
        LightStyle screen=scene[RigZone.Screen];
        if(screen.Mode==LightMode.Picture && (currentRotation!=screen.Rotation || currentImage!=scene.Image))
        {
            using(var stream=new MemoryStream(P22Picture.SceneFrame(screen,scene.Image)))
            {
                var bitmap=new BitmapImage(); bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;
                bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze(); texture=bitmap;
            }
            currentImage=scene.Image; currentRotation=screen.Rotation;
        }
        rig.SetScreen(screen.Mode==LightMode.Picture,texture,screen.Level);
        Recolor(true);
        if(ShowTag || modelChanged)PositionCamera();
        Schedule();
    }
    private void Schedule()
    {
        bool fans=!IsSample && (hasFanMotion || rig.FansCoasting);
        ListenForFrames(WantsFrames(active,motion,IsVisible,tween||opening,sceneDynamic||fans));
    }
    internal static bool WantsFrames(bool active,bool motion,bool visible,bool cameraMoving,bool effect){return active&&motion&&visible&&(cameraMoving||effect);}
    private void ListenForFrames(bool on)
    {
        if(rendering==on)return;
        rendering=on;
        if(on)
        {
            lastFanFrame=lastFanRender=Stopwatch.GetTimestamp();lastComposition=nextFrame=-1;fanExposure=0;
            CompositionTarget.Rendering+=OnRendering;
        }
        else CompositionTarget.Rendering-=OnRendering;
    }
    private void OnRendering(object sender,EventArgs args)
    {
        var frame=args as RenderingEventArgs;
        if(frame==null)return;
        double stamp=frame.RenderingTime.TotalSeconds;
        if(stamp==lastComposition)return;
        lastComposition=stamp;
        double period=1d/FrameRate(quality,tween||opening,hasFanMotion||rig.FansCoasting);
        if(nextFrame>stamp+.0015)return;
        nextFrame=nextFrame<stamp-period?stamp+period:nextFrame+period;
        Frame();
    }
    internal static int FrameRate(int quality,bool cameraMoving,bool fansMoving)
    {
        if(cameraMoving || quality==2 || (quality==1 && fansMoving))return 60;
        return quality==1 || fansMoving?30:18;
    }
    private void Frame()
    {
        bool projected=tween||opening;
        if(opening)
        {
            double t=Clamp((clock.Elapsed.TotalSeconds-splitStart)/.44,0,1);
            split=splitFrom+(splitTo-splitFrom)*t*t*(3-2*t);
            rig.Separate(split);
            if(t>=1) opening=false;
        }
        if(tween)
        {
            double t=Clamp((clock.Elapsed.TotalSeconds-startTime)/.28,0,1), eased=1-Math.Pow(1-t,3);
            yaw=fromYaw+(toYaw-fromYaw)*eased; pitch=fromPitch+(toPitch-fromPitch)*eased; scale=fromScale+(toScale-fromScale)*eased;
            pan=fromPan+(toPan-fromPan)*eased;
            if(t>=1) tween=false;
        }
        if(projected)PositionCamera();
        if(sceneDynamic) Recolor(false);
        long timestamp=Stopwatch.GetTimestamp();
        fanExposure=(timestamp-lastFanRender)/(double)Stopwatch.Frequency;
        lastFanRender=timestamp;
        if(!IsSample && (hasFanMotion||rig.FansCoasting))AdvanceFans(timestamp);
        Schedule();
    }
    private void AdvanceFans(long timestamp)
    {
        double elapsed=(timestamp-lastFanFrame)/(double)Stopwatch.Frequency;
        lastFanFrame=timestamp;
        hasFanMotion=rig.TurnFans(fanReadings,elapsed,timestamp,fanExposure);
    }
    internal void FanReadings(FanReading[][] readings)
    {
        long timestamp=Stopwatch.GetTimestamp();
        bool changed=false;
        for(int bank=0;bank<readings.Length && !changed;bank++)
        {
            var next=readings[bank];
            var last=fanReadings[bank];
            int count=Math.Max(next==null?0:next.Length,last==null?0:last.Length);
            for(int rotor=0;rotor<count && !changed;rotor++)
                changed=FanSpeed(next,rotor,timestamp)!=FanSpeed(last,rotor,timestamp);
        }
        if(changed && !IsSample && rendering && (hasFanMotion||rig.FansCoasting))AdvanceFans(timestamp);
        fanReadings=readings;
        if(!changed)return;
        lastFanFrame=timestamp;
        hasFanMotion=rig.TurnFans(readings,0,timestamp);
        Schedule();
    }
    private static int FanSpeed(FanReading[] readings,int index,long time)
    {
        var sample=readings==null || index>=readings.Length?null:readings[index];
        return sample!=null && sample.Fresh(time)?sample.Rpm.Value:0;
    }
    private void Recolor(bool all)
    {
        double seconds=motion ? clock.Elapsed.TotalSeconds : .64;
        foreach(RigZone zone in Rig.Zones)
        {
            LightStyle s=scene[zone];
            if(!all && !Rig.Dynamic(s.Mode)) continue;
            bool custom=external!=null && zone==selected;
            var caps=PreviewCapabilities==null?null:PreviewCapabilities(zone);
            bool speedEnabled=caps!=null?caps.Speed:custom?external.HasSpeed(s.Mode):Rig.HasSpeed(zone,s.Mode);
            double speed=speedEnabled ? (s.Speed-1.0)/Math.Max(1,(caps!=null?caps.SpeedSteps:custom?external.MaxSpeed:Rig.MaxSpeed(zone))-1) : .5;
            double phase=seconds*(.22+speed*.78);
            bool reversed=s.Reverse && (caps!=null?caps.Direction:custom?external.CanReverse(s.Mode):Rig.CanReverse(zone,s.Mode));
            var rgb=Color.FromRgb(s.Red,s.Green,s.Blue);
            double baseLevel=(caps!=null?caps.Brightness:custom?external.HasLevel(s.Mode):Rig.HasLevel(zone,s.Mode))?s.Level/100.0:1;
            if(s.Mode==LightMode.Off)baseLevel=0;
            else if(s.Mode==LightMode.Breath)baseLevel*=.18+.82*(.5+.5*Math.Sin(phase*2*Math.PI));
            else if(s.Mode==LightMode.Flash)baseLevel*=phase%1<.5?1:.035;
            for(int i=0;i<4;i++)
            {
                int index=reversed ? 3-i : i;
                var color=rgb;
                double level=baseLevel;
                if(s.Mode==LightMode.Solid && PixelPreview!=null)color=PixelPreview(zone,i,color);
                if(s.Mode==LightMode.Rainbow)color=Hsv.ColorAt((phase*.37+index*.13)%1,.78,1);
                else if(s.Mode==LightMode.Chase)level*=.08+.92*Math.Max(0,Math.Cos(2*Math.PI*(phase-index*.20)));
                Color lit=Color.FromRgb((byte)(color.R*level),(byte)(color.G*level),(byte)(color.B*level));
                var brush=rig.Emit[(int)zone,i];
                if(brush.Color!=lit) brush.Color=lit;
            }
        }
    }
    private void PositionCamera()
    {
        double h=yaw*Math.PI/180, v=pitch*Math.PI/180;
        Vector3D dir=new Vector3D(Math.Sin(h)*Math.Cos(v),Math.Sin(v),Math.Cos(h)*Math.Cos(v));
        var right=viewRight=new Vector3D(Math.Cos(h),0,-Math.Sin(h));
        var up=viewUp=Vector3D.CrossProduct(dir,right);
        var target=Target;
        camera.Position=target+dir*11;camera.LookDirection=-dir;camera.UpDirection=up;
        camera.Width=Math.Max(6.15,6.05*(ActualWidth/Math.Max(1,ActualHeight)))/scale;
        pixelScale=ActualWidth/camera.Width;
        if(ZoomChanged!=null) ZoomChanged(ZoomPercent);
        if(AngleChanged!=null) AngleChanged(yaw);
        if(ActualWidth<1 || ActualHeight<1) return;
        if(!IsSample)rig.SetFanScale(pixelScale);
        double pixels=pixelScale;
        var floor=ProjectPoint(new Point3D(0,RigMesh.FloorY,0));
        double shadowWidth=4.9*pixels, shadowHeight=(.28+Math.Abs(Math.Sin(v))*.8)*pixels;
        shadowTransform.Matrix=new Matrix(shadowWidth,0,0,shadowHeight,floor.X-shadowWidth/2,floor.Y-shadowHeight/2);
        shadow.Opacity=IsSample?0:Clamp((pitch+4)/16,0,1);
        if(!ShowTag)
        {
            overlay.Visibility=Visibility.Collapsed;
            if(Projected!=null)Projected();
            return;
        }
        Point p=ProjectPoint(IsSample?new Point3D(-.75,0,.25):rig.Anchor(selected));
        label.Text=IsSample?Ui.T("Образец света"):external==null?Ui.T(Rig.Names[(int)selected]):external.Name;
        tag.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
        Size size=tag.DesiredSize;
        bool left=p.X<ActualWidth*.51;
        double reach=Clamp(ActualWidth*.135,37,95);
        double x=Clamp(left?p.X-reach-size.Width:p.X+reach,7,Math.Max(7,ActualWidth-size.Width-7));
        double y=Clamp(p.Y-36,4,Math.Max(4,ActualHeight-size.Height-4));
        bool inside=p.X>=0 && p.X<=ActualWidth && p.Y>=0 && p.Y<=ActualHeight;
        overlay.Visibility=inside && ShowTag?Visibility.Visible:Visibility.Hidden;
        Canvas.SetLeft(tag,x);Canvas.SetTop(tag,y);
        Canvas.SetLeft(pin,p.X-3.5);Canvas.SetTop(pin,p.Y-3.5);
        double end=left?x+size.Width:x, mid=y+size.Height/2;
        line.Points=new PointCollection { p,new Point(p.X+(left?-20:20),mid),new Point(end,mid) };
        if(Projected!=null)Projected();
    }
    internal delegate Color DictionaryPixels(RigZone zone,int section,Color original);
    internal Point Project(RigZone z)
    {return ProjectPoint(rig.Anchor(z));}
    internal Point ProjectFan(FanPart id)
    {return ProjectPoint(rig.FanCenter(id));}
    internal bool IsPartVisible(RigZone zone)
    {
        if(IsSample)return false;
        Point p=Project(zone);
        if(p.X<0 || p.X>ActualWidth || p.Y<0 || p.Y>ActualHeight)return false;
        FanPart? bank;
        return ZoneAt(p,out bank)==zone;
    }
    internal Rect BoundsOf(RigZone z)
    {
        Rect bounds=Rect.Empty;
        Rect3D b=rig.Bounds(z);if(b.IsEmpty)return bounds;
        for(int i=0;i<8;i++)bounds.Union(ProjectPoint(new Point3D(b.X+((i&1)==0?0:b.SizeX),b.Y+((i&2)==0?0:b.SizeY),b.Z+((i&4)==0?0:b.SizeZ))));
        return bounds;
    }
    private Point ProjectPoint(Point3D point)
    {
        var rel=point-Target;
        return new Point(ActualWidth/2+Vector3D.DotProduct(rel,viewRight)*pixelScale,ActualHeight/2-Vector3D.DotProduct(rel,viewUp)*pixelScale);
    }
    internal void PickAt(Point point)
    {
        FanPart? fan;
        var hit=ZoneAt(point,out fan);
        if(fan.HasValue && FanPicked!=null)FanPicked(fan.Value);
        else if(hit.HasValue && Pick!=null)Pick(hit.Value);
    }
    internal FanPart? FanAt(Point point)
    {
        FanPart? hit;
        ZoneAt(point,out hit);
        return hit;
    }
    private RigZone? ZoneAt(Point point,out FanPart? fan)
    {
        RigZone? hit=null; FanPart? cooling=null;
        VisualTreeHelper.HitTest(viewport,null,result=>
        {
            var ray=result as RayMeshGeometry3DHitTestResult; RigZone zone; FanPart found;
            if(ray!=null)
            {
                if(FanTool && rig.FanGrilles.Contains(ray.ModelHit))return HitTestResultBehavior.Continue;
                if(rig.FanPicking.TryGetValue(ray.ModelHit,out found))cooling=found;
                if(rig.Picking.TryGetValue(ray.ModelHit,out zone))hit=zone;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        },new PointHitTestParameters(point));fan=cooling;return hit;
    }
}
