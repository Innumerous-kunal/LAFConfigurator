using System.Globalization;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using Environment = System.Environment;
using System.Runtime.Versioning;
using static Plan;

record struct Pt(double X,double Y);
record Box(double L,double B,double R,double T)
{
    public static Box At(Pt p) => new(p.X-60,p.Y-40,p.X+60,p.Y+40);
    public bool Left => L <= W-R;
    public bool Bottom => B <= H-T;
    public double GapX => Math.Min(L,W-R);
    public double GapY => Math.Min(B,H-T);
}
static class Plan
{
    public const double W=1100,H=500;
    public static bool Near(double a,double b) => Math.Abs(a-b)<0.001;
    public static void Require(bool ok,string problem)
    {
        if(!ok) throw new InvalidOperationException(problem);
    }
    public static Box[] Validate(Pt[] points)
    {
        Require(points.Length is >=1 and <=4,"Choose 1 through 4 cutouts.");
        var boxes=points.Select(Box.At).ToArray();
        for(int i=0;i<boxes.Length;i++)
        {
            Box b=boxes[i];
            Require(b.GapX>2 && b.GapY>2,$"Cutout {i+1} needs more than 2 mm clearance.");
            foreach(var a in boxes.Take(i))
                Require(b.L>a.R || a.L>b.R || b.B>a.T || a.B>b.T,"Touching or overlapping cutouts.");
        }
        return boxes;
    }

