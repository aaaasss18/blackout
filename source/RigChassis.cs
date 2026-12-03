// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Media3D;

internal enum FanBank { Intake, Radiator, Graphics, Exhaust }

internal sealed partial class RigMesh
{
    private readonly List<Loom> looms = new List<Loom>();
    internal readonly Dictionary<Model3D,FanPart> FanPicking=new Dictionary<Model3D,FanPart>();
    internal readonly HashSet<Model3D> FanGrilles=new HashSet<Model3D>();
    private readonly List<Rotor> rotors=new List<Rotor>();
    private MeshGeometry3D impeller, graphicsImpeller, smallImpeller, blurRing, fanMotor, hubMark;
    private Material bladeFinish;
    private sealed class Rotor
    {
        internal FanPart Part;
        internal Point3D Center;
        internal Vector3D Axis;
        internal int Owner;
        internal double Radius;
        internal RotorMotion Motion;
        internal GeometryModel3D BladeMesh, Shutter;
        internal MeshGeometry3D CloseGeometry;
        internal Material ShutterMaterial;
        internal bool Small;
        internal readonly AxisAngleRotation3D Rotation=new AxisAngleRotation3D(Z,0);
        internal readonly SolidColorBrush Blur=new SolidColorBrush(Color.FromRgb(77,85,88)) { Opacity=0 };
    }

    private void Exterior()
    {
        // Lower pan, intake louvers and feet share one mounting surface.
        Box(0,LowerRail-.026,0,4.02,.064,1.88,"frame");
        for(int i=0;i<(detail==0?8:16);i++) Box(-1.48+i*(detail==0?.196:.098),LowerRail-.061,0,.041,.012,1.05,"dark");
        foreach(double x in new[]{-1.74,1.74}) foreach(double z in new[]{-.71,.72})
            Tube(P(x,FloorY-.001,z),P(x,FloorY+.006,z),.060,"dark",None,10);
        // Folded top panel around the actual radiator opening.
        Box(0,1.993,.741,4,.034,.39,"skin");
        Box(0,1.993,-.79,4,.034,.30,"skin");
        foreach(double x in new[]{-1.93,1.93}) Box(x,1.993,-.045,.14,.034,1.20,"skin");
        // The closed side has a return flange, a stamped pull and captive screws.
        foreach(double y in new[]{LowerRail+.12,1.88}) Box(0,y,-1.000,3.82,.018,.015,"frame");
        foreach(double y in new[]{LowerRail+.20,1.81}) Tube(P(-1.89,y,-1.023),P(-1.89,y,-.986),.035,"satin",None,8);
        Box(-1.76,.23,-1.007,.065,.45,.026,"dark");
        for(int i=0;i<12;i++) Box(1.12+i*.058,DeckTop-.24,-1.004,.018,.25,.022,"dark");
        // Both intake rails overlap the bolt flanges on the three fan housings.
        foreach(double z in new[]{-.62,.60}) Box(1.986,.00,z,.07,3.95,.085,"skin");
        RearPanel(LowerRail+.045,-.69,-.925,.91);
        RearPanel(-.69,-.20,-.925,-.67); RearPanel(-.69,-.20,.77,.91);
        RearPanel(-.20,.40,-.925,.91);
        RearPanel(.40,1.60,-.925,-.395); RearPanel(.40,1.60,.805,.91);
        RearPanel(1.60,1.97,-.925,.91);
        // Folded mounting lips tie the square exhaust housing into the rear panel on all four sides.
        foreach(double side in new[]{-1d,1d})
        {
            Box(-2.010,1+side*.550,.205,.049,.105,1.204,"skin");
            Box(-2.010,1,.205+side*.550,.049,.995,.105,"skin");
        }
        Fan(P(-1.973,1.0,.205),-X,.51,FanBank.Exhaust);
        for(int i=1;i<=4;i++)
        {
            Ring(P(-2.063,1,.205),-X,.119*i,.010,"grille",None,24);
        }
        Box(-2.058,1,.205,.018,.020,1.034,"grille");
        Box(-2.058,1,.205,.018,1.034,.020,"grille");
        Box(-2.003,.94,-.662,.041,1.48,.405,"fin");
        foreach(double y in new[]{.47,.60,.73,1.12,1.25,1.38})RearPort(y,-.687,.078,.255,None);
        RearPort(.885,-.738,.122,.159,None);
        RearPort(.890,-.581,.050,.100,None);
        RearPort(1.500,-.744,.074,.127,None);
        foreach(double z in new[]{-.78,-.66,-.54})Tube(P(-2.039,.285,z),P(-2.077,.285,z),.035,"dark",None,8);
        for(int i=0;i<4;i++)
        {
            double cy=-.85-i*.18;
            Box(-2.012,cy,.05,.029,.13,1.37,"frame");
            for(int j=0;j<9;j++) Box(-2.032,cy,-.54+j*.143,.015,.045,.091,"dark");
        }
        double psu=(DeckTop+DeckBottom)/2;
        Box(-2.013,psu,-.01,.038,.42,1.62,"frame");
        RearPort(psu,.51,.225,.35,None);
        for(int i=0;i<8;i++) Box(-2.043,psu,-.72+i*.088,.025,.256,.031,"dark");
    }

