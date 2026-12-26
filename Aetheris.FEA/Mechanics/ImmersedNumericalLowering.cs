using System.Security.Cryptography;
using System.Text;
using Aetheris.Continuum.Lattice;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

internal sealed record NodeExtension(int SourceNodeId,CellIndex RootCell,IReadOnlyDictionary<int,double> Weights);
internal sealed record BasisLoweringPlan(
    IReadOnlyList<BasisSupportEvidence> Supports,IReadOnlyList<BasisTreatmentEvidence> Treatments,IReadOnlyDictionary<int,NodeExtension> Extensions,
    IReadOnlyDictionary<int,IReadOnlyList<(int EffectiveNode,double Weight)>> NodeMappings,int EffectiveNodeCount,int JudgmentCalls,int FixedThresholdCount)
{
    /// <summary>Raw nodes that follow a larger leaf's field.</summary>
    public IReadOnlySet<int> Hanging { get; init; } = new HashSet<int>();
    public bool IsRetained(int node) => !Extensions.ContainsKey(node) && !Hanging.Contains(node);
}

internal static class ImmersedNumericalLowering
{
    // Frozen M5C-v1 score.  Its zero crossing is deliberately near 2% normalized support;
    // the affine extension cost prevents aggregation when no adjacent full root cell exists.
    internal const double SupportRiskWeight=1.0;
    internal const double AggregationSetupCost=.01;
    internal const double OrdinaryIntercept=0;
    internal const double AggregateIntercept=.03;
    internal const double FixedControlThreshold=.02;
    // A quadratic function squared is far smaller over the near part of its cell, so the far nodes of a cell a quarter full
    // already fall under two percent. Following a root costs accuracy, and more so from a small root over a large gap:
    // it stiffened a refined angle by two percent. Quadratic cells give up fewer nodes, and only to a root next to them.
    internal const double QuadraticControlThreshold=.001;

