using System.Globalization;

record Rule(string Id,string Axis,double X0,double Y0,double X,double Y,bool Show)
{
    public bool Vertical=>Axis=="V";
    public double Cut(bool initial)=>Vertical?(initial?X0:X):(initial?Y0:Y);
}
record struct Rect(double X,double Y,double W,double H)
{
    public double Right=>X+W;
    public double Top=>Y+H;
    public bool Hits(Rect other)=>X<other.Right && Right>other.X && Y<other.Top && Top>other.Y;
}
static class Plan
{
    public static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidOperationException(why);
    }
    public static string Label(int index)=>((char)('A'+index)).ToString();
    public static Rule[] Rules(string mask)
    {
        var rows=File.ReadLines("SectionViewRules.csv").Skip(1).Where(s=>s.Trim()!="").ToArray();
        string[] ids=["Boss","Block","Bush","Bracket"];
        Check(rows.Length==4 && (mask=="" || (mask.Length==4 && mask.All(c=>c=='0'||c=='1'))),"Use four CSV rows and a four-bit mask (e.g. 1011).");
        var rules=new List<Rule>();
        for(int i=0;i<4;i++)
        {
            var f=rows[i].Split(',',StringSplitOptions.TrimEntries);
            Check(f.Length==7 && f[0]==ids[i] && f[1] is "V" or "H" && f[6] is "YES" or "NO","Invalid row for "+ids[i]);
            double M(int n)=>double.Parse(f[n],CultureInfo.InvariantCulture)/1000;
            var r=new Rule(f[0],f[1],M(2),M(3),M(4),M(5),mask==""?f[6]=="YES":mask[i]=='1');
            Check(r.X is >.035 and <.465 && r.Y is >.035 and <.185 && r.X0 is >0 and <.5 && r.Y0 is >0 and <.22,"Outside base: "+r.Id);
            foreach(var a in rules)
            {
                Check(!r.Show || !a.Show || Math.Abs(a.X-r.X)>.066 || Math.Abs(a.Y-r.Y)>.066,"Component envelopes overlap");
                if(a.Axis==r.Axis)
                    Check(Math.Abs(a.Cut(true)-r.Cut(true))>.001 && (!a.Show||!r.Show||Math.Abs(a.Cut(false)-r.Cut(false))>.001),"Coincident cutting lines");
            }
            rules.Add(r);
        }
        return rules.ToArray();
    }
    // Try every row order at one scale before allowing a reduction.
    public static Rect[] Pack(Rect area,Rect[] sizes)
    {
        var placed=new Rect[sizes.Length];
        var taken=new bool[sizes.Length];
        bool Place(int n)
        {
            if(n==sizes.Length) return true;
            double[] xs=[area.X,..placed.Where((p,j)=>taken[j]).Select(p=>p.Right)];
            double[] ys=[area.Y,..placed.Where((p,j)=>taken[j]).Select(p=>p.Top)];
            for(int i=0;i<sizes.Length;i++)
            {
                if(taken[i]) continue;
                foreach(double y in ys.Order()) foreach(double x in xs.Order())
                {
                    var r=sizes[i] with { X=x,Y=y };
                    if(r.Right>area.Right+1e-8||r.Top>area.Top+1e-8||placed.Where((p,j)=>taken[j]).Any(r.Hits)) continue;
                    placed[i]=r; taken[i]=true;
                    if(Place(n+1)) return true;
                    taken[i]=false;
                }
            }
            return false;
        }
        return Place(0)?placed:null;
    }
    // GetLineInfo can describe one straight cut with several separate strokes.
    // Each stroke supplies two XYZ triples. Preserve their order and end gaps.
    public static double CutPosition(double[] points,bool vertical)
    {
        Check(points is {Length:>=6} && points.Length%6==0 && points.All(double.IsFinite),
            "Expected pairs of finite XYZ endpoints from GetLineInfo");
        int axis=vertical?0:1;
        double value=points[axis];
        for(int i=axis+3;i<points.Length;i+=3)
            Check(Math.Abs(points[i]-value)<1e-6,"Expected collinear section strokes on the selected axis");
        return value;
    }
    // The front view is unrotated and the plate defines its entire XY envelope.
    // CSV coordinates use the lower left. Drawing sketch coordinates use the
    // view centre, at model scale. Only sheet coordinates include view scale.
    public const double Width=.500, Height=.220;
    public static double Local(bool vertical,double target)=>target-(vertical?Width:Height)/2;
    public static double[] FullCut(bool vertical,double target)
    {
        Check(target>0 && target<(vertical?Width:Height),"Cut outside plate");
        double axis=Local(vertical,target);
        double extent=(vertical?Height:Width)/2+.012;
        return vertical?[axis,-extent,0,axis,extent,0]:[-extent,axis,0,extent,axis,0];
    }
    public static void VerifyCut(double[] a,bool vertical,double target,string id)
    {
        double actual=CutPosition(a,vertical)+(vertical?Width:Height)/2;
        Check(Math.Abs(actual-target)<1e-5,$"{id} line at {actual*1000:F3} mm, expected {target*1000:F3} mm");
        var span=a.Where((_,i)=>i%3==(vertical?1:0)).ToArray();
        double half=(vertical?Height:Width)/2;
        Check(span.Min()<=-half+1e-5 && span.Max()>=half-1e-5,
            $"{id} line fails to span plate: {span.Min()*1000:F2} to {span.Max()*1000:F2} mm");
    }
    static void StrokeTests()
    {
        // Captured SOLIDWORKS output, in metres.
        foreach(var (x,target) in new[]{(.06999999999999995,.090),(.19000000000000006,.215),(.32000000000000006,.300)})
            Test([x,.02118856419696269,0,x,-.010955936493327267,0,x,.23095593649332735,0,x,.19879536355269212,0],true,target);
        double y=.17500000000000004;
        Test([.02118856419696269,y,0,-.010955936493327156,y,0,.510955936493327,y,0,.4787953635526919,y,0],false,.160);
        foreach(var (vertical,coordinate,expected) in new[]{(true,.090,-.160),(true,.215,-.035),(true,.300,.050),(false,.160,.050)})
        {
            var cut=FullCut(vertical,coordinate);
            Check(Math.Abs(CutPosition(cut,vertical)-expected)<1e-9,"Option 2 view-centre regression");
        }
        Console.WriteLine("PASS option 2: X -160, -35, +50 and Y +50 mm; rejected all four old cuts");
        bool rejected=false;
        try { VerifyCut([-.16,-.015,0,-.16,.015,0],true,.09,"short line"); }
        catch(InvalidOperationException){rejected=true;}
        Check(rejected,"Truncated section was accepted");
        foreach(double[] bad in new double[][]{[],[1,2,3],[1,0,0,1,1,0,1,1,0,2,2,0],[1,0,0,1,1,double.NaN]})
        {
            try { CutPosition(bad,true); }
            catch(InvalidOperationException) {continue;}
            throw new Exception("Invalid stroke array accepted");
        }
        Console.WriteLine("PASS four captured split lines, full-length cuts, truncated and invalid inputs");
        static void Test(double[] original,bool vertical,double target)
        {
            bool rejected=false;
            try {VerifyCut(original,vertical,original[vertical?0:1],"old uncentred cut");}
            catch(InvalidOperationException){rejected=true;}
            Check(rejected,"Accepted the previous false pass");
            var centered=(double[])original.Clone();
            for(int i=0;i<centered.Length;i+=3){centered[i]-=.250;centered[i+1]-=.110;}
            VerifyCut(centered,vertical,original[vertical?0:1],"centred split cut");
            var line=FullCut(vertical,target);
            Check(line.Length==6,"Single sketch segment required");
            VerifyCut(line,vertical,target,"target");
        }
    }
    static void Tests()
    {
        StrokeTests();
        for(int i=0;i<16;i++)
        {
            var rules=Rules(Convert.ToString(i,2).PadLeft(4,'0'));
            var shown=rules.Where(r=>r.Show).ToArray();
            Check(shown.Length==System.Numerics.BitOperations.PopCount((uint)i),"Mask");
            var size=shown.Select(r=>new Rect(0,0,r.Vertical?.09:.17,.055)).ToArray();
            var p=Pack(new(0,0,.38,.14),size);
            Check(p!=null && p.All(r=>r.Right<=.38001&&r.Top<=.14001),"Bounds");
            for(int j=0;j<p.Length;j++) Check(!p.Take(j).Any(p[j].Hits),"Overlap");
            foreach(var r in shown)
            {
                VerifyCut(FullCut(r.Vertical,r.Cut(false)),r.Vertical,r.Cut(false),r.Id);
            }
        }
        Check(Pack(new(0,0,1,1),[new(0,0,2,1)])==null && Pack(new(0,0,1,1),[new(0,0,1,.5)])!=null,"Scale fallback");
        Console.WriteLine("PASS 16 masks, line moves, layout bounds, overlap and smaller-scale fit");
    }
    [STAThread]
    static int Main(string[] args)
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        try
        {
            if(args.Contains("--test")) {Tests();return 0;}
            var rules=Rules(args.FirstOrDefault(a=>!a.StartsWith("--"))??"");
            int j=0;
            foreach(var r in rules) Console.WriteLine($"{r.Id}: {(r.Show?Label(j++):"hidden")} {r.Axis} {r.Cut(true)*1000} -> {r.Cut(false)*1000} mm");
            if(args.Contains("--plan"))return 0;
            if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows SOLIDWORKS required");
            new Demo().Run(rules);
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine("STOP "+e);return 1;}
    }
}
