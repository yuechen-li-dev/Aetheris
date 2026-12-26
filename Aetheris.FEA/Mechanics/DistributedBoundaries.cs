using Aetheris.Continuum.Lattice;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

public static partial class LinearElasticSolver
{
    private static readonly (double Offset,double Weight)[] MidHeight=[(.5,1)],TwoHeights=[(.5-.5/Math.Sqrt(3),.5),(.5+.5/Math.Sqrt(3),.5)];

    static LoadIntegration? IntegrateBearing(LinearElasticAnalysisIr analysis,BoundaryLoadIr load,
        NodeTable nodeId,IReadOnlyList<MechanicsNode> nodes,
        IReadOnlySet<CellIndex> active,List<AnalysisDiagnostic> diagnostics)
    {
        var mesh=nodeId.Mesh;var grid=mesh.Fine;
        var cut=analysis.Body.Openings.Single(o=>analysis.Body.Id+"."+o.Name==load.Region.Path);
        var direction=load.VectorSi/load.VectorSi.Length;
        var tangent=new Vector3D(-direction.Y,direction.X,0);
        var nodal=new Dictionary<int,Vector3D>();
        double radius=cut.Radius;
        double height=grid.Bounds.Max.Z-grid.Bounds.Min.Z;
        var cells=new HashSet<CellIndex>();
        int steps=Math.Max(128,(int)Math.Ceiling(16*Math.PI*radius/Math.Min(grid.CellSize.X,grid.CellSize.Y)));
        // The normal pressure is proportional to cos(theta) on the loaded half.
        // Composite angular midpoints integrate cos² and sin*cos exactly over pi.
        for(int i=0;i<steps;i++)
        {
            var (s,c)=Math.SinCos(Math.PI*((i+.5)/steps-.5));
            var radial=direction*c+tangent*s;
            var point=cut.Center+radial*radius;
            var df=radial*(2*c*load.VectorSi.Length/(steps*grid.CountZ));
            // One sample per finest Z layer, at its mid-height: exact for the trilinear field through the layer.
            // A quadratic field takes two.
            foreach(var (offset,weight) in mesh.Basis.Order==1?MidHeight:TwoHeights)
            for(int k=0;k<grid.CountZ;k++)
            {
                var layer=new Point3D(point.X,point.Y,grid.Bounds.Min.Z+(k+offset)*grid.CellSize.Z);
                var found=mesh.IsRefined||mesh.Pieces!=null?mesh.Locate(layer):new CellIndex((int)((point.X-grid.Bounds.Min.X)/grid.CellSize.X),(int)((point.Y-grid.Bounds.Min.Y)/grid.CellSize.Y),k);
                // A point exactly on the bore can fall in a leaf that only touches the material; step into the material.
                if((mesh.IsRefined||mesh.Pieces!=null)&&(found is not { } first||!active.Contains(first)))
                    found=mesh.Locate(layer+radial*(1e-6*Math.Min(grid.CellSize.X,grid.CellSize.Y)));
                if(found is not { } index||!active.Contains(index))
                {
                    diagnostics.Add(new("fea-bearing-grid",AnalysisDiagnosticSeverity.Error,
                        $"Refine the lattice near {load.Region.Path}. A loaded arc crosses an unsampled cut cell.",load.Provenance));
                    return null;
                }
                cells.Add(index);
                var leafBounds=mesh.IsRefined?mesh.BoundsOf(index):grid.CellBounds(index);
                var (x,y,z)=Natural(leafBounds,layer);
                if(!mesh.IsRefined)z=2*offset-1;
                var shape=mesh.Basis.Shape(x,y,z);
                int n=0;
                foreach(var key in nodeId.CellKeys(index))
                {
                    int id=nodeId[key];
                    nodal[id]=nodal.GetValueOrDefault(id)+df*(shape[n++]*weight);
                }
            }
        }
        var force=Vector3D.Zero;
        var moment=Vector3D.Zero;
        foreach(var (id,f) in nodal)
        {
            force+=f;
            moment+=AnalysisChecks.Arm(nodes[id].Position).Cross(f);
        }
        double area=Math.PI*radius*height;
        var torque=AnalysisChecks.Arm(cut.Center).Cross(load.VectorSi);
        return new(nodal,force,area,new(load.Id,load.Region.Path,cut.Name,null,area,area,load.VectorSi,force,torque,moment,
            (force-load.VectorSi).Length,(moment-torque).Length,cells.Count,steps*grid.CountZ,
            "Radial cosine pressure on the loaded half of the through bore, uniform in Z. No pin contact solve."));
    }

