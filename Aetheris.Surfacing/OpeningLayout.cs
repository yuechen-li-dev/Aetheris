using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;
using P = Aetheris.Surfacing.OutlineVertex;

namespace Aetheris.Surfacing;

public sealed record PatchLayoutScore(string Name,int Patches,double MinimumQuality,int MaxValence,double Utility);
public sealed record PatchVertex(P Location,int Valence);

/// <summary>Partition a simple polygon into convex cells, then split each cell
/// at the same midpoint on either side of every shared edge. No T junctions.</summary>
internal sealed record OpeningLayout(P[] Rim,P[][] Quads,PatchVertex[] Interior,string Selected,PatchLayoutScore[] Trials)
{
    private static double Cross(P a,P b,P c)=>(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
    private static double Length(P a,P b)=>double.Hypot(b.X-a.X,b.Y-a.Y);
    private static P Mid(P a,P b)=>new((a.X+b.X)/2,(a.Y+b.Y)/2);

    // Twice the Jacobian divided by the squared Frobenius norm at
    // the least favorable corner. Penalize both skew and aspect ratio.
    private static double Quality(P[] loop)
    {
        double minimum=1;
        for(int i=0;i<loop.Length;i++)
        {
            var a=loop[i];var b=loop[(i+1)%loop.Length];var c=loop[(i+2)%loop.Length];
            double u=Length(a,b),v=Length(b,c);
            minimum=Math.Min(minimum,2*Cross(a,b,c)/(u*u+v*v));
        }
        return minimum;
    }

    private static List<P[]> Merge(List<P[]> triangles,int limit)
    {
        var cells=triangles.ToList();
        while(true)
        {
            (int I,int J,P[] Loop)? best=null;
            double quality=1e-6;
            var seen=new Dictionary<(P,P),(int Cell,int Index)>();
            for(int j=0;j<cells.Count;j++)
            {
                var b=cells[j];
                for(int k=0;k<b.Length;k++)
                {
                    var p=b[k];var q=b[(k+1)%b.Length];
                    seen[(p,q)]=(j,k);
                    if (!seen.TryGetValue((q,p),out var other)) continue;
                    var a=cells[other.Cell];
                    if (a.Length+b.Length-2>limit) continue;
                    // Walk the two outer arcs, omitting their common diagonal.
                    var loop=Enumerable.Range(1,a.Length-1).Select(i=>a[(other.Index+i)%a.Length])
                        .Concat(Enumerable.Range(1,b.Length-1).Select(i=>b[(k+i)%b.Length])).ToArray();
                    double score=Quality(loop);
                    if (score>quality) { best=(other.Cell,j,loop); quality=score; }
                }
            }
            if (best is not {} winner) return cells;
            cells[winner.I]=winner.Loop;
            cells.RemoveAt(winner.J);
        }
    }

    public static OpeningLayout Plan(P[] outline)
    {
        if (outline.Length is <3 or >64) throw new ArgumentException("Choose a simple opening with 3 to 64 sides.");
        if (ProjectedTrim.ValidatePolygon(outline)<0) outline=outline.Reverse().ToArray();
        int start=Array.IndexOf(outline,outline.MinBy(p=>(p.X,p.Y)));
        var ring=outline.Skip(start).Concat(outline.Take(start)).ToArray();
        var split=ring.SelectMany((p,i)=>new[]{p,Mid(p,ring[(i+1)%ring.Length])}).ToArray();
        var trials=new List<(PatchLayoutScore Score,P[] Rim,P[][] Quads,PatchVertex[] Nodes)>();
        void Try(string name,List<P[]> cells,bool direct=false)
        {
            var boundary=direct ? ring : split;
            var patches=new List<P[]>();
            foreach(var cell in cells)
            {
                if (direct) { patches.Add(cell); continue; }
                var hub=new P(cell.Average(p=>p.X),cell.Average(p=>p.Y));
                for(int i=0;i<cell.Length;i++)
                {
                    var p=cell[i];
                    patches.Add([p,Mid(p,cell[(i+1)%cell.Length]),hub,Mid(p,cell[(i+cell.Length-1)%cell.Length])]);
                }
            }
            var nodes=patches.SelectMany(q=>q).Where(p=>!boundary.Contains(p)).GroupBy(p=>p)
                .Select(g=>new PatchVertex(g.Key,g.Count())).ToArray();
            int valence=nodes.Length==0 ? 0 : nodes.Max(v=>v.Valence);
            double q=patches.Min(Quality);
            double utility=q/(1+.04*patches.Count+.16*Math.Max(0,valence-6));
            trials.Add((new(name,patches.Count,q,valence,utility),boundary,patches.ToArray(),nodes));
        }
        if (ring.Length==4 && Quality(ring)>0) Try("Single",[ring],true);
        if (Quality(ring)>0) Try("Radial",[ring]);
        // Ear selection is order dependent. Explore a bounded set of
        // starting corners on reentrant outlines instead of committing
        // to the first legal diagonal through a narrow shoulder.
        int seeds=Quality(ring)>0 ? 1 : Math.Min(8,ring.Length);
        for(int seed=0;seed<seeds;seed++)
        {
            int offset=seed*ring.Length/seeds;
            var loop=ring.Skip(offset).Concat(ring.Take(offset)).ToArray();
            if (!PlanarPolygonTriangulator.TryTriangulate(loop.Select(p=>new Point3D(p.X,p.Y,0)).ToArray(),
                new(0,0,1),out var ids,out _) || ids.Count!=3*(ring.Length-2)) continue;
            var triangles=ids.Chunk(3).Select(t=>t.Select(i=>loop[i]).ToArray()).ToList();
            var pairs=Merge(triangles,4);
            if (pairs.All(cell=>cell.Length==4)) Try($"Direct/{offset}",pairs,true);
            Try($"Merged/{offset}",Merge(triangles,8));
            Try($"Paired/{offset}",pairs);
            Try($"Triangular/{offset}",triangles);
        }
        if (trials.Count==0)
            throw new ArgumentException("Cannot partition the opening. Remove collinear or tiny sides.");
        var scores=trials.Select(t=>t.Score).ToArray();
        var decision=new JudgmentEngine<PatchLayoutScore[]>().Evaluate(scores,scores.Select((s,i)=>
            new JudgmentCandidate<PatchLayoutScore[]>(s.Name,_=>s.MinimumQuality>=.001,_=>s.Utility,
                _=>"A sector is too narrow or folded.",i)).ToArray());
        if (!decision.IsSuccess)
            throw new ArgumentException("No regular quad layout. Remove short edges or widen the narrow corners.");
        var selected=trials.Single(t=>t.Score.Name==decision.Selection!.Value.Candidate.Name);
        return new(selected.Rim,selected.Quads,selected.Nodes,selected.Score.Name,scores);
    }
}