    private void RearPanel(double y1,double y2,double z1,double z2)
    {
        Box(-1.989,(y1+y2)/2,(z1+z2)/2,.046,y2-y1,z2-z1,"skin");
    }
    private void RearPort(double y,double z,double height,double width,int part)
    {
        Box(-2.033,y,z,.035,height,width,"satin",part);
        Box(-2.054,y,z,.018,height*.73,width*.80,"dark",part);
        Box(-2.064,y-height*.16,z,.014,height*.16,width*.61,"fin",part);
    }
    private void RearGpuPorts(int part)
    {
        Box(-1.999,-.445,.05,.046,.465,1.435,"fin",part);
        for(int j=0;j<4;j++) VideoPort(-.40,-.48+j*.345,j==0,part);
        for(int j=0;j<8;j++) Box(-2.027,-.565,-.52+j*.15,.018,.055,.089,"dark",part);
    }
    private void VideoPort(double y,double z,bool hdmi,int part)
    {
        Box(-2.033,y,z,.031,.107,.228,"satin",part);
        const double x=-2.050, h=.035,w=.091;
        var face=Mesh("dark",part);
        Quad(face,P(x,y-h,z-w+(hdmi?.020:0)),P(x,y-h,z+w-.017),
            P(x,y+h,z+w),P(x,y+h,z-w));
        Box(-2.055,y-.012,z,.009,.014,.137,"pcb",part);
    }
    private void BoardPower(int part)
    {
        double x=BoardRight-.064;
        Box(x,.55,-.640,.120,.620,.167,"dark",part);
        Box(x-.017,.55,-.534,.136,.590,.106,"skin",part);
        if(detail>0)
            for(int i=0;i<12;i++)foreach(double side in new[]{-.030,.029})
                Box(x+side,.296+i*.045,-.478,.019,.021,.010,"dark",part);
        // The bundle runs beside the board into the cable channel, behind the tray.
        for(int i=0;i<(detail==0?3:5);i++)
        {
            double y=.34+.094*i;
            AddLoom(P(x+.008,y,-.480),P(1.019,y,-.425),P(1.280,y-.028,-.495),
                P(1.235,y-.08,-.806),.022,part,11,6);
        }
        Box(1.241,.52,-.816,.091,.641,.079,"rubber");
    }

