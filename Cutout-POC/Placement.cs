// Sheet-space coordinates in metres. Keep dimension references independent of placement.
sealed class Placement(Box panel, Box[] holes, double width, double height, double offset, double pitch)
{
    readonly List<(Box Line,Box Label,bool Horizontal)> used=new();
    static bool Hits(Box a,Box b) =>
        a.L<b.R && a.R>b.L && a.B<b.T && a.T>b.B;

    readonly Dictionary<(int,bool,bool),Pt> locations=new();
    public Pt At(int id,bool horizontal,bool size)=>locations[(id,horizontal,size)];
    public void Arrange(Box[] boxes)
    {
        var requests=new List<(int Id,bool Horizontal,bool Size,bool Low)>{
            (0,true,true,false),(0,false,true,false)};
        for(int i=0;i<boxes.Length;i++)
        {
            // Short spans leave the fewest choices.
            requests.Add((i,false,false,boxes[i].Bottom));
        }
        for(int i=0;i<boxes.Length;i++) requests.Add((i,true,false,boxes[i].Left));
        int budget=5000;
        bool Search(int n)
        {
            if(n==requests.Count) return true;
            if(--budget<0) return false;
            var (id,horizontal,size,low)=requests[n];
            foreach(var c in Options(id,horizontal,size,low).OrderBy(c=>c.Score))
            {
                used.Add((c.Line,c.Text,horizontal));
                locations[(id,horizontal,size)]=c.Point;
                if(Search(n+1)) return true;
                used.RemoveAt(used.Count-1);
                if(budget<0) break;
            }
            return false;
        }
        Plan.Require(Search(0),$"No clear layout found for {boxes.Length} cutouts on {width*1000} x {height*1000} mm with offset {offset*1000}, pitch {pitch*1000}. Check spacing.");
    }
    IEnumerable<(Pt Point,Box Line,Box Text,double Score)> Options(int id,bool horizontal,bool size,bool low)
    {
        var b=holes[id];
        double start=horizontal?b.L:b.B, end=horizontal?b.R:b.T;
        double near=low?start:end;
        double datum=horizontal?(low?panel.L:panel.R):(low?panel.B:panel.T);
        double lo=size?start:Math.Min(near,datum), hi=size?end:Math.Max(near,datum);
        // Pull the value toward the measured cutout on long spans.
        double label=size?(start+end)/2:near+(low?-1:1)*Math.Min(.012,(hi-lo)/2);
        double min=horizontal?b.B:b.L, max=horizontal?b.T:b.R;
        for(int i=0;i<=holes.Length+6;i++)
        foreach(bool positive in new[]{size,!size})
        {
            double distance=offset+i*pitch;
            double lane=positive?max+distance:min-distance;
            double x=horizontal?label:lane, y=horizontal?lane:label;
            // Estimate an aligned label footprint, including the quantity prefix.
            double half=horizontal ? (size ? .010 : .006) : .0035;
            Box text=new(x-half,y-(horizontal ? .003 : (size ? .010 : .006)),x+half,y+(horizontal ? .003 : (size ? .010 : .006)));
            if(text.L<.006 || text.R>width-.006 || text.B<.035 || text.T>height-.025) continue;
            Box line=horizontal?new(lo,lane-.001,hi,lane+.001):new(lane-.001,lo,lane+.001,hi);
            if(holes.Any(h=>Hits(h,text)||Hits(h,line))) continue;
            if(used.Any(u=>Hits(text,u.Label)||Hits(text,u.Line)||Hits(line,u.Label)||
                (horizontal==u.Horizontal && Hits(line,u.Line)))) continue;
            // Prefer a short offset and avoid perpendicular crossings at the same distance.
            double score=distance+.002*used.Count(u=>Hits(line,u.Line));
            yield return (new Pt(x,y),line,text,score);
        }
    }

    public static void Test(Box[] boxes,double width,double height,double first,double gap)
    {
        var fit=Plan.FitSheet(width,height,boxes.Length,first,gap);
        double s=fit.Scale/1000;
        double x=fit.X-Plan.W*s/2,y=fit.Y-Plan.H*s/2;
        Box Map(Box b)=>new(x+s*b.L,y+s*b.B,x+s*b.R,y+s*b.T);
        var projected=boxes.Select(Map).ToArray();
        var planner=new Placement(Map(new(0,0,Plan.W,Plan.H)),projected,width,height,first,gap);
        planner.Arrange(boxes);
        var sizeX=planner.At(0,true,true);
        var sizeY=planner.At(0,false,true);
        Plan.Require(Plan.Near(sizeX.X,(projected[0].L+projected[0].R)/2) &&
                     Plan.Near(sizeY.Y,(projected[0].B+projected[0].T)/2),"Seed labels");
        for(int i=0;i<boxes.Length;i++)
        {
            var b=boxes[i]; var p=projected[i];
            var dx=planner.At(i,true,false);
            var dy=planner.At(i,false,false);
            Plan.Require(Math.Abs(dx.X-(b.Left?p.L:p.R))<=.012001 &&
                         Math.Abs(dy.Y-(b.Bottom?p.B:p.T))<=.012001,"Local label distance");
        }
    }
}
