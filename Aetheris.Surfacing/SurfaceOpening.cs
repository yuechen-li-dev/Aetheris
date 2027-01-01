using Aetheris.Kernel.Core.Geometry.Surfaces;
using P = Aetheris.Surfacing.OutlineVertex;

namespace Aetheris.Surfacing;

public readonly record struct OpeningGuide(double First,double Second,double Height);
public sealed record OpeningEvidence(string Skin,string Outline,string Plane,int FreeHeights,int Refinements,
    string Layout,PatchLayoutScore[] Layouts,P[][] Quads,PatchVertex[] InteriorVertices,
    string Fairing,JunctionCandidate[] Candidates,int StationCount,double? ToleranceMm,SurfaceJoin[] Joins);

/// <summary>Recover the interior of a polygonal hole using only the surviving
/// skin and optional measurements. The solved graph owns shape. Its local
/// restrictions meet even at vertices of arbitrary valence.</summary>
public static class SurfaceOpening
{
    public static PanelConstruction Fill(string id,PanelConstruction skin,string outline,string plane,
        P[] polygon,OpeningGuide[] guides,double? tolerance)
    {
        var master=skin.Support.BSplineSurfaceWithKnots ??
            throw new ArgumentException("Use a cubic graph as the surrounding skin.");
        if (skin.Opening!=null) throw new ArgumentException("Use a skin with one opening at a time.");
        var (x,y,w,h)=SurfaceJunction.CheckGraph(master,plane);
        var layout=OpeningLayout.Plan(polygon);
        if (polygon.Any(p=>p.X<=x+1e-6 || p.X>=x+w-1e-6 || p.Y<=y+1e-6 || p.Y>=y+h-1e-6))
            throw new ArgumentException("Keep the entire opening strictly inside the skin.");
        double Height(Aetheris.Kernel.Core.Math.Point3D p)=>plane=="XY" ? p.Z : plane=="XZ" ? p.Y : p.X;
        var inside=ProjectedTrim.PolygonMask(polygon,true,x,y,w,h);
        var samples=guides.Select(g=>(U:(g.First-x)/w,V:(g.Second-y)/h,g.Height)).ToArray();
        if (samples.Length>256 || samples.Any(g=>!double.IsFinite(g.U+g.V+g.Height) || !inside(g.U,g.V)) ||
            (samples.Length>0 ? !(tolerance is >0 && double.IsFinite(tolerance.Value)) : tolerance!=null))
            throw new ArgumentException("Pair up to 256 interior guideStations with a positive maxGuideError, or omit both.");
        var net=new OpeningNet(x,y,w,h,master.ControlPoints.Select(r=>r.Select(Height).ToArray()).ToArray());
        int refinements=0;
        if (net.U>48 || net.V>48) throw new ArgumentException("Use at most 48 spans per axis for a local repair.");
        var (mask,count)=net.Mask(polygon,inside);
        while (count==0 && Math.Max(net.U,net.V)<=24)
        {
            net=net.Refine();
            refinements++;
            (mask,count)=net.Mask(polygon,inside);
        }
        if (count is 0 or >1024)
            throw new ArgumentException($"Opening has {count} free heights. Use a closer frame or adjust the cubic grid to free 1–1024 controls.");
        var solve=new JunctionFairing(mask,w,h,samples);
        var trials=new List<(OpeningNet Net,PanelConstruction Patch,JunctionCandidate Score)>();
        void Try(string label,int order,double attraction)
        {
            var fitted=net with { Poles=solve.Solve(order,attraction) };
            var patch=fitted.Construct(id,plane);
            var jets=new CubicSurfaceJets(patch.Support.BSplineSurfaceWithKnots!);
            var misses=samples.Select(g=>Math.Abs(Height(jets.Evaluate(g.U,g.V).Point)-g.Height)).ToArray();
            double peak=misses.DefaultIfEmpty().Max();
            double rms=Math.Sqrt(misses.Select(m=>m*m).DefaultIfEmpty().Average());
            var (normal,ray)=SurfaceJunction.Variation(jets,w,h,net.U+3,net.V+3);
            var utility=SurfaceJunction.Utility(w,h,normal,ray,rms,tolerance);
            trials.Add((fitted,patch,new(label,peak,rms,normal,ray,utility,
                peak>tolerance ? FormattableString.Invariant($"Guide miss {peak:G6} mm exceeds {tolerance:G6} mm.") : null)));
        }
        SurfaceJunction.EvaluateTrials(Try,samples.Length>0);
        var scores=trials.Select(t=>t.Score).ToArray();
        var winner=trials[SurfaceJunction.Choose(scores)];
        // Discard hidden placeholder poles even in the exported outer
        // face. Keep the original master for the independent rim checks.
        var restored=winner.Patch.Support.BSplineSurfaceWithKnots!;
        var sheets=new List<(BSplineSurfaceWithKnots,ProjectedTrim?)>
            { (restored,ProjectedTrim.Clip(restored,outline,plane,layout.Rim,false)) };
        var pending=new Dictionary<(P,P),(int Face,CubicSurfaceJets Jets,OpeningNet Domain)>();
        var joins=new List<SurfaceJoin>();
        var outer=new CubicSurfaceJets(master);
        for(int i=0;i<layout.Rim.Length;i++)
            pending.Add((layout.Rim[(i+1)%layout.Rim.Length],layout.Rim[i]),(0,outer,net));
        foreach(var q in layout.Quads)
        {
            int face=sheets.Count;
            var local=winner.Net.Restrict(q);
            var support=local.Construct(id+"/sector"+face,plane).Support.BSplineSurfaceWithKnots!;
            var jets=new CubicSurfaceJets(support);
            sheets.Add((support,ProjectedTrim.Clip(support,outline,plane,q,true)));
            for(int i=0;i<4;i++)
            {
                var a=q[i]; var b=q[(i+1)%4];
                if (!pending.Remove((b,a),out var neighbor))
                {
                    if (!pending.TryAdd((a,b),(face,jets,local))) throw new ArgumentException("Duplicate sector edge.");
                    continue;
                }
                var acc=new SurfaceReview.JoinAccumulator();
                var d=neighbor.Domain;
                int steps=8*Math.Max(net.U,net.V);
                for(int k=0;k<=steps;k++)
                {
                    double t=(double)k/steps,px=a.X+(b.X-a.X)*t,py=a.Y+(b.Y-a.Y)*t;
                    var left=neighbor.Jets.Evaluate((px-d.X)/d.W,(py-d.Y)/d.H);
                    var right=jets.Evaluate((px-local.X)/local.W,(py-local.Y)/local.H);
                    double u=(px-x)/w,v=(py-y)/h;
                    acc.Observe(SurfaceReview.Compare(left,right,u,v),u,v);
                }
                var seam=acc.Finish($"{neighbor.Face} / {face}",i);
                if (seam.Status!="G2WithinSampledTolerance")
                    throw new ArgumentException($"Opening seam {seam.Axis} failed G2 ({seam.Status}).");
                joins.Add(seam);
            }
        }
        if (pending.Count!=0) throw new ArgumentException("Unpaired opening edges. Check the outline.");
        return winner.Patch with
        {
            PartitionedSheet=SurfacePatchBrepMaterializer.SewOpening(sheets),
            Opening=new(skin.StableId,outline,plane,count,refinements,layout.Selected,layout.Trials,layout.Quads,
                layout.Interior,winner.Score.Name,scores,samples.Length,tolerance,joins.ToArray()),
            Provenance=[new(id+":frame",skin.StableId,"fillG2"),new(id+":rim",outline,"opening")],
            Approximation=winner.Patch.Approximation! with
            { SamplingPolicy="Exact relative to the recovered net. Inspect opening joins and guide errors separately." }
        };
    }
}