    /// <summary>
    /// Decide which nodes are independent unknowns. A hanging node follows the larger leaf it lies on. A node whose
    /// physical support is too small for a stable unknown is aggregated onto the nearest well-supported root cell,
    /// whose trilinear field it then follows. Every other node is retained.
    /// </summary>
    internal static BasisLoweringPlan PlanBasis(
        IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,
        NodeTable nodeId,IReadOnlyList<MechanicsNode> nodes,
        IReadOnlyDictionary<int,(int[] Parents,double[] Weights)> hanging)
    {
        var mesh=nodeId.Mesh;var basis=mesh.Basis;int order=basis.Order;
        double threshold=order==1?FixedControlThreshold:QuadraticControlThreshold,aggregate=order==1?AggregateIntercept:AggregationSetupCost+threshold;
        var physical=new double[nodes.Count];var incidents=new int[nodes.Count];
        foreach(var item in active)
        {
            var ids=nodeId.CellKeys(item.Cell.Index).Select(key=>nodeId[key]).ToArray();
            foreach(var point in item.Plan.Points)
            {
                var shape=basis.Shape(point.Xi,point.Eta,point.Zeta);
                for(var n=0;n<shape.Length;n++)physical[ids[n]]+=shape[n]*shape[n]*point.Weight;
            }
            foreach(var id in ids)incidents[id]++;
        }
        var lattice=mesh.Fine;
        var cellVolume=CellVolume(lattice.CellBounds(new CellIndex(0,0,0)));
        var supports=new BasisSupportEvidence[nodes.Count];
        var keyOf=new NodeKey[nodes.Count];
        foreach(var pair in nodeId)keyOf[pair.Value]=pair.Key;
        for(var id=0;id<nodes.Count;id++)
        {
            var key=keyOf[id];
            double nominal;
            if(!mesh.IsRefined&&order==1)
            {
                var possible=(key.I==0||key.I==lattice.CountX?1:2)*(key.J==0||key.J==lattice.CountY?1:2)*(key.K==0||key.K==lattice.CountZ?1:2);
                nominal=possible*cellVolume/27d;
            }
            else nominal=NominalSupport(mesh,key);
            supports[id]=new(id,nodes[id].Position,physical[id],nominal,nominal==0?0:physical[id]/nominal,incidents[id]);
        }
        // A root must support every node it keeps: at least half full, and no corner left with less than the
        // aggregation threshold of support. A half-full cell whose material lies away from a corner would otherwise
        // keep that corner as an independent but nearly unsupported unknown. A root also has no hanging corner, so
        // every root corner is a retained unknown and an aggregated node's map ends there.
        var rootCells=active.Where(item=>item.Plan.IntegratedVolume/CellVolume(item.Cell.Bounds)>=.5
                &&nodeId.CellKeys(item.Cell.Index).All(key=>!hanging.ContainsKey(nodeId[key])&&supports[nodeId[key]].NormalizedSupport>=threshold))
            .Select(item=>item.Cell).OrderBy(c=>c.Index.K).ThenBy(c=>c.Index.J).ThenBy(c=>c.Index.I).ToArray();
        var roots=new RootIndex(mesh,rootCells);
        var rootNodeIds=rootCells.SelectMany(cell=>nodeId.CellKeys(cell.Index)).Where(nodeId.ContainsKey).Select(key=>nodeId[key]).ToHashSet();
        var engine=new JudgmentEngine<BasisContext>();var extensions=new Dictionary<int,NodeExtension>();var treatments=new List<BasisTreatmentEvidence>(nodes.Count);var calls=0;
        foreach(var evidence in supports)
        {
            if(hanging.TryGetValue(evidence.NodeId,out var constraint))
            {
                var parents=new SortedDictionary<int,double>();
                for(int n=0;n<constraint.Parents.Length;n++)if(double.Abs(constraint.Weights[n])>1e-14)parents[constraint.Parents[n]]=parents.GetValueOrDefault(constraint.Parents[n])+constraint.Weights[n];
                treatments.Add(new(evidence.NodeId,ImmersedBasisTreatmentKind.Hanging,0,new SortedDictionary<string,double>{{"normalizedSupport",evidence.NormalizedSupport}},[],null,parents,new SortedDictionary<string,double>()));
                continue;
            }
            var sourceKey=keyOf[evidence.NodeId];
            var root=roots.Find(sourceKey);
            var context=new BasisContext(evidence,root is not null,rootNodeIds.Contains(evidence.NodeId));
            var candidates=new[]
            {
                new JudgmentCandidate<BasisContext>("Ordinary",_=>true,c=>c.HasFullCellSupport?2:OrdinaryIntercept+SupportRiskWeight*Clamp01(c.Evidence.NormalizedSupport),TieBreakerPriority:0),
                new JudgmentCandidate<BasisContext>("Aggregated",c=>c.HasRoot&&!c.HasFullCellSupport,c=>aggregate-AggregationSetupCost,c=>c.HasFullCellSupport?"A well-supported root cell already provides independent support.":"No deterministic well-supported root cell is available in the connected Cartesian support neighborhood.",1)
            };
            var result=engine.Evaluate(context,candidates);calls++;
            var selected=result.Selection!.Value;var kind=selected.Candidate.Name=="Aggregated"?ImmersedBasisTreatmentKind.Aggregated:ImmersedBasisTreatmentKind.Ordinary;
            IReadOnlyDictionary<int,double> weights=new Dictionary<int,double>();CellIndex? rootIndex=null;
            if(kind==ImmersedBasisTreatmentKind.Aggregated&&root is not null)
            {
                var rootCell=root.Value;rootIndex=rootCell.Index;var natural=Natural(rootCell.Bounds,nodes[evidence.NodeId].Position);var shape=basis.Shape(natural.X,natural.Y,natural.Z);
                var map=new SortedDictionary<int,double>();var rootIds=nodeId.CellKeys(rootCell.Index).Select(key=>nodeId[key]).ToArray();
                for(var n=0;n<shape.Length;n++)if(double.Abs(shape[n])>1e-14)map[rootIds[n]]=shape[n];
                weights=map;extensions[evidence.NodeId]=new(evidence.NodeId,rootCell.Index,map);
            }
            var rejected=context.HasFullCellSupport?["Aggregated: A well-supported root cell already provides independent support."]:!context.HasRoot?["Aggregated: No deterministic well-supported root cell is available in the connected Cartesian support neighborhood."]:Array.Empty<string>();
            var utilities=new SortedDictionary<string,double>{{"Ordinary",context.HasFullCellSupport?2:Clamp01(evidence.NormalizedSupport)}};if(context.HasRoot&&!context.HasFullCellSupport)utilities["Aggregated"]=aggregate-AggregationSetupCost;
            treatments.Add(new(evidence.NodeId,kind,selected.Score,new SortedDictionary<string,double>{{"normalizedSupport",evidence.NormalizedSupport},{"conditioningRisk",1-Clamp01(evidence.NormalizedSupport)},{"estimatedSetupCost",kind==ImmersedBasisTreatmentKind.Aggregated?AggregationSetupCost:0}},rejected,rootIndex,weights,utilities));
        }
        var retained=Enumerable.Range(0,nodes.Count).Where(id=>!extensions.ContainsKey(id)&&!hanging.ContainsKey(id)).ToArray();var effective=retained.Select((raw,index)=>(raw,index)).ToDictionary(x=>x.raw,x=>x.index);
        // Raw node -> effective unknowns. A hanging node follows its parents, which may hang from a coarser leaf or be
        // aggregated; an aggregated node follows its root's corners, which are retained. Chains therefore end.
        var mappings=new Dictionary<int,IReadOnlyList<(int,double)>>();
        IReadOnlyList<(int,double)> Resolve(int id,int depth)
        {
            if(mappings.TryGetValue(id,out var known))return known;
            if(depth>64)throw new InvalidOperationException($"Basis constraint chain through node {id} does not terminate.");
            IReadOnlyDictionary<int,double>? sources=extensions.TryGetValue(id,out var extension)?extension.Weights:null;
            if(sources is null&&hanging.TryGetValue(id,out var h)){var d=new Dictionary<int,double>();for(int n=0;n<h.Parents.Length;n++)d[h.Parents[n]]=d.GetValueOrDefault(h.Parents[n])+h.Weights[n];sources=d;}
            IReadOnlyList<(int,double)> value;
            if(sources is null)value=[(effective[id],1d)];
            else
            {
                var combined=new SortedDictionary<int,double>();
                foreach(var pair in sources)foreach(var (target,weight) in Resolve(pair.Key,depth+1))combined[target]=combined.GetValueOrDefault(target)+pair.Value*weight;
                value=combined.Where(pair=>double.Abs(pair.Value)>1e-15).Select(pair=>(pair.Key,pair.Value)).ToArray();
            }
            mappings[id]=value;
            return value;
        }
        for(var id=0;id<nodes.Count;id++)Resolve(id,0);
        return new(supports,treatments,extensions,mappings,retained.Length,calls,supports.Count(s=>!hanging.ContainsKey(s.NodeId)&&s.NormalizedSupport<threshold&&!rootNodeIds.Contains(s.NodeId)&&roots.Find(keyOf[s.NodeId]) is not null)){Hanging=hanging.Keys.ToHashSet()};
    }

