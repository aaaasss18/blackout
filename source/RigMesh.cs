// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

// The open side faces +Z. The front of the enclosure is +X. Geometry sharing a finish
// and a selectable part is batched into one mesh for inexpensive orbiting and picking.
internal sealed partial class RigMesh
{
    internal readonly Model3DGroup Model = new Model3DGroup();
    internal readonly Model3DGroup Sample = new Model3DGroup();
    internal readonly Dictionary<Model3D, RigZone> Picking = new Dictionary<Model3D, RigZone>();
    internal readonly SolidColorBrush[,] Emit = new SolidColorBrush[8,4];
    internal readonly ImageBrush ScreenBrush = new ImageBrush { Stretch = Stretch.Fill };
    internal readonly Point3D[] Anchors = new Point3D[8];
    private readonly Rect3D[] partBounds=new Rect3D[8];
    private readonly TranslateTransform3D[] offsets = new TranslateTransform3D[8];
    private readonly Vector3D[] separated = {
        new Vector3D(-.45,-.38,1.13),new Vector3D(.16,.30,.77),new Vector3D(.62,.36,.92),new Vector3D(-.2,.08,.2),
        new Vector3D(.38,.32,.72),new Vector3D(.62,.12,.83),new Vector3D(-.55,-.13,.84),new Vector3D(-.58,.30,1.10) };
    private readonly Dictionary<string, Material> finishes = new Dictionary<string, Material>();
    private readonly Dictionary<string, MeshGeometry3D> meshes = new Dictionary<string, MeshGeometry3D>();
    private readonly Dictionary<string, GeometryModel3D> objects = new Dictionary<string, GeometryModel3D>();
    private static readonly Vector3D X = new Vector3D(1,0,0), Y = new Vector3D(0,1,0), Z = new Vector3D(0,0,1);
    private const double Tau = Math.PI * 2;
    private const int None = -1;
    private const double BoardLowerEdge = -1.645;
    private const double BoardHeight=3.37;
    private const double BoardWidth=BoardHeight*244/305;
    private const double BoardLeft=-1.775;
    private const double BoardRight=BoardLeft+BoardWidth;
    private const double BoardMidX=(BoardLeft+BoardRight)/2;
    private static readonly double[] DimmPositions={.003,.196,.389,.582};
    private const double DeckTop = BoardLowerEdge - .12;
    private const double DeckBottom = DeckTop - .49;
    private const double LowerRail = DeckBottom - .055;
    internal const double FloorY = LowerRail - .245;
    private static Point3D P(double x,double y,double z) { return new Point3D(x,y,z); }
    private readonly int detail;
    internal RigMesh(int quality=1)
    {
        detail=quality;
        Metal("frame", "#41464B");
        finishes.Add("grille",finishes["frame"]);
        Metal("skin", "#292E33");
        Metal("dark", "#14181B");
        Metal("fan", "#383F46", "#65737D", 49);
        Metal("satin", "#838A90", "#C9D1D6", 50);
        Metal("alloy", "#BCC4C8", "#E4E9EC", 74);
        Metal("fin", "#596169", detail==2?"#CBD1D3":null, 56);
        Metal("trace", "#68747B");
        Metal("pcb", "#252C31");
        Metal("rubber", "#1C2023");
        Metal("floor", "#35383A");
        Texture("pcb-art",RigSurfaces.Board());
        Texture("gpu-art",RigSurfaces.Backplate());
        for(int i=0;i<offsets.Length;i++) offsets[i]=new TranslateTransform3D();
        foreach (RigZone zone in Rig.Zones) for (int section = 0; section < 4; section++)
        {
            var brush = new SolidColorBrush(Color.FromRgb(12,14,15));
            Emit[(int)zone,section] = brush;
            var material = new MaterialGroup();
            material.Children.Add(new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(27,30,32))));
            material.Children.Add(new EmissiveMaterial(brush));
            finishes.Add(Lamp((int)zone,section), material);
        }
        var lcd = new MaterialGroup();
        lcd.Children.Add(new DiffuseMaterial(Brushes.Black));
        lcd.Children.Add(new EmissiveMaterial(ScreenBrush));
        finishes.Add("screen",lcd);
        Enclosure();
        Mainboard();
        Memory(1,DimmPositions[1]); Memory(2,DimmPositions[3]);
        GraphicsCard();
        Cooler();
        Box(0,0,0,3.76,.85,.22,"frame",8);
        Box(0,0,.135,3.59,.69,.086,"dark",8);
        for(int col=0;col<12;col++)
            for(int row=0;row<3;row++)
                Box(-1.59+col*.289,-.213+row*.212,.20,.203,.133,.081,Lamp((int)RigZone.Header1,col/3),8);
        foreach (var pair in meshes)
        {
            pair.Value.Freeze();
            var item=objects[pair.Key];
            if(!Picking.ContainsKey(item) && item.Material.IsFrozen && item.CanFreeze)item.Freeze();
            if(pair.Key.EndsWith("/8",StringComparison.Ordinal)) Sample.Children.Add(objects[pair.Key]);
            else Model.Children.Add(objects[pair.Key]);
        }
        for(int i=0;i<partBounds.Length;i++)partBounds[i]=Rect3D.Empty;
        foreach(var pair in Picking){int i=(int)pair.Value;partBounds[i].Union(pair.Key.Bounds);}
    }
    private static string Lamp(int zone,int section) { return "led" + zone + "." + section; }
    internal void Separate(double amount)
    {
        foreach(var cable in looms) cable.Bend(separated[cable.Owner]*amount);
        for(int i=0;i<offsets.Length;i++)
        {
            offsets[i].OffsetX=separated[i].X*amount;offsets[i].OffsetY=separated[i].Y*amount;offsets[i].OffsetZ=separated[i].Z*amount;
        }
    }
    internal Point3D Anchor(RigZone zone) { return offsets[(int)zone].Transform(Anchors[(int)zone]); }
    internal Rect3D Bounds(RigZone zone){return offsets[(int)zone].TransformBounds(partBounds[(int)zone]);}
    private void Texture(string name,ImageSource image)
    {
        var fill=new ImageBrush(image) { Stretch=Stretch.Fill };
        var m=new DiffuseMaterial(fill);m.Freeze();finishes.Add(name,m);
    }
    internal void SetScreen(bool picture,ImageSource source,int level)
    {
        var face=objects["screen/7"];
        Material finish=finishes[picture?"screen":Lamp(7,0)];
        if(face.Material!=finish)face.Material=finish;
        if(picture)
        {
            if(ScreenBrush.ImageSource!=source) ScreenBrush.ImageSource=source;
            ScreenBrush.Opacity=level/100.0;
        }
    }
    private void Metal(string name,string color,string highlight=null,double power=0)
    {
        Material finish=new DiffuseMaterial(Ink.B(color));
        if(detail>0 && highlight!=null)
        {
            var polished=new MaterialGroup();
            polished.Children.Add(finish);
            polished.Children.Add(new SpecularMaterial(Ink.B(highlight),power));
            finish=polished;
        }
        finish.Freeze();
        finishes.Add(name,finish);
    }
    private MeshGeometry3D Mesh(string material,int part,bool twoSided=false)
    {
        string key = (twoSided?"sheet:":"")+material+"/"+part;
        MeshGeometry3D mesh;
        if (!meshes.TryGetValue(key,out mesh))
        {
            mesh = new MeshGeometry3D();
            var model = new GeometryModel3D(mesh,finishes[material]);
            if(twoSided)model.BackMaterial=finishes[material];
            if(material=="grille")FanGrilles.Add(model);
            meshes.Add(key,mesh);
            objects.Add(key,model);
            if (part >= 0 && part < offsets.Length) { Picking[model] = (RigZone)part; model.Transform=offsets[part]; }
        }
        return mesh;
    }
    private static void Quad(MeshGeometry3D mesh,Point3D a,Point3D b,Point3D c,Point3D d)
    {
        int i=mesh.Positions.Count;
        mesh.Positions.Add(a); mesh.Positions.Add(b); mesh.Positions.Add(c); mesh.Positions.Add(d);
        mesh.TriangleIndices.Add(i); mesh.TriangleIndices.Add(i+1); mesh.TriangleIndices.Add(i+2);
        mesh.TriangleIndices.Add(i); mesh.TriangleIndices.Add(i+2); mesh.TriangleIndices.Add(i+3);
    }
    private void Box(double x,double y,double z,double w,double h,double depth,string material,int part = None)
    {
        var m=Mesh(material,part);
        double l=x-w/2, r=x+w/2, b=y-h/2, t=y+h/2, n=z+depth/2, f=z-depth/2;
        Quad(m,P(l,b,n),P(r,b,n),P(r,t,n),P(l,t,n));
        Quad(m,P(r,b,f),P(l,b,f),P(l,t,f),P(r,t,f));
        Quad(m,P(l,t,n),P(r,t,n),P(r,t,f),P(l,t,f));
        Quad(m,P(l,b,f),P(r,b,f),P(r,b,n),P(l,b,n));
        Quad(m,P(r,b,n),P(r,b,f),P(r,t,f),P(r,t,n));
        Quad(m,P(l,b,f),P(l,b,n),P(l,t,n),P(l,t,f));
    }
    private static void Axes(Vector3D axis,out Vector3D u,out Vector3D v)
    {
        u=Vector3D.CrossProduct(Math.Abs(axis.Y)>.9 ? Z : Y,axis); u.Normalize();
        v=Vector3D.CrossProduct(axis,u); v.Normalize();
    }
    private void Decal(Point3D center,Vector3D right,Vector3D up,string finish,int part)
    {
        var m=Mesh(finish,part);
        Quad(m,center-right-up,center+right-up,center+right+up,center-right+up);
        m.TextureCoordinates.Add(new Point(0,1));m.TextureCoordinates.Add(new Point(1,1));
        m.TextureCoordinates.Add(new Point(1,0));m.TextureCoordinates.Add(new Point(0,0));
    }
    private static Vector3D Rad(Vector3D u,Vector3D v,double angle) { return u*Math.Cos(angle)+v*Math.Sin(angle); }
    private void Tube(Point3D a,Point3D b,double radius,string material,int part = None,int sides=12)
    {
        if(detail==0)sides=Math.Max(5,sides/2);else if(detail==2)sides+=sides/3;
        Vector3D axis=b-a; axis.Normalize();
        Vector3D u,v; Axes(axis,out u,out v);
        var m=Mesh(material,part);
        int first=m.Positions.Count;
        for (int i=0;i<sides;i++)
        {
            Vector3D radial=Rad(u,v,i*Tau/sides)*radius;
            m.Positions.Add(a+radial);m.Positions.Add(b+radial);
        }
        // Keep the cap vertices separate for a flat rim and reuse the side vertices.
        int caps=m.Positions.Count;
        for(int i=0;i<sides*2;i++)m.Positions.Add(m.Positions[first+i]);
        int center=m.Positions.Count;
        m.Positions.Add(a);m.Positions.Add(b);
        for(int i=0;i<sides;i++)
        {
            int from=i*2, to=((i+1)%sides)*2;
            Triangle(m,first+from,first+to,first+to+1);
            Triangle(m,first+from,first+to+1,first+from+1);
            Triangle(m,center,caps+to,caps+from);
            Triangle(m,center+1,caps+from+1,caps+to+1);
        }
    }
    private static void Triangle(MeshGeometry3D mesh,int x,int y,int z)
    {
        mesh.TriangleIndices.Add(x);mesh.TriangleIndices.Add(y);mesh.TriangleIndices.Add(z);
    }
    private void Ring(Point3D center,Vector3D axis,double radius,double width,string material,int part = None,int slices=44)
    {
        if(detail==0)slices=Math.Max(10,slices/2);else if(detail==2)slices+=slices/3;
        Vector3D u,v; Axes(axis,out u,out v);
        var m=Mesh(material,part,true);
        for (int i=0;i<slices;i++)
        {
            Vector3D a=Rad(u,v,i*Tau/slices), b=Rad(u,v,(i+1)*Tau/slices);
            Quad(m,center+a*(radius-width),center+a*radius,center+b*radius,center+b*(radius-width));
        }
    }
    private void Enclosure()
    {
        double postHeight = 2.02-LowerRail;
        double postY = (2.02+LowerRail)/2;
        foreach(double z in new[]{-.96,.94})
        {
            foreach(double x in new[]{-2.02,2.02}) Box(x,postY,z,.098,postHeight+.09,.084,"frame");
            Box(0,2.02,z,4.13,.095,.10,"frame");
            Box(0,LowerRail,z,4.13,.14,.10,"frame");
        }
        foreach(double x in new[]{-2.02,2.02})
        {
            Box(x,2.02,0,.095,.095,1.94,"frame");
            Box(x,LowerRail,0,.105,.14,1.94,"frame");
            foreach(double z in new[]{-.71,.72}) Box(x*.86,FloorY+.095,z,.46,.19,.26,"rubber");
        }
        Box(0,postY,-.963,3.96,postHeight-.045,.06,"skin");
        PowerShroud();
        Exterior();
        // Front intake and the top radiator remain neutral. Header wiring is user-specific.
        for(int i=0;i<3;i++) Fan(P(2.017,-1.24+1.22*i,-.01),X,.54,FanBank.Intake);
        for(int i=0;i<9;i++) Box(2.127,postY,-.84+i*.21,.032,postHeight-.12,.019,"grille");
        Box(2.085,1.98,0,.14,.09,1.93,"skin");
        Radiator();
        Tube(P(1.74,2.016,.67),P(1.74,2.047,.67),.065,"satin",None,20);
        Box(1.45,2.032,.68,.15,.024,.049,"dark");
    }
    private void Radiator()
    {
        foreach(double z in new[]{-.644,.544})
        {
            Box(0,1.924,z,3.88,.132,.103,"frame");
            Box(0,1.862,z,3.85,.025,.152,"skin");
        }
        foreach(double x in new[]{-1.816,1.816}) Box(x,1.923,-.05,.28,.140,1.19,"skin");
        int count=detail==0?26:42;
        for(int i=0;i<count;i++)
            Box(-1.655+i*3.31/(count-1),1.931,-.05,.020,.102,1.12,"grille");
        for(int i=0;i<3;i++) Fan(P(-1.16+i*1.16,1.818,-.05),-Y,.53,FanBank.Radiator);
    }
    private void PowerShroud()
    {
        const double left=-1.99, right=1.99, back=-.93, front=.93;
        const double slotLeft=.99, slotRight=1.53, slotBack=.46, slotFront=.71;
        const double sheet=.038;
        double middle=(DeckTop+DeckBottom)/2;
        Box(0,middle,front-sheet/2,right-left,DeckTop-DeckBottom,sheet,"skin");
        Box(0,middle,back+sheet/2,right-left,DeckTop-DeckBottom,sheet,"skin");
        Box(left+sheet/2,middle,0,sheet,DeckTop-DeckBottom,front-back-2*sheet,"skin");
        Box(right-sheet/2,middle,0,sheet,DeckTop-DeckBottom,front-back-2*sheet,"skin");
        Box(0,DeckBottom+sheet/2,0,right-left-2*sheet,sheet,front-back-2*sheet,"dark");
        // Four adjacent pieces form a real opening for the GPU power leads.
        Action<double,double,double,double> deck=(x1,x2,z1,z2)=>
            Box((x1+x2)/2,DeckTop-sheet/2,(z1+z2)/2,x2-x1,sheet,z2-z1,"skin");
        deck(left+sheet,slotLeft,back+sheet,front-sheet);
        deck(slotRight,right-sheet,back+sheet,front-sheet);
        deck(slotLeft,slotRight,back+sheet,slotBack);
        deck(slotLeft,slotRight,slotFront,front-sheet);
        foreach(double x in new[]{slotLeft,slotRight}) Box(x,DeckTop+.005,.585,.027,.012,.27,"rubber");
        foreach(double z in new[]{slotBack,slotFront}) Box(1.26,DeckTop+.005,z,.53,.012,.025,"rubber");
        for(int i=0;i<27;i++) Box(-1.67+i*.124,DeckTop-.145,.936,.065,.054,.012,"dark");
        Box(.98,DeckTop-.355,.936,1.63,.012,.016,"fin");
    }
    private void Mainboard()
    {
        const int b=3;
        Box(BoardMidX,BoardLowerEdge+BoardHeight/2,-.77,BoardWidth,BoardHeight,.09,"pcb",b);
        Decal(P(BoardMidX,BoardLowerEdge+BoardHeight/2,-.722),X*(BoardWidth/2-.009),Y*(BoardHeight/2-.009),"pcb-art",b);
        // Silver PRIME heatsinks, PCIe slots, socket and surface mount details.
        Box(-1.42,.83,-.59,.45,1.52,.31,"satin",b);
        for(int i=0;i<7;i++) Box(-1.57+i*.054,.84,-.417,.022,1.36,.03,"fin",b);
        Box(-.57,1.49,-.60,1.38,.25,.24,"alloy",b);
        for(int i=0;i<14;i++) Box(-1.2+i*.093,1.5,-.452,.036,.24,.073,"fin",b);
        Box(-.62,.02,-.57,1.81,.14,.19,"satin",b);
        Box(-.34,-1.09,-.62,2.24,.26,.19,"satin",b);
        for(int i=0;i<15;i++) Box(-1.32+i*.129,-1.09,-.51,.049,.19,.026,"fin",b);
        for(int i=0;i<2;i++) Box(-.53,-.72-i*.55,-.535,1.78,.063,.11,"dark",b);
        Box(.70,-.88,-.57,.36,.65,.21,"alloy",b);
        for(int i=0;i<4;i++) Box(.57+i*.081,-.80,-.453,.028,.46,.028,"fin",b);
        for(int i=0;i<4;i++) Box(-1.53,.19+i*.258,-.394,.049,.19,.05,Lamp(b,i),b);
        for(int i=0;i<8;i++)
        {
            double x=-1.63+i*.34;
            Box(x,1.22,-.685,.116,.104,.052,"skin",b);
            Tube(P(x,.20,-.70),P(x,.20,-.615),.052,"satin",b,10);
            Box(x,-1.37,-.704,.19,.014,.018,"trace",b);
        }
        foreach(double x in new[]{BoardLeft+.115,BoardRight-.107}) foreach(double y in new[]{-1.48,1.64})
        {
            Tube(P(x,y,-.932),P(x,y,-.816),.040,"fin",None,6);
            Tube(P(x,y,-.74),P(x,y,-.683),.055,"satin",b,12);
            Box(x,y,-.65,.05,.012,.012,"dark",b);
        }
        // Sockets stay on the PCB when the components are pulled apart.
        foreach(double socketX in DimmPositions)
        {
            Box(socketX,.83,-.702,.143,1.58,.079,"dark",b);
            foreach(double side in new[]{-.067,.067})Box(socketX+side,.83,-.642,.023,1.49,.071,"fin",b);
            foreach(double end in new[]{.065,1.595})Box(socketX,end,-.629,.130,.063,.074,"skin",b);
            if(detail>0)for(int contact=0;contact<12;contact++)
                Box(socketX,.175+contact*.116,-.650,.037,.029,.018,"satin",b);
        }
        Box(-.46,-.40,-.65,1.79,.107,.161,"dark",b);
        Box(-.57,.81,-.69,.89,.89,.085,"fin",b);
        foreach(double sx in new[]{-.97,-.17}) foreach(double sy in new[]{.41,1.21})
            Tube(P(sx,sy,-.71),P(sx,sy,-.62),.038,"satin",b,8);
        Anchors[b]=P(-1.48,1.19,-.40);
        for(int i=0;i<3;i++)
        {
            int zone=4+i;
            double x=i==0?.660:i==1?.75:-1.06, y=i==0?1.61:i==1?-.18:-1.51;
            Box(x,y,-.62,.27,.105,.22,"dark",zone);
            for(int j=0;j<3;j++) Box(x-.079+j*.078,y,-.484,.030,.058,.078,Lamp(zone,j),zone);
            Anchors[zone]=P(x,y,-.43);
        }
        BoardPower(b);
    }
    private void Memory(int zone,double x)
    {
        Box(x,.83,-.563,.158,1.46,.295,"dark",zone);
        Box(x,.82,-.415,.126,1.32,.15,"satin",zone);
        for(int i=0;i<4;i++)
        {
            Box(x,.309+i*.345,-.313,.102,.339,.089,Lamp(zone,i),zone);
            Box(x-.068,.34+i*.32,-.372,.012,.18,.071,"fin",zone);
        }
        Box(x,.096,-.51,.151,.10,.27,"skin",zone);
        Box(x,1.57,-.51,.151,.10,.27,"skin",zone);
        Anchors[zone]=P(x,.99,-.24);
    }
    private void GraphicsCard()
    {
        const int g=0;
        Box(-.20,-.42,.058,3.24,.34,1.26,"dark",g);
        Box(-.20,-.222,.058,3.24,.062,1.27,"satin",g);
        Decal(P(-.20,-.186,.058),X*1.60,-Z*.625,"gpu-art",g);
        for(int i=0;i<43;i++) Box(-1.68+i*.071,-.414,.684,.026,.235,.064,"fin",g);
        Box(-.18,-.26,.728,3.23,.068,.085,"alloy",g);
        Box(-.18,-.551,.72,3.24,.09,.09,"frame",g);
        Box(-.75,-.405,.728,1.23,.223,.085,"dark",g);
        for(int i=0;i<4;i++) Box(-1.23+i*.269,-.39,.78,.258,.09,.04,Lamp(g,i),g);
        for(int i=0;i<3;i++) Fan(P(-1.25+i*1.05,-.604,.083),-Y,.458,FanBank.Graphics,g);
        // Power socket and individually sleeved leads enter above the light bar.
        Box(.62,-.15,.60,.36,.11,.18,"dark",g);
        for(int i=0;i<5;i++)
        {
            Point3D a=P(.49+i*.057,-.14,.65),b=P(.56+i*.056,-.09,.84),c=P(.94+i*.06,-.32,1.01),d=P(1.18+i*.036,DeckTop-.085,.59);
            AddLoom(a,b,c,d,.021,g,14,7);
        }
        Box(-1.925,-.45,.05,.19,.45,1.37,"satin",g);
        Box(-.45,-.38,-.603,1.64,.071,.17,"pcb",g);
        RearGpuPorts(g);
        Anchors[g]=P(-.73,-.39,.81);
    }
    private void Cooler()
    {
        const int s=7;
        Point3D center=P(-.57,.81,-.26);
        Tube(center-Z*.43,center,.48,"dark",s,54);
        Tube(center,center+Z*.047,.475,"frame",s,54);
        Ring(center+Z*.050,Z,.468,.028,"alloy",s,62);
        Tube(center+Z*.052,center+Z*.059,.425,Lamp(s,0),s,60);
        var disk=Mesh("screen",s);
        Point3D front=center+Z*.061;
        disk.Positions.Add(front); disk.TextureCoordinates.Add(new Point(.5,.5));
        for(int i=0;i<=64;i++)
        {
            double a=i*Tau/64, x=Math.Cos(a), y=Math.Sin(a);
            disk.Positions.Add(front+new Vector3D(.422*x,.422*y,0));
            disk.TextureCoordinates.Add(new Point(.5+.5*x,.5-.5*y));
            if(i>0) { disk.TriangleIndices.Add(0);disk.TriangleIndices.Add(i);disk.TriangleIndices.Add(i+1); }
        }
        Anchors[s]=front;
        for(int i=0;i<2;i++)
        {
            double k=i*.145;
            Point3D a=P(-.91,.60+k,-.26), b=P(-1.92,.34+k,.60), c=P(-1.89,1.65,.43-k), d=P(-1.817,1.849,.27-k*1.45);
            Tube(d-Y*.053,d+Y*.047,.072,"fin",None,12);
            Tube(a+X*.06,a-X*.08,.074,"fin",s,12);
            AddLoom(a,b,c,d,.063,s,24,11);
        }
    }
}
