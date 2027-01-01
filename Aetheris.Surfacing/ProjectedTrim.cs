using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public sealed record ProjectedOutline(string StableId,string Plane,double X,double Y,double RadiusX,double RadiusY);
public sealed record TrimEvidence(string Outline,string Plane,string SplitSide,int Spans,
    double CenterU,double CenterV,double RadiusU,double RadiusV,
    double StartFraction,double EndFraction,double MaximumProjectionErrorMm,double MaximumLiftErrorMm)
{
    public string OutlineKind { get; init; } = "Conic";
    public string RetainedSide { get; init; } = "Outside";
    public string GapMode { get; init; } = "Projected";
    public string? GapOn { get; init; }
    public double MaximumGapFitErrorMm { get; init; }
    public double GapMm { get; init; }
    public double RecessMm { get; init; }
    public double MaximumRecessResidualMm { get; init; }
    public int WireCount { get; init; } = 1;
}
internal sealed record SheetSegment(string Name,BSpline3Curve Curve,PcurveGeometry Trace);

/// <summary>Directed outer and optional inner wires on a graph, with paired spatial and UV edges.</summary>
public sealed partial class ProjectedTrim
{
    public TrimEvidence Evidence { get; private set; }
    internal IReadOnlyList<SheetSegment> Segments { get; }
    private ProjectedTrim(TrimEvidence evidence,IReadOnlyList<SheetSegment> segments)
        => (Evidence,Segments)=(evidence,segments);

    private IReadOnlyList<IReadOnlyList<SheetSegment>> Inserts { get; init; } = [];
    internal int OuterCount { get; private init; }
    internal IEnumerable<IReadOnlyList<SheetSegment>> Loops
    {
        get
        {
            yield return OuterCount == 0 ? Segments : Segments.Take(OuterCount).ToArray();
            foreach(var wire in Inserts) yield return wire;
            if (OuterCount > 0) yield return Segments.Skip(OuterCount).ToArray();
        }
    }
    public int LoopCount => OuterCount == 0 ? 1+Inserts.Count : 2;
    internal PeriodicOutline? SourceOutline { get; init; }
    internal Func<double,double,bool>? Mask { get; private init; }
    public bool Contains(double u,double v)
    {
        if (Mask != null) return u>=0 && u<=1 && v>=0 && v<=1 && Mask(u,v);
        var x=(u-Evidence.CenterU)/Evidence.RadiusU;
        var y=(v-Evidence.CenterV)/Evidence.RadiusV;
        return u>=0 && u<=1 && v>=0 && v<=1 && x*x+y*y>=1;
    }

    public IEnumerable<IReadOnlyList<SurfaceParameterPoint>> Traces(int samples)
    {
        var cuts = Segments.Where(e=>e.Name.StartsWith("Trim",StringComparison.Ordinal)).ToArray();
        var n = Math.Max(4,samples/cuts.Length);
        foreach(var cut in cuts)
            yield return Enumerable.Range(0,n+1).Select(i=>cut.Trace.Evaluate(i/(double)n)).ToArray();
    }

    public SurfaceParameterPoint At(double t)
    {
        var cuts=Segments.Where(e=>e.Name.StartsWith("Trim",StringComparison.Ordinal)).ToArray();
        var index=Math.Clamp((int)(t*cuts.Length),0,cuts.Length-1);
        return cuts[index].Trace.Evaluate(t*cuts.Length-index);
    }

    private const double FitTolerance = 5e-8;
    private readonly record struct Sample(Point3D UV,Vector3D Duv,Point3D P,Vector3D Dp);

    internal static (double X,double Y,double W,double H) Graph(BSplineSurfaceWithKnots spline,string plane)
    {
        (double X,double Y) Project(Point3D p) => HeightSurface.Project(plane,p);
        var (x0,y0) = Project(spline.ControlPoints[0][0]);
        var (x1,y1) = Project(spline.ControlPoints[^1][^1]);
        double w=x1-x0, h=y1-y0;
        const string graph = "Use a graph running in the positive axes of the Curve2 plane. Projection must be affine and single-valued.";
        if (!(w>0 && h>0)) throw new ArgumentException(graph);
        // Prove the entire projection affine from the B-spline coefficients.
        var us = HeightSurface.Greville(spline.DegreeU,spline.KnotValuesU,spline.KnotMultiplicitiesU);
        var vs = HeightSurface.Greville(spline.DegreeV,spline.KnotValuesV,spline.KnotMultiplicitiesV);
        for (int i=0;i<us.Length;i++)
        for (int j=0;j<vs.Length;j++)
        {
            var (x,y) = Project(spline.ControlPoints[i][j]);
            if (Math.Abs(x-x0-w*us[i])>1e-9 || Math.Abs(y-y0-h*vs[j])>1e-9)
                throw new ArgumentException(graph);
        }
        return (x0,y0,w,h);
    }