    private void Fan(Point3D center,Vector3D normal,double radius,FanBank bank,int part=None)
    {
        Vector3D u,v; Axes(normal,out u,out v);
        bool graphics=bank==FanBank.Graphics;
        double side=graphics?.525:bank==FanBank.Radiator?.576:radius*1.12;
        Point3D back=center-normal*.042, front=center+normal*.063;
        FanHousing(back,front,u,v,radius,side,graphics,part);
        if(!graphics)FanBolts(front,normal,u,v,side);
        var stays=Mesh("frame",part,true);
        for(int i=0;i<4;i++)
        {
            double a=i*Tau/4+.23;
            Quad(stays,back+Rad(u,v,a+.19)*radius*.16,back+Rad(u,v,a+.03)*radius*.984,
                back+Rad(u,v,a-.035)*radius*.984,back+Rad(u,v,a-.08)*radius*.16);
        }

        int steps=detail==0?4:detail==2?9:6;
        if(graphicsImpeller==null)graphicsImpeller=MakeImpeller(steps,true);
        if(impeller==null)impeller=MakeImpeller(steps,false);
        if(smallImpeller==null)smallImpeller=MakeImpeller(3,false);
        if(fanMotor==null)fanMotor=MakeFanMotor();
        if(blurRing==null)blurRing=RotorRing(.23,.923,.134);
        if(hubMark==null)
        {
            hubMark=new MeshGeometry3D();
            Quad(hubMark,P(.082,.025,.137),P(.183,.047,.137),P(.176,.074,.137),P(.082,.052,.137));
            hubMark.Freeze();
        }
        int index=rotors.Count(r=>r.Part.Bank==bank);
        var partId=new FanPart(bank,index);
        var rotor=new Rotor {Part=partId,Center=center,Axis=normal,Owner=part,Radius=radius,Motion=new RotorMotion(index*17),
            CloseGeometry=graphics?graphicsImpeller:impeller};
        if(bladeFinish==null)
        {
            bladeFinish=new DiffuseMaterial(Ink.B("#3D4448"));
            bladeFinish.Freeze();
        }
        rotor.ShutterMaterial=new DiffuseMaterial(rotor.Blur);
        rotor.Rotation.Angle=rotor.Motion.Angle;
        var assembly=new Transform3DGroup();
        assembly.Children.Add(new RotateTransform3D(rotor.Rotation));
        u*=radius; v*=radius; var n=normal*radius;
        var orientation=new MatrixTransform3D(new Matrix3D(u.X,u.Y,u.Z,0,v.X,v.Y,v.Z,0,n.X,n.Y,n.Z,0,center.X,center.Y,center.Z,1));
        orientation.Freeze();
        assembly.Children.Add(orientation);
        if(part!=None) assembly.Children.Add(offsets[part]);
        var fixedPose=new Transform3DGroup();fixedPose.Children.Add(orientation);
        if(part!=None)fixedPose.Children.Add(offsets[part]);
        else fixedPose.Freeze();
        rotor.BladeMesh=AddFanSurface(rotor.CloseGeometry,bladeFinish,assembly,partId,part,true);
        AddFanSurface(fanMotor,finishes["fan"],fixedPose,partId,part);
        rotor.Shutter=AddFanSurface(blurRing,null,fixedPose,partId,part);
        AddFanSurface(hubMark,finishes["fin"],assembly,partId,part);
        rotors.Add(rotor);
    }

    private void FanHousing(Point3D back,Point3D front,Vector3D u,Vector3D v,double radius,double side,bool graphics,int part)
    {
        int slices=detail==0?16:detail==2?40:24;
        var rim=Mesh("frame",part);
        var bore=Mesh("dark",part);
        for(int i=0;i<slices;i++)
        {
            double a=i*Tau/slices,b=(i+1)*Tau/slices;
            Vector3D outerA=FanCorner(u,v,a,side,graphics),outerB=FanCorner(u,v,b,side,graphics);
            Vector3D innerA=Rad(u,v,a)*(radius*.956),innerB=Rad(u,v,b)*(radius*.956);
            Quad(rim,front+outerA,front+outerB,front+innerB,front+innerA);
            Quad(rim,back+outerA,back+outerB,front+outerB,front+outerA);
            if(!graphics)Quad(rim,back+outerB,back+outerA,back+innerA,back+innerB);
            Quad(bore,front+innerA,front+innerB,back+innerB,back+innerA);
        }
    }

    private static Vector3D FanCorner(Vector3D u,Vector3D v,double a,double side,bool square)
    {
        double x=Math.Cos(a),y=Math.Sin(a);
        double boundary=side/Math.Max(Math.Abs(x),Math.Abs(y));
        if(!square)boundary=Math.Min(boundary,side*1.87/(Math.Abs(x)+Math.Abs(y)));
        return (u*x+v*y)*boundary;
    }

    private void FanBolts(Point3D face,Vector3D axis,Vector3D u,Vector3D v,double side)
    {
        foreach(double dx in new[]{-.80,.80})foreach(double dy in new[]{-.80,.80})
        {
            Point3D at=face+side*(dx*u+dy*v);
            Tube(at-axis*.009,at+axis*.009,.040,"rubber",None,8);
            Tube(at+axis*.009,at+axis*.019,.022,"satin",None,8);
            var slot=at+axis*.020;
            Quad(Mesh("dark",None),slot-u*.014-v*.003,slot+u*.014-v*.003,slot+u*.014+v*.003,slot-u*.014+v*.003);
        }
    }

    private GeometryModel3D AddFanSurface(MeshGeometry3D geometry,Material material,Transform3D pose,FanPart id,int part,bool twoSided=false)
    {
        var model=new GeometryModel3D(geometry,material) { BackMaterial=twoSided?material:null,Transform=pose };
        Model.Children.Add(model); FanPicking[model]=id;
        if(part!=None)Picking[model]=(RigZone)part;
        return model;
    }