    /// <summary>Full-occupancy support of a node over the leaves it belongs to: each contributes the integral of its shape squared.</summary>
    private static double NominalSupport(LeafMesh mesh,NodeKey key)
    {
        double total=0;
        foreach(var found in mesh.Around(key))
        {
            int node=mesh.LocalNode(found,key);
            if(node>=0)total+=CellVolume(mesh.BoundsOf(found))*mesh.Basis.MeanSquare[node];
        }
        return total;
    }

    /// <summary>
    /// Root cells bucketed by analysis-lattice cell. The nearest root within Cartesian support distance three of a node, or one
    /// with quadratic cells (measured in that root's own size), ties broken by K, J, then I. Only roots within four analysis cells of the node
    /// can be that close, so the search is a fixed neighbourhood.
    /// </summary>
    private sealed class RootIndex
    {
        private readonly LeafMesh mesh;
        private readonly Dictionary<CellIndex,List<ContinuumCell>> buckets=[];
        public RootIndex(LeafMesh mesh,IReadOnlyList<ContinuumCell> roots)
        {
            this.mesh=mesh;
            foreach(var root in roots)
            {
                var key=new CellIndex(root.Index.I/mesh.Scale,root.Index.J/mesh.Scale,root.Index.K/mesh.Scale);
                if(!buckets.TryGetValue(key,out var list))buckets[key]=list=[];
                list.Add(root);
            }
        }
        public ContinuumCell? Find(NodeKey source)
        {
            ContinuumCell? best=null;HashSet<CellIndex>? near=null;var bestKey=(D:double.MaxValue,K:0,J:0,I:0);
            int unit=mesh.Scale*mesh.Basis.Order,si=source.I/unit,sj=source.J/unit,sk=source.K/unit;
            for(var k=sk-4;k<=sk+3;k++)for(var j=sj-4;j<=sj+3;j++)for(var i=si-4;i<=si+3;i++)
            {
                if(!buckets.TryGetValue(new CellIndex(i,j,k),out var list))continue;
                foreach(var cell in list)
                {
                    var d=Distance(source,cell.Index,mesh.SizeOf(cell.Index),mesh.Basis.Order);if(d>(mesh.Basis.Order==1?3:1))continue;
                    var key=(D:d,K:cell.Index.K,J:cell.Index.J,I:cell.Index.I);
                    if(key.CompareTo(bestKey)>=0)continue;
                    // A root on the other side of a gap says nothing about this one.
                    if(mesh.Pieces is { } pieces&&!(near??=pieces.Neighbourhood(mesh.Around(source))).Contains(cell.Index))continue;
                    {best=cell;bestKey=key;}
                }
            }
            return best;
        }
    }