    internal static ProjectedTrim Create(BSplineSurfaceWithKnots spline,ProjectedOutline outline)
    {
        var jets = new CubicSurfaceJets(spline);
        var (x0,y0,w,h)=Graph(spline,outline.Plane);
        double cx=(outline.X-x0)/w, cy=(outline.Y-y0)/h, rx=outline.RadiusX/w, ry=outline.RadiusY/h;
        if (!(rx>0 && ry>0 && double.IsFinite(cx+cy+rx+ry)))
            throw new ArgumentException("Supply finite coordinates and positive radii.");
        // Work in coordinates along the crossed edge and into the panel.
        (double Along,double In,double A,double B)[] frames =
            [(cx,cy,rx,ry),(cy,1-cx,ry,rx),(1-cx,1-cy,rx,ry),(1-cy,cx,ry,rx)];
        var side = Array.FindIndex(frames,f=>Math.Abs(f.In)<f.B);
        const string crossing = "The outline must cross one panel side twice. Keep it clear of the other sides and avoid tangencies.";
        var interior=side<0 && cx>rx && cy>ry && cx+rx<1 && cy+ry<1;
        if (interior) side=0;
        if (side<0) throw new ArgumentException(crossing);
        var (center,inset,a,b) = frames[side];
        var margin = Math.Max(1e-9,1e-5/Math.Min(w,h));
        if (interior && cy-ry<=margin) throw new ArgumentException(crossing);
        if (center-a<=margin || center+a>=1-margin || inset+b>=1-margin || !interior && b-Math.Abs(inset)<=margin)
            throw new ArgumentException(crossing);
        var angle = interior ? 0 : Math.Asin(-inset/b);
        var start = Math.PI-angle;
        var sweep = angle-start;
        var left = center-a*Math.Cos(angle);
        var right = center+a*Math.Cos(angle);
        if (right-left<margin) throw new ArgumentException(crossing);
        Sample At(double along,double inward,double ds,double dn)
        {
            var (u,v,du,dv) = side switch
            {
                0 => (along,inward,ds,dn), 1 => (1-inward,along,-dn,ds),
                2 => (1-along,1-inward,-ds,-dn), _ => (inward,1-along,dn,-ds)
            };
            var p = jets.Evaluate(u,v);
            return new(new(u,v,0),new(du,dv,0),p.Point,p.Du*du+p.Dv*dv);
        }
        Sample Arc(double t)
        {
            var (sin,cos) = Math.SinCos(start+sweep*t);
            return At(center+a*cos,!interior && (t==0 || t==1) ? 0 : inset+b*sin,-sweep*a*sin,sweep*b*cos);
        }

        var segments = SurfacePatchBrepMaterializer.Rectangle(spline).ToList();
        var label = segments[side].Name;
        var fit=new EdgeFit(jets);
        SheetSegment Fit(string name,Func<double,Sample> sample,bool conic=false)
        {
            // Seed at support breaks so a narrow span cannot hide between probes.
            var cuts = new SortedSet<double>{0,1};
            var first=sample(0).UV;
            var last=sample(1).UV;
            void Cut(double t)
            {
                if (t>1e-10 && t<1-1e-10) cuts.Add(t);
            }
            void Breaks(IReadOnlyList<double> values,double x,double y,double c,double radius,bool horizontal)
            {
                foreach (var k in values.Skip(1).SkipLast(1))
                {
                    if (!conic)
                    {
                        if (x!=y) Cut((k-x)/(y-x));
                        continue;
                    }
                    var offset=(k-c)/radius;
                    if (Math.Abs(offset)>1) continue;
                    // Convert the U or V crossing into a station on the conic.
                    var sign = horizontal ? (side is 0 or 3 ? 1 : -1) : (side is 0 or 1 ? 1 : -1);
                    var cosine = horizontal == (side is 0 or 2);
                    var theta = cosine ? Math.Acos(sign*offset) : Math.Asin(sign*offset);
                    foreach (var root in new[]{theta,cosine ? -theta : Math.PI-theta})
                    for (int shift=-1;shift<=1;shift++) Cut((root+shift*2*Math.PI-start)/sweep);
                }
            }
            Breaks(spline.KnotValuesU,first.X,last.X,cx,rx,true);
            Breaks(spline.KnotValuesV,first.Y,last.Y,cy,ry,false);
            return fit.Fit(name,sample,cuts);
        }
        if (interior)
        {
            sweep=-Math.PI/2;
            for(int i=0;i<4;i++)
            {
                start=-i*Math.PI/2;
                segments.Add(Fit($"Trim{i+1}",Arc,true));
            }
            return new(new(outline.StableId,outline.Plane,"Interior",segments.Skip(4).Sum(e=>e.Curve.KnotValues.Count-1),
                cx,cy,rx,ry,0,1,fit.Projection,fit.Lift) { WireCount=2 },segments) { OuterCount=4 };
        }
        var arch=Fit("Trim",Arc,conic:true);
        segments.RemoveAt(side);
        segments.InsertRange(side,[
            Fit(label+"Start",t=>At(t*left,0,left,0)),arch,
            Fit(label+"End",t=>At(right+t*(1-right),0,1-right,0))]);
        return new(new(outline.StableId,outline.Plane,label,arch.Curve.KnotValues.Count-1,cx,cy,rx,ry,left,right,fit.Projection,fit.Lift),segments);
    }