    private static MeshGeometry3D MakeFanMotor()
    {
        var mesh=new MeshGeometry3D();
        var rear=P(0,0,-.087);var shoulder=P(0,0,.104);var cap=P(0,0,.132);
        for(int i=0;i<20;i++)
        {
            var a=Rad(X,Y,i*Tau/20);var b=Rad(X,Y,(i+1)*Tau/20);
            Quad(mesh,rear+a*.231,rear+b*.231,shoulder+b*.231,shoulder+a*.231);
            Quad(mesh,shoulder+a*.231,shoulder+b*.231,cap+b*.207,cap+a*.207);
            int start=mesh.Positions.Count;
            mesh.Positions.Add(cap);mesh.Positions.Add(cap+a*.207);mesh.Positions.Add(cap+b*.207);
            mesh.Positions.Add(rear);mesh.Positions.Add(rear+b*.231);mesh.Positions.Add(rear+a*.231);
            Triangle(mesh,start,start+1,start+2);Triangle(mesh,start+3,start+4,start+5);
        }
        mesh.Freeze();return mesh;
    }
    private static MeshGeometry3D RotorRing(double inner,double outer,double depth)
    {
        var mesh=new MeshGeometry3D();var p=P(0,0,depth);
        for(int i=0;i<32;i++)
        {
            var a=Rad(X,Y,i*Tau/32);var b=Rad(X,Y,(i+1)*Tau/32);
            Quad(mesh,p+a*inner,p+a*outer,p+b*outer,p+b*inner);
        }
        mesh.Freeze();return mesh;
    }
    private static MeshGeometry3D MakeImpeller(int steps,bool tipLinks)
    {
        var mesh=new MeshGeometry3D();
        for(int blade=0;blade<9;blade++)
        {
            int start=mesh.Positions.Count;
            double angle=blade*Tau/9;
            for(int i=0;i<=steps;i++)
            {
                double t=(double)i/steps;
                mesh.Positions.Add(BladePoint(angle,t,0));
                mesh.Positions.Add(BladePoint(angle,t,1));
            }
            for(int i=0;i<steps;i++)
            {
                int at=start+i*2;
                Triangle(mesh,at,at+2,at+3);
                Triangle(mesh,at,at+3,at+1);
            }
            if(tipLinks && blade%3!=2)
            {
                var a=BladePoint(angle,1,1);
                var b=BladePoint(angle+(Tau/9-.30)*.5,1,1)+Z*.021;
                var c=BladePoint(angle+Tau/9,1,0);
                Quad(mesh,a+new Vector3D(-a.X,-a.Y,0)*.042,a,b,b+new Vector3D(-b.X,-b.Y,0)*.042);
                Quad(mesh,b+new Vector3D(-b.X,-b.Y,0)*.042,b,c,c+new Vector3D(-c.X,-c.Y,0)*.042);
            }
        }
        mesh.Freeze();return mesh;
    }
    private static Point3D BladePoint(double angle,double t,double edge)
    {
        double radius=.19+.73*t, sweep=angle+.80*t*t+(.30+.22*Math.Sin(Math.PI*t))*edge;
        return P(radius*Math.Cos(sweep),radius*Math.Sin(sweep),.012+.060*t+(.10-.057*t)*(1-edge));
    }
    internal bool FansCoasting { get { return rotors.Any(r=>r.Motion.Active); } }
    internal bool HasDemo {get{return rotors.Any(r=>r.Motion.InDemo);}}
    private Rotor FindRotor(FanPart id){return rotors.FirstOrDefault(r=>r.Part.Equals(id));}
    internal double FanAngle(FanPart id){return FindRotor(id).Motion.Angle;}
    internal Point3D FanCenter(FanPart id)
    {
        var r=FindRotor(id);
        return r==null?new Point3D():r.Owner<0?r.Center:offsets[r.Owner].Transform(r.Center);
    }
    internal Vector3D FanAxis(FanPart id)
    {
        var r=FindRotor(id);
        return r==null?Z:r.Axis;
    }
    internal void BeginFan(FanPart id) {var r=FindRotor(id);if(r!=null)r.Motion.Begin();}
    internal void MoveFan(FanPart id,double delta,double elapsed)
    {
        var r=FindRotor(id);
        if(r==null)return;
        r.Motion.Drag(delta,elapsed);PaintRotor(r);
    }
    internal void EndFan(FanPart id,bool coast,double pause)
    {
        var r=FindRotor(id);if(r!=null){r.Motion.End(coast,pause);PaintRotor(r);}
    }
    internal void PreviewFan(FanPart id,bool animate)
    {
        var r=FindRotor(id);if(r!=null){r.Motion.Preview(animate);PaintRotor(r);}
    }
    internal void CancelVisualFanTests()
    {
        foreach(var rotor in rotors)
        {
            rotor.Motion.CancelPreview();rotor.Motion.Tick(0,0);PaintRotor(rotor);
        }
    }
    private static void PaintRotor(Rotor rotor)
    {
        if(rotor.Rotation.Angle!=rotor.Motion.VisibleAngle)rotor.Rotation.Angle=rotor.Motion.VisibleAngle;
        double opacity=rotor.Small?0:rotor.Motion.Blur*.24;
        if(Math.Abs(rotor.Blur.Opacity-opacity)>.002)rotor.Blur.Opacity=opacity;
        var shutter=opacity>.002?rotor.ShutterMaterial:null;
        if(rotor.Shutter.Material!=shutter)rotor.Shutter.Material=shutter;
    }