    internal static string Hash(BasisLoweringPlan basis,IReadOnlyList<BoundaryEnforcementEvidence> boundaries)
    {
        var text=new StringBuilder("m5c-v1|");
        foreach(var t in basis.Treatments)text.Append(t.SourceNodeId).Append(':').Append(t.Treatment).Append(':').Append(t.Utility.ToString("R",System.Globalization.CultureInfo.InvariantCulture)).Append(':').Append(t.RootCell).Append('|');
        foreach(var b in boundaries)text.Append(b.ConstraintId).Append(':').Append(b.Enforcement).Append(':').Append(b.Utility.ToString("R",System.Globalization.CultureInfo.InvariantCulture)).Append('|');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private sealed record BasisContext(BasisSupportEvidence Evidence,bool HasRoot,bool HasFullCellSupport);
    /// <summary>Cartesian gap from a node to a cell, in units of the cell's edge.</summary>
    private static double Distance((int I,int J,int K) node,CellIndex cell,int size,int order)
    {
        cell=new(cell.I*order,cell.J*order,cell.K*order);size*=order;
        var di=node.I<cell.I?cell.I-node.I:node.I>cell.I+size?node.I-(cell.I+size):0;
        var dj=node.J<cell.J?cell.J-node.J:node.J>cell.J+size?node.J-(cell.J+size):0;
        var dk=node.K<cell.K?cell.K-node.K:node.K>cell.K+size?node.K-(cell.K+size):0;return (double)(di+dj+dk)/size;
    }
    private static (double X,double Y,double Z) Natural(BoundingBox3D b,Point3D p)=>(2*(p.X-b.Min.X)/(b.Max.X-b.Min.X)-1,2*(p.Y-b.Min.Y)/(b.Max.Y-b.Min.Y)-1,2*(p.Z-b.Min.Z)/(b.Max.Z-b.Min.Z)-1);
    private static double CellVolume(BoundingBox3D b)=>(b.Max.X-b.Min.X)*(b.Max.Y-b.Min.Y)*(b.Max.Z-b.Min.Z);
    private static double Clamp01(double x)=>double.Min(1,double.Max(0,x));
}