    // Elevate the cubic endpoint Hermite interpolant to degree five.
    // Only the two middle poles remain free. Interpolating at thirds
    // avoids a second-derivative convention at a C1 support break.
    internal static Point3D[] QuinticSpan(Point3D x,Vector3D d,Point3D y,Vector3D e,Point3D m,Point3D n)
    {
        Vector3D Error(double t,Point3D value) =>
            value-(x+(y-x)*(t*t*(3-2*t))+d*(t*(1-t)*(1-t))+e*(-t*t*(1-t)));
        var r=Error(1d/3,m);
        var s=Error(2d/3,n);
        return [x,x+d*.2,x+(y-x)*.3+d*.2+e*(-.1)+(r*2-s)*(81d/40),
            y+(x-y)*.3+e*(-.2)+d*.1+(s*2-r)*(81d/40),y+e*(-.2),y];
    }

    private sealed class EdgeFit(CubicSurfaceJets? jets)
    {
        internal double Projection { get; private set; }
        internal double Lift { get; private set; }
        internal SheetSegment Fit(string name,Func<double,Sample> sample,SortedSet<double> cuts)
        {
            var knots = new List<double>{0};
            var world = new List<Point3D>();
            var plane = new List<Point3D>();
            void Split(double t0,Sample p,double t1,Sample q,int depth)
            {
                var dt = t1-t0;
                var s1 = sample(t0+dt/3);
                var s2 = sample(t1-dt/3);
                var poles=QuinticSpan(p.P,p.Dp*dt,q.P,q.Dp*dt,s1.P,s2.P);
                var trial=new BSpline3Curve(5,poles,[6,6],[0,1],"UNSPECIFIED",false,false,"UNSPECIFIED");
                for (int j=1;j<8;j++)
                {
                    double t=j/8d;
                    var exact=sample(t0+dt*t);
                    var predicted=trial.Evaluate(t);
                    if ((predicted-exact.P).Length<=FitTolerance) continue;
                    if (depth>=20 || knots.Count>=8192)
                        throw new ArgumentException("Projected trim exceeded its fit budget. Reduce curvature or split the surface.");
                    var mid=(t0+t1)/2;
                    var m=sample(mid);
                    Split(t0,p,mid,m,depth+1);
                    Split(mid,m,t1,q,depth+1);
                    return;
                }
                // With multiplicity four each shared C1 vertex is implicit.
                var begin=t0==0 ? 0 : 1;
                var end=t1==1 ? 6 : 5;
                world.AddRange(poles[begin..end]);
                plane.AddRange(QuinticSpan(p.UV,p.Duv*dt,q.UV,q.Duv*dt,s1.UV,s2.UV)[begin..end]);
                knots.Add(t1);
            }
            var previous=0d;
            foreach (var t in cuts.Skip(1))
            {
                if (t!=1 && (t-previous<1e-10 || 1-t<1e-10)) continue;
                Split(previous,sample(previous),t,sample(t),0);
                previous=t;
            }
            var stations=knots.ToArray();
            BSpline3Curve Curve(List<Point3D> points) => new(5,points,
                [6,.. Enumerable.Repeat(4,stations.Length-2),6],stations,"UNSPECIFIED",false,false,"UNSPECIFIED");
            var curve=Curve(world);
            var trace=Curve(plane);
            // Use a different grid to check the actual two splines, including lift error.
            for (int i=0;i<stations.Length-1;i++)
            for (int j=0;j<=11;j++)
            {
                var t=SurfaceReview.At(stations,i,j/11d);
                var p=curve.Evaluate(t);
                var uv=trace.Evaluate(t);
                if (uv.X is < -1e-12 or > 1.000000000001 || uv.Y is < -1e-12 or > 1.000000000001)
                    throw new ArgumentException("Projected trim leaves the panel domain. Increase clearance to the sides.");
                if (jets!=null)
                {
                    var actual=jets.Evaluate(Math.Clamp(uv.X,0,1),Math.Clamp(uv.Y,0,1));
                    Lift=Math.Max(Lift,(actual.Point-p).Length);
                }
                Projection=Math.Max(Projection,(sample(t).P-p).Length);
            }
            if (!(Lift<=2e-7 && Projection<=2e-7))
                throw new ArgumentException("Projected edge lost agreement with the support. Split the surface or simplify the outline.");
            return new(name,curve,PcurveGeometry.Polynomial(new(0,1),trace));
        }
    }
}