    internal void SetFanScale(double pixelsPerUnit)
    {
        foreach(var rotor in rotors)
        {
            bool small=pixelsPerUnit*rotor.Radius*2<(rotor.Small?79:69);
            if(small==rotor.Small)continue;
            rotor.Small=small;
            rotor.BladeMesh.Geometry=small?smallImpeller:rotor.CloseGeometry;
            PaintRotor(rotor);
        }
    }
    internal bool TurnFans(FanReading[][] readings,double seconds,long now,double exposure=0)
    {
        bool moving=false;
        foreach(var r in rotors)
        {
            var channels=readings[(int)r.Part.Bank];
            var sample=channels==null || r.Part.Index>=channels.Length?null:channels[r.Part.Index];
            double target=sample!=null && sample.Fresh(now)?sample.Rpm.Value:0;
            if(!r.Motion.Active && target==0 && r.Motion.Blur==0)continue;
            r.Motion.Tick(target,seconds,exposure);
            PaintRotor(r);
            moving|=target>0&&!r.Motion.Held;
        }
        return moving;
    }

    private void AddLoom(Point3D a,Point3D b,Point3D c,Point3D d,double radius,int part,int steps,int sides)
    {
        var cable=new Loom(a,b,c,d,radius,part,detail==0?Math.Max(9,steps/2):steps,sides);
        looms.Add(cable);Model.Children.Add(new GeometryModel3D(cable.Mesh,finishes["rubber"]));
    }
    private sealed class Loom
    {
        internal readonly MeshGeometry3D Mesh=new MeshGeometry3D();
        internal readonly int Owner;
        private readonly Point3D a,b,c,d;
        private readonly double radius;
        private readonly int steps,sides;
        internal Loom(Point3D a,Point3D b,Point3D c,Point3D d,double radius,int owner,int steps,int sides)
        {
            this.a=a;this.b=b;this.c=c;this.d=d;this.radius=radius;Owner=owner;this.steps=steps;this.sides=sides;
            for(int i=0;i<steps;i++) for(int j=0;j<sides;j++)
            {
                int l=i*sides+j,r=i*sides+(j+1)%sides;
                foreach(int vertex in new[]{l,r,r+sides,l,r+sides,l+sides})Mesh.TriangleIndices.Add(vertex);
            }
            Mesh.TriangleIndices.Freeze();Bend(new Vector3D());
        }
        internal void Bend(Vector3D shift)
        {
            var vertices=new Point3DCollection((steps+1)*sides);Vector3D u=X;
            for(int i=0;i<=steps;i++)
            {
                double t=(double)i/steps,f=1-t;
                Point3D mid=(Point3D)((Vector3D)(a+shift)*(f*f*f)+(Vector3D)(b+shift)*(3*f*f*t)+(Vector3D)c*(3*f*t*t)+(Vector3D)d*(t*t*t));
                Vector3D tangent=(b-a)*(f*f)+(c-b-shift)*(2*f*t)+(d-c)*(t*t);
                tangent.Normalize();u-=tangent*Vector3D.DotProduct(u,tangent);u.Normalize();
                Vector3D v=Vector3D.CrossProduct(tangent,u);
                for(int j=0;j<sides;j++)vertices.Add(mid+Rad(u,v,j*Tau/sides)*radius);
            }
            vertices.Freeze();Mesh.Positions=vertices;
        }
    }
}