    // All drawing-space distances are metres. Leave room for the outermost
    // dimension on each side and a clear band at the bottom for the sheet format.
    public static (double X,double Y,double Scale) FitSheet(
        double width,double height,int count,double first,double gap)
    {
        double outer=first+(count-1)*gap;
        double left=.016+outer, bottom=.045+outer;
        double right=.016+first, top=.032+first;
        double availableX=width-left-right, availableY=height-bottom-top;
        double scale=Math.Min(availableX/(W/1000),availableY/(H/1000));
        Require(double.IsFinite(scale) && scale>0,
            $"No view space after dimension margins on {width*1000:F1} x {height*1000:F1} mm sheet.");
        return (left+availableX/2,bottom+availableY/2,scale);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        try
        {
            if(args.Contains("--test"))
            {
                var test=Validate([new(150,120),new(400,120),new(650,120),new(950,350)]);
                Require(test[0].GapX==90 && test[0].GapY==80 && test[0].Left && test[0].Bottom,"Seed");
                Require(!test[2].Left && test[2].Bottom && test[2].GapX==390,"Right bottom");
                Require(!test[3].Left && !test[3].Bottom && test[3].GapY==110,"Right top");
                Require(Validate([new(550,250)])[0] is { Left:true, Bottom:true },"Tie");
                Require(Validate([new(150,350)])[0] is { Left:true, Bottom:false },"Left top");
                foreach(Pt[] bad in new Pt[][]{[],[new(20,70)],[new(200,120),new(320,120)],
                    [new(140,120),new(180,120)],[new(double.NaN,150)]})
                {
                    try { Validate(bad); }
                    catch(InvalidOperationException) {continue;}
                    throw new Exception("Invalid layout accepted.");
                }
                foreach(var (w,h) in new[]{(.297,.210),(.210,.297),(.2794,.2159),(.420,.297),(.594,.420)})
                foreach(int count in new[]{1,2,3,4})
                foreach(var (inset,pitch) in new[]{(.010,.007),(.020,.012)})
                {
                    var fit=FitSheet(w,h,count,inset,pitch);
                    Placement.Test(test.Take(count).ToArray(),w,h,inset,pitch);
                    double dx=W*fit.Scale/2000, dy=H*fit.Scale/2000;
                    double outer=inset+(count-1)*pitch;
                    Require(fit.X-dx-outer>.015 && fit.Y-dy-outer>.044 &&
                            fit.X+dx+inset<w-.015 && fit.Y+dy+inset<h-.031,"Sheet clearance");
                }
                Placement.Test(Validate([new(250,130),new(380,130),new(250,220),new(380,220)]),.420,.297,.010,.007);
                Console.WriteLine("PASS local placement including close-spaced grid");
                Console.WriteLine("PASS 40 sheet fits including A4 portrait, A4 landscape and Letter");
                Console.WriteLine("PASS nearest edges, ties, bounds and interference");
                return 0;
            }
            int n=args.Length==0?4:int.Parse(args[0]);
            Require(n is >=1 and <=4,"Usage: 1, 2, 3 or 4");
            var rows=File.ReadLines("Layout.csv").Skip(1).Take(n).Select(s=>s.Split(',')).ToArray();
            Require(rows.Length==n,"Missing layout rows");
            var points=rows.Select((r,i)=>{
                Require(r.Length==3 && int.Parse(r[0])==i+1,"Use sequential IDs from 1.");
                return new Pt(double.Parse(r[1]),double.Parse(r[2]));
            }).ToArray();
            var b=Validate(points);
            var rules=File.ReadLines("DrawingRules.csv").Skip(1).Select(s=>s.Split(','))
                .ToDictionary(r=>r[0],r=>double.Parse(r[1]));
            double offset=rules["FirstOffset"], spacing=rules["LaneSpacing"];
            Require(offset is >=5 and <=20 && spacing is >=5 and <=12,"Invalid sheet spacing");
            for(int i=0;i<n;i++)
                Console.WriteLine($"{i+1}: {(b[i].Left?"Left":"Right")} {b[i].GapX} mm, {(b[i].Bottom?"Bottom":"Top")} {b[i].GapY} mm");
            if(args.Contains("--plan")) return 0;
            if(!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Run on Windows with SOLIDWORKS.");
            new Cad().Run(points,b,offset,spacing);
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine("STOP "+e);return 1;}
    }
}

[SupportedOSPlatform("windows")]
class Cad
{
    SldWorks sw;
    ModelDoc2 part,assembly,drawing;
    View front;
    Feature plane,cut,patternSketch;
    SketchManager sk;
    readonly string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LAF-Cutouts","Run_"+Guid.NewGuid().ToString("N")[..10]);
    string PathFor(string suffix)=>Path.Combine(root,Path.GetFileName(root)+suffix);
    static void Stage(string s)=>Console.WriteLine(">> "+s);
    ModelDoc2 New(string kind)
    {
        var t=(string)sw.GetUserPreferenceStringValue((int)Enum.Parse<swUserPreferenceStringValue_e>("swDefaultTemplate"+kind));
        Require(File.Exists(t),"Set a default blank "+kind+" template in SOLIDWORKS.");
        int paper=kind=="Drawing" ? (int)swDwgPaperSizes_e.swDwgPaperA3size : 0;
        ModelDoc2 doc=(ModelDoc2)sw.NewDocument(t,paper,0d,0d);
        Require(doc!=null,"Cannot create "+kind);
        return doc;
    }
    void Activate(ModelDoc2 doc)
    {
        int err=0;
        ModelDoc2 d=(ModelDoc2)sw.ActivateDoc3(doc.GetTitle(),false,0,ref err);
        Require(d!=null && d.GetTitle()==doc.GetTitle(),"Activation error "+err);
    }
    static void Save(ModelDoc2 doc,string path)
    {
        int err=0,warn=0;
        doc.ClearSelection2(true);
        doc.ForceRebuild3(false);
        bool ok=File.Exists(path) ? doc.Save3(1,ref err,ref warn) :
            doc.Extension.SaveAs(path,0,1,null,ref err,ref warn);
        Require(ok && err==0 && File.Exists(path),"Save error "+err+" "+path);
        if(warn!=0) Console.WriteLine("Check SOLIDWORKS save warnings: "+warn);
    }
    void BeginSketch()
    {
        part.ClearSelection2(true);
        Require(plane.Select2(false,0),"Select Front plane");
        sk.InsertSketch(true);
        Require(sk.ActiveSketch!=null,"Sketch unavailable");
    }
    Feature EndSketch(string name)
    {

        // Obtain the feature from the feature tree after closing this new sketch.
        part.ClearSelection2(true);
        sk.InsertSketch(true);
        Feature feat=part.Extension.GetLastFeatureAdded();
        Require(feat!=null && feat.GetTypeName2()=="ProfileFeature","Cannot locate "+name);
        feat.Name=name;
        Require(feat.Name==name,"Sketch name already used: "+name);
        return feat;
    }
    void Relate(SketchPoint a,SketchPoint b,string kind)
    {
        part.ClearSelection2(true);
        Require(a.Select4(false,null),"Select sketch point for "+kind);
        if(b!=null) Require(b.Select4(true,null),"Select reference point");
        part.SketchAddConstraints(kind);
        part.ClearSelection2(true);
    }
    record Driver(string Dim,string Key,double Target);
    List<Driver> drivers=new();
    List<SketchPoint> anchors=new();
    void Layout(Pt[] points)
    {
        Stage("Create construction layout with X/Y dimensions");
        BeginSketch();
        int id=0;
        foreach(Pt p in points)
        {
            id++;
            // Deliberately offset the as-drawn centres. Actual edges must move after assembly rebuild.
            double x=(p.X+1-(id==1?60:0))/1000,y=(p.Y+1-(id==1?40:0))/1000;
            sk.AddToDB=true;
            SketchSegment line;
            try { line=sk.CreateLine(0d,0d,0d,x,y,0d); }
            finally {sk.AddToDB=false;}
            line.ConstructionGeometry=true;
            var guide=(SketchLine)line;
            SketchPoint a=(SketchPoint)guide.GetStartPoint2(), z=(SketchPoint)guide.GetEndPoint2();
            Relate(a,null,"sgFIXED");
            anchors.Add(z);
            foreach(bool horizontal in new[]{true,false})
            {
                part.ClearSelection2(true);
                Require(a.Select4(false,null) && z.Select4(true,null),"Layout dimension selection");
                DisplayDimension dd=horizontal ? (DisplayDimension)part.AddHorizontalDimension2(x/2,-.01*id,0d) :
                    (DisplayDimension)part.AddVerticalDimension2(-.01*id,y/2,0d);
                Require(dd!=null,"Unable to create layout dimension "+id);
                Dimension d=dd.GetDimension2(0);
                double target=horizontal?p.X:p.Y;
                Require(Near(d.SystemValue*1000,target+1-(id==1?(horizontal?60:40):0)),"Layout dimension value");
                drivers.Add(new Driver(((string)d.FullName).Split('@')[0]+"@Cutout_Layout_Sketch",
                    "P"+id+(horizontal?"X":"Y"),target));
                part.ClearSelection2(true);
            }
        }
        EndSketch("Cutout_Layout_Sketch");
    }
    void Seed(Pt p)
    {
        BeginSketch();
        double x=(p.X+1)/1000,y=(p.Y+1)/1000;
        sk.CreateCornerRectangle(x-.06,y-.04,0d,x+.06,y+.04,0d);
        SketchPoint corner=null;
        foreach(SketchPoint sp in (Array)sk.ActiveSketch.GetSketchPoints2())
            if(Near(sp.X*1000,x*1000-60) && Near(sp.Y*1000,y*1000-40)) {corner=sp;break;}
        Require(corner!=null,"Missing corner of seed rectangle");
        Relate(corner,anchors[0],"sgCOINCIDENT");
        // Keep the size fixed while the corner follows the assembly.
        foreach(SketchSegment seg in (Array)sk.ActiveSketch.GetSketchSegments())
        {
            if(seg.ConstructionGeometry) continue;
            var side=(SketchLine)seg;
            SketchPoint a=(SketchPoint)side.GetStartPoint2(), b=(SketchPoint)side.GetEndPoint2();
            bool bottom=Near(a.Y*1000,y*1000-40) && Near(b.Y*1000,y*1000-40);
            bool left=Near(a.X*1000,x*1000-60) && Near(b.X*1000,x*1000-60);
            if(!bottom && !left) continue;
            part.ClearSelection2(true);
            Require(seg.Select4(false,null),"Seed edge selection");
            DisplayDimension dd=(DisplayDimension)part.AddDimension2(bottom?x:x-.08,bottom?y-.06:y,0d);
            Require(dd!=null,"Seed size");
        }
        part.ClearSelection2(true);
        cut=part.FeatureManager.FeatureCut3(true,false,true,1,0,.01,0d,false,false,false,false,
            0d,0d,false,false,false,false,false,true,true,true,true,false,0,0d,false);
        Require(cut!=null,"Seed Through All cut failed");
        cut.Name="Cutout_Seed";
    }
    void Pattern(Pt[] points)
    {
        Stage("Link placement points and pattern the seed");
        BeginSketch();
        for(int i=1;i<points.Length;i++)
        {
            sk.AddToDB=true;
            SketchPoint sp;
            try {sp=sk.CreatePoint((points[i].X+1)/1000,(points[i].Y+1)/1000,0d);}
            finally {sk.AddToDB=false;}
            Relate(sp,anchors[i],"sgCOINCIDENT");
            Require(Near(sp.X*1000,points[i].X) && Near(sp.Y*1000,points[i].Y),"Pattern point did not follow layout "+(i+1));
        }
        patternSketch=EndSketch("Cutout_Pattern_Sketch");
        part.ClearSelection2(true);
        Require(cut.Select2(false,4) && patternSketch.Select2(true,64),"Pattern selection");
        Feature pat=part.FeatureManager.FeatureSketchDrivenPattern(true,false);
        Require(pat!=null,"Sketch Driven Pattern failed");
        pat.Name="Cutout_Pattern";
        part.ClearSelection2(true);
    }
    void Drive()
    {
        Stage("Bind assembly equations and move the anchors by 1 mm");
        assembly=New("Assembly");
        Save(assembly,PathFor(".SLDASM"));
        Component2 comp=((AssemblyDoc)assembly).AddComponent5(PathFor("_Panel.SLDPRT"),0,"",false,"",0d,0d,0d);
        Require(comp!=null,"Insert loaded panel in assembly");
        string name=comp.Name2;
        int split=name.LastIndexOf('-');
        string instance=name[..split]+"<"+name[(split+1)..]+">.Part";
        EquationMgr eq=assembly.GetEquationMgr();
        foreach(var d in drivers)
        {
            string variable=$"\"{d.Key}\"";
            string rhs=variable;
            if(d.Key=="P1X") rhs+=" - 60mm";
            if(d.Key=="P1Y") rhs+=" - 40mm";
            string binding=$"\"{d.Dim}@{instance}\" = {rhs}";
            Console.WriteLine(binding);
            Require(eq.Add2(-1,$"{variable} = {d.Target}mm",true)>=0,"Global "+variable);
            Require(eq.Add2(-1,binding,true)>=0,"Equation "+binding);
        }
        eq.EvaluateAll();
        assembly.ForceRebuild3(false);
        foreach(var d in drivers)
        {
            Dimension dim=(Dimension)part.Parameter(d.Dim);
            double expected=d.Target-(d.Key=="P1X"?60:d.Key=="P1Y"?40:0);
            Require(dim!=null && Near(dim.SystemValue*1000,expected),"Assembly drive failed: "+d.Dim);
        }
        assembly.ViewZoomtofit2();
        Save(assembly,PathFor(".SLDASM"));
        Activate(part);
        Save(part,PathFor("_Panel.SLDPRT"));
    }
    record Segment(object Edge,Pt A,Pt B);
    List<Segment> visible=new();
    void ReadEdges()
    {
        drawing.ForceRebuild3(false);
        visible.Clear();
        Array comps=(Array)front.GetVisibleComponents();
        Require(comps!=null && comps.Length==1,"Expected a single panel view.");
        int edgeType=(int)swViewEntityType_e.swViewEntityType_Edge;
        foreach(Edge edge in (Array)front.GetVisibleEntities2((Component2)comps.GetValue(0),edgeType))
        {
            Vertex a=(Vertex)edge.GetStartVertex(), b=(Vertex)edge.GetEndVertex();
            if(a==null || b==null) continue;
            double[] p=(double[])a.GetPoint(),q=(double[])b.GetPoint();
            visible.Add(new Segment((object)edge,new(p[0]*1000,p[1]*1000),new(q[0]*1000,q[1]*1000)));
        }
        Console.WriteLine("Visible straight profile edges: "+visible.Count);
    }
    object Edge(Box b,bool vertical,bool low)
    {
        double x=low?b.L:b.R,y=low?b.B:b.T;
        bool Match(Pt p,Pt q)=>Near(p.X,q.X) && Near(p.Y,q.Y);
        Pt a=vertical?new(x,b.B):new(b.L,y), z=vertical?new(x,b.T):new(b.R,y);
        var matches=visible.Where(s=>Match(s.A,a)&&Match(s.B,z)||Match(s.A,z)&&Match(s.B,a)).ToList();
        Require(matches.Count==1,$"Expected one edge {a} to {z}, got {matches.Count}. Check view and sketch links.");
        return matches[0].Edge;
    }
    Pt Sheet(double x,double y)
    {
        MathPoint p=(MathPoint)((MathUtility)sw.GetMathUtility()).CreatePoint(new double[]{x/1000,y/1000,0});
        double[] a=(double[])((MathPoint)p.MultiplyTransform(front.ModelToViewTransform)).ArrayData;
        return new Pt(a[0],a[1]);
    }
    double sheetW,sheetH,first,gap;
    // ANSI selects a presentation style only. No numerical GD&T limits are
    // implied by the reference handout or by these document preferences.
    void ConfigureDrawing()
    {
        Stage("Set drawing style and units for cutout review");
        void Apply(swUserPreferenceIntegerValue_e setting,int value)
        {
            int option=(int)swUserPreferenceOption_e.swDetailingNoOptionSpecified;
            var ext=drawing.Extension;
            if(ext.GetUserPreferenceInteger((int)setting,option)!=value)
                ext.SetUserPreferenceInteger((int)setting,option,value);
            Require(ext.GetUserPreferenceInteger((int)setting,option)==value,
                $"Cannot apply {setting} on the generated drawing.");
        }
        Apply(swUserPreferenceIntegerValue_e.swDetailingDimensionStandard,
            (int)swDetailingStandard_e.swDetailingStandardANSI);
        Apply(swUserPreferenceIntegerValue_e.swUnitsLinear,(int)swLengthUnit_e.swMM);
    }