    /// <summary>The same pressure on the wall of a bore in any solid, over the points of its exact faces: proportional to the cosine of the
    /// angle from the load on the side it pushes against, and none on the other.</summary>
    static LoadIntegration? IntegrateWallBearing(BoundaryLoadIr load,IReadOnlyList<MechanicsBoundaryQuadraturePlan> walls,
        NodeTable nodeId,IReadOnlyList<MechanicsNode> nodes,List<AnalysisDiagnostic> diagnostics)
    {
        double area=walls.Sum(w=>w.ExactSelectedArea);var direction=load.VectorSi/load.VectorSi.Length;
        var points=walls.SelectMany(w=>w.Fragments).SelectMany(f=>f.Points).ToArray();
        // The pressure at a point is k · (into the material), where that is positive. The k that carries the load exactly over
        // these points is found with its own loaded side, starting from the load's direction, which it is but for quadrature.
        var axis=points.Select(p=>points[0].OutwardNormal.Cross(p.OutwardNormal)).MaxBy(c=>c.LengthSquared);
        var across=axis.LengthSquared>0?direction.Cross(axis/axis.Length):Vector3D.Zero;var k=direction;
        for(int round=0;round<12;round++)
        {
            double aa=0,ab=0,bb=0;
            foreach(var p in points)if(p.OutwardNormal.Dot(k)<0){double a=p.OutwardNormal.Dot(direction),b=p.OutwardNormal.Dot(across),w=p.AreaWeight;aa+=a*a*w;ab+=a*b*w;bb+=b*b*w;}
            double determinant=aa*bb-ab*ab;if(!(determinant>1e-9*(aa+bb)*(aa+bb))){k=Vector3D.Zero;break;}
            var next=(direction*bb-across*ab)*(load.VectorSi.Length/determinant);bool settled=(next-k).Length<=1e-14*next.Length;k=next;if(settled)break;
        }
        double Press(MechanicsBoundaryQuadraturePoint p)=>Math.Max(0,-p.OutwardNormal.Dot(k));
        if(!(k.Length>0)||Math.Abs(k.Dot(across))>.02*k.Length)
        {
            diagnostics.Add(new("fea-bearing-open",AnalysisDiagnosticSeverity.Error,
                $"The side of {load.Region.Path} that '{load.Id}' pushes on is not a whole half bore, so pressure on it cannot balance the load. Name every face of the wall, or use a Force.",load.Provenance));
            return null;
        }
        var nodal=new Dictionary<int,Vector3D>();Vector3D force=Vector3D.Zero,moment=Vector3D.Zero,torque=Vector3D.Zero;int cells=0;
        foreach(var fragment in walls.SelectMany(w=>w.Fragments))
        {
            var ids=nodeId.CellKeys(fragment.Cell).Select(key=>nodeId[key]).ToArray();cells++;
            foreach(var p in fragment.Points)
            {
                var df=p.OutwardNormal*(-Press(p)*p.AreaWeight);if(df.LengthSquared==0)continue;
                torque+=AnalysisChecks.Arm(p.Position).Cross(df);
                for(int n=0;n<ids.Length;n++)nodal[ids[n]]=nodal.GetValueOrDefault(ids[n])+df*p.ShapeFunctions[n];
            }
        }
        foreach(var (id,f) in nodal){force+=f;moment+=AnalysisChecks.Arm(nodes[id].Position).Cross(f);}
        return new(nodal,force,area,new(load.Id,load.Region.Path,walls[0].BoundaryId,null,area,area,load.VectorSi,force,torque,moment,
            (force-load.VectorSi).Length,(moment-torque).Length,cells,points.Length,
            "Radial cosine pressure on the loaded half of the bore, uniform along it. No pin contact solve."));
    }

    static void AddFoundation(SparseSymmetricMatrix matrix,MechanicsBoundaryQuadraturePlan plan,
        NodeTable nodes,IReadOnlyDictionary<int,IReadOnlyList<(int EffectiveNode,double Weight)>> mappings,double stiffness)
    {
        foreach(var fragment in plan.Fragments)
        {
            int count=nodes.Mesh.Basis.Count;
            var local=new double[3*count,3*count];
            foreach(var p in fragment.Points)
            for(int i=0;i<count;i++)
            for(int j=0;j<count;j++)
            for(int axis=0;axis<3;axis++)
                local[3*i+axis,3*j+axis]+=p.ShapeFunctions[i]*p.ShapeFunctions[j]*p.AreaWeight*stiffness;
            AddTransformedMatrix(matrix,nodes.CellKeys(fragment.Cell).Select(k=>nodes[k]).ToArray(),local,mappings);
        }
    }

    static Vector3D FoundationReaction(MechanicsBoundaryQuadraturePlan plan,NodeTable nodes,
        double[] u,double stiffness,ref Vector3D moment)
    {
        var total=Vector3D.Zero;
        foreach(var fragment in plan.Fragments)
        {
            var ids=nodes.CellKeys(fragment.Cell).Select(k=>3*nodes[k]).ToArray();
            foreach(var p in fragment.Points)
            {
                var value=Vector3D.Zero;
                for(int i=0;i<ids.Length;i++)
                {
                    int j=ids[i];
                    value+=new Vector3D(u[j],u[j+1],u[j+2])*p.ShapeFunctions[i];
                }
                var df=value*(-stiffness*p.AreaWeight);
                total+=df;
                moment+=AnalysisChecks.Arm(p.Position).Cross(df);
            }
        }
        return total;
    }
}
