using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using Environment=System.Environment;
using static Plan;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
class Demo
{
    SldWorks sw;
    ModelDoc2 assembly,drawing;
    DrawingDoc sheet=> (DrawingDoc)drawing;
    View main;
    readonly string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LAF-Sections","Demo"+Guid.NewGuid().ToString("N")[..10]);
    string FileFor(string name)=>Path.Combine(root,Path.GetFileName(root)+"_"+name);
    const double thick=.012;
    readonly Dictionary<string,Component2> components=new();
    readonly Dictionary<string,SketchPoint> anchors=new();
    readonly Dictionary<string,View> sections=new();
    readonly Dictionary<string,SketchLine> guides=new();
    static DrSection Cut(View v)=>(DrSection)v.GetSection();
    static Rect Bounds(View v)
    {
        double[] a=(double[])v.GetOutline();
        Check(a!=null&&a.Length==4&&a[2]>a[0]&&a[3]>a[1],"Missing outline "+v.GetName2());
        return new(a[0],a[1],a[2]-a[0],a[3]-a[1]);
    }
    ModelDoc2 New(string kind)
    {
        var t=(string)sw.GetUserPreferenceStringValue((int)Enum.Parse<swUserPreferenceStringValue_e>("swDefaultTemplate"+kind));
        Check(File.Exists(t),"Set a default blank "+kind+" template in SOLIDWORKS.");
        int paper=kind=="Drawing" ? (int)swDwgPaperSizes_e.swDwgPaperA3size : 0;
        ModelDoc2 doc=(ModelDoc2)sw.NewDocument(t,paper,0d,0d);
        Check(doc!=null,"Cannot create "+kind);
        return doc;
    }
    void Activate(ModelDoc2 doc)
    {
        int err=0;
        ModelDoc2 d=(ModelDoc2)sw.ActivateDoc3(doc.GetTitle(),false,0,ref err);
        Check(d!=null && d.GetTitle()==doc.GetTitle(),"Activation error "+err);
    }
    static void Save(ModelDoc2 doc,string path)
    {
        int err=0,warn=0;
        doc.ClearSelection2(true);
        doc.ForceRebuild3(false);
        bool ok=File.Exists(path) ? doc.Save3(1,ref err,ref warn) :
            doc.Extension.SaveAs(path,0,1,null,ref err,ref warn);
        Check(ok && err==0 && File.Exists(path),"Save error "+err+" "+path);
        if(warn!=0) Console.WriteLine("Check SOLIDWORKS save warnings: "+warn);
    }
    static SketchManager Start(ModelDoc2 doc)
    {
        doc.ClearSelection2(true);
        var f=(Feature)doc.FirstFeature();
        while(f!=null && f.GetTypeName2()!="RefPlane")f=(Feature)f.GetNextFeature();
        Check(f!=null && f.Select2(false,0),"Front plane");
        var sk=doc.SketchManager;
        sk.InsertSketch(true);
        Check(sk.ActiveSketch!=null,"Sketch did not open");
        return sk;
    }
    void Part(string id)
    {
        var doc=New("Part");
        void Boss(double depth,Action<SketchManager> profile)
        {
            profile(Start(doc));
            doc.ClearSelection2(true);
            var feature=doc.FeatureManager.FeatureExtrusion2(true,false,false,0,0,depth,0,
                false,false,false,false,0,0,false,false,false,false,true,true,true,0,0,false);
            Check(feature!=null,"Extrude "+id);
        }
        void Ring(double r,double height)=>Boss(height,s=>{
            s.CreateCircleByRadius(0,0,0,r);
            s.CreateCircleByRadius(0,0,0,.011);
        });
        switch(id)
        {
            case "Base": Boss(thick,s=>s.CreateCornerRectangle(0,0,0,Width,Height,0));break;
            case "Boss": Boss(.058,s=>s.CreateCircleByRadius(0,0,0,.026));break;
            case "Block": Boss(.045,s=>s.CreateCornerRectangle(-.03,-.024,0,.03,.024,0));break;
            case "Bush": Ring(.032,.012);Ring(.02,.06);break;
            case "Bracket":
                Boss(.009,s=>s.CreateCornerRectangle(-.031,-.03,0,.031,.03,0));
                Boss(.065,s=>s.CreateCornerRectangle(-.031,-.03,0,-.022,.03,0));break;
        }
        doc.ViewZoomtofit2();
        Save(doc,FileFor(id+".SLDPRT"));
    }
    void Insert(string id,double x,double y,double z)
    {
        var a=(AssemblyDoc)assembly;
        double[] m=[1,0,0,0,1,0,0,0,1,x,y,z,1,0,0,0];
        var result=(Array)a.AddComponents3(new[]{FileFor(id+".SLDPRT")},m,new[]{""});
        Check(result?.Length==1,"Insert "+id);
        var component=(Component2)result.GetValue(0);
        components.Add(id,component);
        assembly.ClearSelection2(true);
        Check(component.Select4(false,null,false),"Select "+id);
        if(!component.IsFixed()) a.FixComponent();
        assembly.ClearSelection2(true);
        double[] actual=(double[])component.Transform2.ArrayData;
        Check(Enumerable.Range(9,3).All(i=>Math.Abs(actual[i]-m[i])<1e-6),"Placement "+id);
    }
    void Layout(Rule[] rules)
    {
        var sk=Start(assembly);
        var dims=new List<(string dim,string key,double value)>();
        foreach(var r in rules)
        {
            sk.AddToDB=true;
            SketchSegment seg;
            try {seg=sk.CreateLine(0,0,0,r.X0,r.Y0,0);}
            finally {sk.AddToDB=false;}
            seg.ConstructionGeometry=true;
            var a=(SketchPoint)((SketchLine)seg).GetStartPoint2();
            var b=(SketchPoint)((SketchLine)seg).GetEndPoint2();
            anchors.Add(r.Id,b);
            Check(a.Select4(false,null),"Origin");
            assembly.SketchAddConstraints("sgFIXED");
            foreach(bool x in new[]{true,false})
            {
                assembly.ClearSelection2(true);
                Check(a.Select4(false,null)&&b.Select4(true,null),"Select guide "+r.Id);
                var d=(DisplayDimension)(x?assembly.AddHorizontalDimension2(r.X0/2,-.01,0):assembly.AddVerticalDimension2(-.01,r.Y0/2,0));
                Check(d!=null,"Dimension "+r.Id);
                dims.Add((d.GetDimension2(0).FullName.Split('@')[0],r.Id+(x?"X":"Y"),x?r.X0:r.Y0));
            }
        }
        assembly.ClearSelection2(true);
        sk.InsertSketch(true);
        var f=assembly.Extension.GetLastFeatureAdded();
        f.Name="SectionReferences";
        Check(f.Select2(false,0),"Select references");
        assembly.BlankSketch();
        assembly.ClearSelection2(true);
        var eq=assembly.GetEquationMgr();
        Check(eq.GetCount()==0,"Use a blank assembly template without equations");
        foreach(var d in dims)
        {
            Check(eq.Add2(-1,Formula(d.key,d.value),true)>=0,"Variable "+d.key);
            Check(eq.Add2(-1,$"\"{d.dim}@SectionReferences\" = \"{d.key}\"",true)>=0,"Link "+d.key);
        }
        eq.EvaluateAll();
        assembly.ForceRebuild3(false);
        foreach(var r in rules) Verify(r,true);
    }
    static string Formula(string key,double m)=>$"\"{key}\" = {m*1000:0.######}mm";
    void Verify(Rule r,bool seed)
    {
        var p=anchors[r.Id];
        Check(Math.Abs(p.X-(seed?r.X0:r.X))<1e-6&&Math.Abs(p.Y-(seed?r.Y0:r.Y))<1e-6,"Equation readback "+r.Id);
    }
    void Configure(Rule[] rules)
    {
        Activate(assembly);
        var eq=assembly.GetEquationMgr();
        foreach(var r in rules)
        foreach(bool x in new[]{true,false})
        {
            string key=r.Id+(x?"X":"Y");
            int i=Enumerable.Range(0,eq.GetCount()).Single(k=>eq.get_Equation(k).Split('=')[0].Trim()=="\""+key+"\"");
            eq.set_Equation(i,Formula(key,x?r.X:r.Y));
        }
        eq.EvaluateAll();
        assembly.ForceRebuild3(false);
        foreach(var r in rules)
        {
            Verify(r,false);
            var p=anchors[r.Id];
            if(r.Show) Insert(r.Id,p.X,p.Y,thick);
        }
        assembly.ViewZoomtofit2();
        Save(assembly,FileFor("Order.SLDASM"));
        Activate(drawing);
        drawing.ForceRebuild3(false);
    }
    double w,h,scale;
    double[] fixedPosition;
    Rect space;
    const string hidden="INN_Sections_Off";
    Layer off;
    void Master(Rule[] rules)
    {
        drawing=New("Drawing");
        ((Sheet)sheet.GetCurrentSheet()).GetSize(ref w,ref h);
        Check(w>.18 && h>.18,"Use a blank A4 or larger drawing");
        var layers=(LayerMgr)drawing.GetLayerManager();
        Check(layers.AddLayer(hidden,"Unused cutting lines",0,(int)swLineStyles_e.swLineCONTINUOUS,(int)swLineWeights_e.swLW_NORMAL)==1,"Create hidden layer");
        off=(Layer)layers.GetLayer(hidden);
        off.Visible=false;
        main=sheet.CreateDrawViewFromModelView3(FileFor("Order.SLDASM"),"*Front",w/2,h*.75,0);
        Check(main!=null,"Create front view");
        main.UseSheetScale=0;
        main.ScaleDecimal=Math.Min((w-.065)/.5,(h*.36-.02)/.22);
        main.Position=new double[]{w/2,h*.75};
        drawing.ForceRebuild3(false);
        fixedPosition=(double[])main.Position;
        scale=main.ScaleDecimal;
        space=new Rect(.012,.036,w-.024,Bounds(main).Y-.057);
        Check(space.H>0,"No section area");
        for(int i=0;i<rules.Length;i++)
        {
            var r=rules[i];
            var p=anchors[r.Id];
            Check(sheet.ActivateView(main.GetName2()),"Activate parent");
            drawing.ClearSelection2(true);
            var sk=drawing.SketchManager;
            sk.AddToDB=true;
            SketchSegment line;
            var pts=FullCut(r.Vertical,r.Vertical?p.X:p.Y);
            try {line=sk.CreateLine(pts[0],pts[1],0,pts[3],pts[4],0);}
            finally {sk.AddToDB=false;}
            Check(line!=null && line.Select4(false,null),"Section sketch "+r.Id);
            guides.Add(r.Id,(SketchLine)line);
            var v=sheet.CreateSectionViewAt5(w*(.23+.52*(i%2)),h*(.19+.19*(i/2)),0,Label(i),0,null,0);
            Check(v!=null && Cut(v)!=null,"Section "+r.Id);
            v.RemoveAlignment();
            v.UseParentScale=false;
            v.UseSheetScale=0;
            v.ScaleDecimal=scale;
            Cut(v).SetScaleWithModelChanges(false);
            sections.Add(r.Id,v);
            Console.WriteLine($"Master {Label(i)} {r.Id}: "+string.Join(", ",(double[])Cut(v).GetLineInfo()));
        }
        drawing.ClearSelection2(true);
        drawing.ForceRebuild3(false);
        CheckPrimary();
    }
    void CheckPrimary()
    {
        var pos=(double[])main.Position;
        Check(Math.Abs(scale-main.ScaleDecimal)<1e-6 && Math.Abs(pos[0]-fixedPosition[0])<1e-5 &&
              Math.Abs(pos[1]-fixedPosition[1])<1e-5,"Primary view moved or changed scale");
    }
    void Update(Rule[] rules)
    {
        for(int i=0;i<rules.Length;i++)
        {
            var r=rules[i];var view=sections[r.Id];var cut=Cut(view);
            // First vacate A through D to prevent duplicate intermediate labels.
            string temp=((char)('T'+i)).ToString();
            cut.SetLabel2(temp);
            Check(cut.GetLabel()==temp,"Temporary label "+r.Id);
            if(!r.Show)
            {
                cut.Layer=hidden;
                Check(cut.Layer==hidden,"Hide cutting line "+r.Id);
                view.SetVisible(false,false);
                continue;
            }
            var p=anchors[r.Id];
            double target=r.Vertical?p.X:p.Y;
            var pts=FullCut(r.Vertical,target);
            Console.WriteLine($"{r.Id}: plate {target*1000:F3} mm, view offset {Local(r.Vertical,target)*1000:F3} mm");
            // GetLineInfo may return only short display strokes. Do not write them
            // back as the cutting sketch. Move the original full-length line instead.
            VerifyCut((double[])cut.GetLineInfo(),r.Vertical,r.Cut(true),r.Id+" master");
            if(Math.Abs(target-r.Cut(true))<1e-8)continue;
            Check(sheet.ActivateView(main.GetName2()),"Activate parent "+r.Id);
            drawing.ClearSelection2(true);
            var guide=guides[r.Id];
            var start=(SketchPoint)guide.GetStartPoint2();
            var end=(SketchPoint)guide.GetEndPoint2();
            Check(start.SetCoords(pts[0],pts[1],0) && end.SetCoords(pts[3],pts[4],0),
                "Cannot move sketch endpoints "+r.Id);
            drawing.EditRebuild3();
            VerifyCut((double[])Cut(view).GetLineInfo(),r.Vertical,target,r.Id);
        }
        sheet.ActivateView("");
        drawing.ClearSelection2(true);
        int n=0;
        foreach(var r in rules.Where(x=>x.Show))
        {
            var v=sections[r.Id];
            Cut(v).SetLabel2(Label(n++));
            v.RemoveAlignment();
        }
        drawing.ForceRebuild3(false);
    }
    void PackViews(Rule[] rules)
    {
        var active=rules.Where(r=>r.Show).Select(r=>sections[r.Id]).ToArray();
        foreach(double factor in new[]{1,.9,.8,.7,.6,.5,.4,.3,.25})
        {
            foreach(var v in active) v.ScaleDecimal=scale*factor;
            drawing.ForceRebuild3(false);
            var sizes=active.Select(Bounds).Select(b=>new Rect(0,0,b.W+.012,b.H+.016)).ToArray();
            var slots=Pack(space,sizes);
            if(slots==null)continue;
            for(int i=0;i<active.Length;i++)
            {
                var v=active[i];var b=Bounds(v);var p=(double[])v.Position;
                v.Position=new double[]{p[0]+slots[i].X+.006-b.X,p[1]+slots[i].Y+.011-b.Y};
            }
            drawing.ForceRebuild3(false);
            Console.WriteLine($"Section scale {factor:P0} of master");
            return;
        }
        throw new Exception("No layout fits down to 25% of master. Review drawing.");
    }
    void VerifyProjection(Rule r,double[] strokes)
    {
        // Project the actual component origin independently from the sketch and CSV.
        var math=(MathUtility)sw.GetMathUtility();
        var origin=(MathPoint)math.CreatePoint(new double[3]);
        var model=(MathPoint)origin.MultiplyTransform(components[r.Id].Transform2);
        var projected=(MathPoint)model.MultiplyTransform(main.ModelToViewTransform);
        double[] xy=(double[])projected.ArrayData;
        int axis=r.Vertical?0:1;
        double onSheet=fixedPosition[axis]+scale*CutPosition(strokes,r.Vertical);
        Console.WriteLine($"{r.Id} sheet {(r.Vertical?"X":"Y")}: cut {onSheet*1000:F3}, component {xy[axis]*1000:F3} mm");
        Check(Math.Abs(xy[axis]-onSheet)<.00002,"Projected cut misses "+r.Id+"; export blocked");
    }
    void Validate(Rule[] rules)
    {
        CheckPrimary();
        var occupied=new List<Rect>();
        foreach(var r in rules)
        {
            var v=sections[r.Id];var c=Cut(v);
            Check(v.GetVisible()==r.Show,"Visibility "+r.Id);
            if(!r.Show){Check(!off.Visible&&c.Layer==hidden,"Unused line "+r.Id);continue;}
            Check(c.GetLabel()==Label(occupied.Count),"Label "+r.Id);
            double[] a=(double[])c.GetLineInfo();
            VerifyCut(a,r.Vertical,r.Cut(false),r.Id);
            VerifyProjection(r,a);
            var b=Bounds(v);
            Check(b.X>=space.X&&b.Y>=space.Y&&b.Right<=space.Right&&b.Top<=space.Top&&!occupied.Any(b.Hits),"Review placement "+r.Id);
            occupied.Add(b);
            Console.WriteLine($"{r.Id} visible as {c.GetLabel()} at {r.Cut(false)*1000} mm");
        }
    }
    public void Run(Rule[] rules)
    {
        Directory.CreateDirectory(root);
        Console.WriteLine(root);
        sw=(SldWorks)Activator.CreateInstance(Type.GetTypeFromProgID("SldWorks.Application",true));
        sw.Visible=true;
        int pref=(int)swUserPreferenceToggle_e.swInputDimValOnCreate;
        bool old=sw.GetUserPreferenceToggle(pref);
        try
        {
            sw.SetUserPreferenceToggle(pref,false);
            Console.WriteLine("Create sample solids");
            Part("Base");
            foreach(var r in rules.Where(r=>r.Show))Part(r.Id);
            assembly=New("Assembly");
            Save(assembly,FileFor("Order.SLDASM"));
            Insert("Base",0,0,0);
            Console.WriteLine("Create assembly reference sketch and equations");
            Layout(rules);
            Save(assembly,FileFor("Order.SLDASM"));
            Console.WriteLine("Create four predefined sections");
            Master(rules);
            Console.WriteLine("Change references and insert components");
            Configure(rules);
            Console.WriteLine("Update section positions, visibility and labels");
            Update(rules);
            PackViews(rules);
            Validate(rules);
            Save(drawing,FileFor("Sections.SLDDRW"));
            Validate(rules);
            int err=0,warn=0;
            var pdf=FileFor("Sections.pdf");
            Check(drawing.Extension.SaveAs(pdf,0,1,null,ref err,ref warn)&&err==0&&new FileInfo(pdf).Length>0,"PDF export "+err);
            var report=new List<string>{"ID,Original,Displayed,Axis,Original_mm,Order_mm,Scale,CenterX_mm,CenterY_mm"};
            for(int i=0;i<rules.Length;i++)
            {
                var r=rules[i];
                var v=sections[r.Id];
                string values=r.Show ? $"{v.ScaleDecimal:F5},{Bounds(v).X*1000+Bounds(v).W*500:F2},{Bounds(v).Y*1000+Bounds(v).H*500:F2}" : ",,";
                report.Add($"{r.Id},{Label(i)},{(r.Show?Cut(v).GetLabel():"Hidden")},{r.Axis},{r.Cut(true)*1000},{r.Cut(false)*1000},{values}");
            }
            File.WriteAllLines(FileFor("SectionMap.csv"),report);
            drawing.ViewZoomtofit2();
            Console.WriteLine("PASS - inspect section cuts, hatching and PDF. Demo only. "+pdf);
        }
        finally {sw.SetUserPreferenceToggle(pref,old);}
    }
}