    void MarkForReview()
    {
        drawing.ClearSelection2(true);
        const string text="CUTOUT POC - NOT FOR MANUFACTURE\nDIMENSIONS IN mm - TOLERANCES PENDING";
        Note note=(Note)drawing.InsertNote(text);
        Require(note!=null,"Cannot add the tolerance review note.");
        var annotation=(Annotation)note.GetAnnotation();
        Require(annotation!=null && annotation.SetPosition2(.016,sheetH-.012,0d),
            "Cannot place the tolerance review note.");
        drawing.ClearSelection2(true);
    }

    void MakeDrawing(int count)
    {
        drawing=New("Drawing");
        ConfigureDrawing();
        Sheet sheet=(Sheet)((DrawingDoc)drawing).GetCurrentSheet();
        double w=0,h=0;
        int paper=sheet.GetSize(ref w,ref h);
        Console.WriteLine($"Sheet {sheet.GetName()}: {w*1000:F1} x {h*1000:F1} mm (paper {paper})");
        sheetW=w;sheetH=h;
        var fit=FitSheet(w,h,count,first,gap);
        Console.WriteLine($"Front view 1:{1/fit.Scale:F3} at {fit.X*1000:F1}, {fit.Y*1000:F1} mm");
        MarkForReview();
        front=((DrawingDoc)drawing).CreateDrawViewFromModelView3(PathFor("_Panel.SLDPRT"),"*Front",fit.X,fit.Y,0d);
        Require(front!=null,"Create Front view");
        front.UseSheetScale=0;
        front.ScaleDecimal=fit.Scale;
        drawing.ForceRebuild3(false);
        front.Position=new double[]{fit.X,fit.Y};
        ReadEdges();
    }
    List<(DisplayDimension display,double mm)> made=new();
    void Add(bool horizontal,object a,object b,double x,double y,double mm)
    {
        Require(x>0 && y>0 && x<sheetW && y<sheetH,"Dimension outside sheet");
        drawing.ClearSelection2(true);
        Require(front.SelectEntity(a,false) && front.SelectEntity(b,true),"Select drawing edges");
        DisplayDimension dd=horizontal?(DisplayDimension)drawing.AddHorizontalDimension2(x,y,0d):(DisplayDimension)drawing.AddVerticalDimension2(x,y,0d);
        if(dd==null)
        {
            drawing.ClearSelection2(true);
            Require(front.SelectEntity(a,false) && front.SelectEntity(b,true),"Reselect parallel edges");
            dd=(DisplayDimension)drawing.AddDimension2(x,y,0d);
        }
        Require(dd!=null,"Cannot dimension "+mm+" mm");
        dd.CenterText=false;
        var annotation=(Annotation)dd.GetAnnotation();
        Require(annotation.SetPosition2(x,y,0d),$"SOLIDWORKS could not place {mm} mm dimension");
        made.Add((dd,mm));
        drawing.ClearSelection2(true);
        Console.WriteLine($"Added {(horizontal?"X":"Y")} {mm} mm at sheet ({x*1000:F1}, {y*1000:F1}) mm");
    }
    void CheckDimensions()
    {
        drawing.ForceRebuild3(false);
        foreach(var (item,mm) in made)
        {
            DisplayDimension dd=item;
            // A boxed basic location would need a corresponding geometric control.
            Require(dd.GetDimension2(0).Tolerance.Type==(int)swTolType_e.swTolNONE,
                $"Unexpected explicit tolerance on {mm} mm. Review the template.");
            Require(!((Annotation)dd.GetAnnotation()).IsDangling() && Near(Math.Abs(dd.GetDimension2(0).SystemValue)*1000,mm),
                "Dangling or incorrect dimension, expected "+mm+" mm.");
        }
    }
    Placement placement;
    void PlanDimensions(Box[] boxes)
    {
        Box Project(Box b)
        {
            Pt a=Sheet(b.L,b.B), z=Sheet(b.R,b.T);
            Require(z.X>a.X && z.Y>a.Y,"Expected unrotated Front view");
            return new(a.X,a.Y,z.X,z.Y);
        }
        // Reserve space for future instances before dimensioning the seed.
        placement=new Placement(Project(new(0,0,W,H)),boxes.Select(Project).ToArray(),
            sheetW,sheetH,first,gap);
        placement.Arrange(boxes);
    }

    void Dimension(Box b,int index)
    {
        var panel=new Box(0,0,W,H);
        var l=Edge(b,true,true);var r=Edge(b,true,false);
        var bot=Edge(b,false,true);var top=Edge(b,false,false);
        if(index==0)
        {
            var width=placement.At(0,true,true);
            var height=placement.At(0,false,true);
            Add(true,l,r,width.X,width.Y,120);
            Add(false,bot,top,height.X,height.Y,80);
        }
        var dx=placement.At(index,true,false);
        var dy=placement.At(index,false,false);
        Add(true,Edge(panel,true,b.Left),b.Left?l:r,dx.X,dx.Y,b.GapX);
        Add(false,Edge(panel,false,b.Bottom),b.Bottom?bot:top,dy.X,dy.Y,b.GapY);
    }
    public void Run(Pt[] points,Box[] boxes,double offset,double spacing)
    {
        first=offset/1000;gap=spacing/1000;
        Directory.CreateDirectory(root);
        Console.WriteLine(root);
        Stage("Start SOLIDWORKS using typed interop");
        sw=(SldWorks)Activator.CreateInstance(Type.GetTypeFromProgID("SldWorks.Application",true));
        sw.Visible=true;
        Stage("Connected to SOLIDWORKS "+sw.RevisionNumber());
        int toggle=(int)swUserPreferenceToggle_e.swInputDimValOnCreate;
        bool previous=sw.GetUserPreferenceToggle(toggle);
        try
        {
            sw.SetUserPreferenceToggle(toggle,false);
            Stage("Make 1100 x 500 x 2 mm blank");
            part=New("Part");
            plane=(Feature)part.FirstFeature();
            while(plane!=null && plane.GetTypeName2()!="RefPlane") plane=(Feature)plane.GetNextFeature();
            Require(plane!=null,"Missing front plane");
            sk=part.SketchManager;
            BeginSketch();
            sk.CreateCornerRectangle(0d,0d,0d,1.1,.5,0d);
            part.ClearSelection2(true);
            Feature boss=part.FeatureManager.FeatureExtrusion2(true,false,false,0,0,.002,0d,
                false,false,false,false,0d,0d,false,false,false,false,true,true,true,0,0d,false);
            Require(boss!=null,"Blank extrusion failed");
            Layout(points);
            Stage("Seed cut");
            Seed(points[0]);
            part.ViewZoomtofit2();
            Save(part,PathFor("_Panel.SLDPRT"));
            Drive();
            Stage("Create and check the four seed drawing dimensions");
            MakeDrawing(points.Length);
            PlanDimensions(boxes);
            Dimension(boxes[0],0);
            CheckDimensions();
            Save(drawing,PathFor("_Panel.SLDDRW"));
            if(points.Length>1)
            {
                Activate(part);
                Pattern(points);
                Save(part,PathFor("_Panel.SLDPRT"));
                Activate(assembly);
                Save(assembly,PathFor(".SLDASM"));
                Activate(drawing);
                ReadEdges();
                CheckDimensions();
                Stage("Add nearest-edge dimensions and quantity");
                for(int i=1;i<boxes.Length;i++) Dimension(boxes[i],i);
                int prefix=(int)swDimensionTextParts_e.swDimensionTextPrefix;
                for(int i=0;i<2;i++)
                {
                    DisplayDimension dd=made[i].display;
                    dd.SetText(prefix,points.Length+"X ");
                    Require(((string)dd.GetText(prefix)).Trim()==points.Length+"X","Quantity prefix");
                }
            }
            Require(visible.Count==4*(points.Length+1),"Unexpected drawing profile edge count");
            Require(made.Count==2+2*points.Length,"Dimension count mismatch");
            CheckDimensions();
            drawing.ViewZoomtofit2();
            Save(drawing,PathFor("_Panel.SLDDRW"));
            CheckDimensions();
            Console.WriteLine($"PASS {points.Length} cutouts, {made.Count} dimensions. Geometry checks only. Tolerances pending engineering review.");
        }
        finally {sw.SetUserPreferenceToggle(toggle,previous);}
    }
}
