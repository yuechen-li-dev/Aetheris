using System.Globalization;
using Aetheris.Continuum.Boundaries;
using Aetheris.Continuum.Lattice;
using Aetheris.FEA.Analysis;
using Aetheris.FEA.Geometry;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

public sealed class MechanicsBoundaryLoweringException(string code,string message):Exception(message)
{
    public string Code { get; }=code;
}

public static class MechanicsBoundaryQuadrature
{
    public static MechanicsBoundaryQuadraturePlan Create(PlanarBoundaryDomain domain,SemanticRegionBinding binding,IReadOnlyList<ContinuumCell> cells) => Create(domain,binding,cells,CellBasis.Linear);

    internal static MechanicsBoundaryQuadraturePlan Create(PlanarBoundaryDomain domain,SemanticRegionBinding binding,IReadOnlyList<ContinuumCell> cells,CellBasis basis)
    {
        if(double.Abs(domain.U.Length-1)>1e-10||double.Abs(domain.V.Length-1)>1e-10||double.Abs(domain.OutwardNormal.Length-1)>1e-10||double.Abs(domain.U.Dot(domain.V))>1e-10||double.Abs(domain.U.Dot(domain.OutwardNormal))>1e-10||double.Abs(domain.V.Dot(domain.OutwardNormal))>1e-10)
            throw new MechanicsBoundaryLoweringException("fea-invalid-face-local-frame","Exact planar face did not provide a finite orthonormal (U,V,N) frame.");
        if(string.IsNullOrWhiteSpace(domain.MaterialSideEvidence))throw new MechanicsBoundaryLoweringException("fea-material-side-ambiguity","Exact planar face has no CIR/BRep material-side evidence for its outward normal.");
        if(domain.ExactArea<=0)throw new MechanicsBoundaryLoweringException("fea-projected-trim-invalid","Exact planar trim has non-positive selected area.");
        if(Decompose(domain,out var failure) is not var (domainPoints,triangleIndices))
            throw new MechanicsBoundaryLoweringException("fea-projected-trim-invalid",$"The flat face {binding.Path} could not be divided into triangles ({failure}).");
        var exactArea=0d;var exactCentroidMoment=Vector3D.Zero;
        for(var triangle=0;triangle<triangleIndices.Count;triangle+=3)
        {
            var a=domainPoints[triangleIndices[triangle]];var b=domainPoints[triangleIndices[triangle+1]];var c=domainPoints[triangleIndices[triangle+2]];var area=(b-a).Cross(c-a).Length*.5;
            exactArea+=area;exactCentroidMoment+=new Vector3D((a.X+b.X+c.X)/3,(a.Y+b.Y+c.Y)/3,(a.Z+b.Z+c.Z)/3)*area;
        }
        if(double.Abs(exactArea-domain.ExactArea)>double.Max(1,domain.ExactArea)*1e-10)throw new MechanicsBoundaryLoweringException("fea-projected-trim-invalid",$"Planar trim decomposition area {exactArea:R} does not match exact loop area {domain.ExactArea:R}.");
        var exactCentroidVector=exactCentroidMoment*(1/exactArea);var exactCentroid=new Point3D(exactCentroidVector.X,exactCentroidVector.Y,exactCentroidVector.Z);
        var fragments=new List<MechanicsBoundaryFragment>();
        foreach(var cell in cells.OrderBy(c=>c.Index.K).ThenBy(c=>c.Index.J).ThenBy(c=>c.Index.I))
        {
            for(var triangle=0;triangle<triangleIndices.Count;triangle+=3)
            {
                var uv=new List<(double U,double V)>(3);
                for(var corner=0;corner<3;corner++)
                {
                    var offset=domainPoints[triangleIndices[triangle+corner]]-domain.Origin;
                    uv.Add((offset.Dot(domain.U),offset.Dot(domain.V)));
                }
                uv=ClipToCell(uv,domain,cell.Bounds);
                if(uv.Count<3)continue;
                var world=uv.Select(p=>domain.Evaluate(p.U,p.V)).ToArray();var area=Area(uv);
                var scale=(cell.Bounds.Max-cell.Bounds.Min).Length;if(area<=double.Max(1,scale*scale)*1e-14)continue;
                var points=TriangleRule(world,cell.Bounds,domain.OutwardNormal,basis);var key=Signature(world);
                fragments.Add(new(cell.Index,world,points,area,key));
            }
        }
        // Coincident lattice-plane fragments are produced by both adjacent cells. Keep one deterministic owner.
        fragments=fragments.GroupBy(item=>item.OwnershipKey,StringComparer.Ordinal).Select(group=>group.OrderBy(item=>item.Cell.K).ThenBy(item=>item.Cell.J).ThenBy(item=>item.Cell.I).First()).OrderBy(item=>item.Cell.K).ThenBy(item=>item.Cell.J).ThenBy(item=>item.Cell.I).ToList();
        if(fragments.Count==0)throw new MechanicsBoundaryLoweringException("fea-no-owned-boundary-fragment","The exact selected planar face has no positive-area fragment in the admitted mechanics cells.");
        var frame=new BoundaryLocalFrame(domain.Origin,domain.OutwardNormal,domain.U,domain.V);
        return new(binding.Path,domain.Boundary.SourceId,domain.Boundary.ExactBrepFaceId,frame,domain.ExactArea,exactCentroid,fragments,"exact trim triangulation + positive-area cell partition; coincident polygon -> lexicographically smaller (K,J,I)",domain.MaterialSideEvidence,binding.Provenance);
    }

    // The triangulator's tolerances are absolute and meant for millimetres; in metres a pad 1 mm across looks degenerate.
    private static (IReadOnlyList<Point3D> Points,IReadOnlyList<int> Indices)? Decompose(PlanarBoundaryDomain domain,out PlanarPolygonTriangulationFailure? failure)
    {
        const double millimetres=1000;
        IReadOnlyList<Point3D> Scaled(IReadOnlyList<(double U,double V)> loop)=>loop.Select(p=>new Point3D(p.U*millimetres,p.V*millimetres,0)).ToArray();
        var outer=Scaled(domain.OuterLoop);var holes=domain.InnerLoops.Select(Scaled).ToArray();
        if(!PlanarPolygonTriangulator.TryTriangulateWithHoles(outer,holes,new(0,0,1),out var points,out var indices,out failure))return null;
        return (points.Select(p=>domain.Evaluate(p.X/millimetres,p.Y/millimetres)).ToArray(),indices);
    }

    /// <summary>Beside a gap a cell holds material the face does not bound: gives each point to the piece just under it.</summary>
    internal static MechanicsBoundaryQuadraturePlan Seat(MechanicsBoundaryQuadraturePlan plan,LeafMesh mesh,IReadOnlySet<CellIndex> active)
    {
        var fragments=new List<MechanicsBoundaryFragment>();
        foreach(var fragment in plan.Fragments)
        {
            var size=mesh.BoundsOf(fragment.Cell).Max-mesh.BoundsOf(fragment.Cell).Min;var depth=1e-6*double.Min(size.X,double.Min(size.Y,size.Z));
            var seats=fragment.Points.GroupBy(p=>mesh.Locate(p.Position-p.OutwardNormal*depth) is { } leaf&&active.Contains(leaf)?leaf:fragment.Cell).ToArray();
            foreach(var seat in seats)
            {
                if(seat.Key==fragment.Cell&&seats.Length==1){fragments.Add(fragment);continue;}
                var box=mesh.BoundsOf(seat.Key);var span=box.Max-box.Min;
                var points=seat.Select(p=>p with{ShapeFunctions=mesh.Basis.Shape(2*(p.Position.X-box.Min.X)/span.X-1,2*(p.Position.Y-box.Min.Y)/span.Y-1,2*(p.Position.Z-box.Min.Z)/span.Z-1)}).ToArray();
                fragments.Add(new(seat.Key,seats.Length==1?fragment.Polygon:[],points,points.Sum(p=>p.AreaWeight),fragment.OwnershipKey+"/"+seat.Key.Piece));
            }
        }
        return plan with{Fragments=fragments};
    }

    /// <summary>Points of a curved face, each in the cell that carries it. The weights are measured, so the plan's area is the face's.</summary>
    internal static MechanicsBoundaryQuadraturePlan Create(CurvedBoundaryDomain face,SemanticRegionBinding binding,LeafMesh mesh,IReadOnlySet<CellIndex> active)
    {
        double Edge(CellIndex leaf){var size=mesh.Fine.CellSize*mesh.SizeOf(leaf);return double.Min(size.X,double.Min(size.Y,size.Z));}
        double finest=Edge(mesh.Leaves[0].Index);
        foreach(var leaf in mesh.Leaves)finest=double.Min(finest,Edge(leaf.Index));
        CellIndex? Carrier(Point3D point,Vector3D normal)
        {
            // Just under the surface; further in when the cell there holds too little material to be used.
            foreach(var depth in new[]{1e-6,1e-3,.03,.1,.3})
                if(mesh.Locate(point-normal*(depth*finest)) is { } leaf&&active.Contains(leaf))return leaf;
            return null;
        }
        var cells=new Dictionary<CellIndex,List<MechanicsBoundaryQuadraturePoint>>();var moment=Vector3D.Zero;double area=0;
        foreach(var (point,normal,weight) in face.Sample(point=>mesh.Locate(point) is { } leaf?Edge(leaf):finest))
        {
            if(Carrier(point,normal) is not { } cell)
                throw new MechanicsBoundaryLoweringException("fea-curved-face-grid",$"Refine the lattice near {binding.Path}. Part of the face lies in no solved cell.");
            var bounds=mesh.BoundsOf(cell);var size=bounds.Max-bounds.Min;
            var shape=mesh.Basis.Shape(2*(point.X-bounds.Min.X)/size.X-1,2*(point.Y-bounds.Min.Y)/size.Y-1,2*(point.Z-bounds.Min.Z)/size.Z-1);
            if(!cells.TryGetValue(cell,out var points))cells[cell]=points=[];
            points.Add(new(point,weight,normal,shape));
            area+=weight;moment+=(point-Point3D.Origin)*weight;
        }
        if(area<=0)throw new MechanicsBoundaryLoweringException("fea-no-owned-boundary-fragment",$"{binding.Path} has no area on the material's boundary.");
        var fragments=cells.OrderBy(c=>c.Key.K).ThenBy(c=>c.Key.J).ThenBy(c=>c.Key.I).Select(c=>new MechanicsBoundaryFragment(c.Key,[],c.Value,c.Value.Sum(p=>p.AreaWeight),$"curved:{face.FaceId}:{c.Key.I},{c.Key.J},{c.Key.K}")).ToArray();
        var centre=Point3D.Origin+moment*(1/area);
        return new(binding.Path,"face:"+face.FaceId,face.FaceId,new(centre,fragments[0].Points[0].OutwardNormal,Vector3D.Zero,Vector3D.Zero),area,centre,fragments,
            "Gauss points on the exact surface, each in the cell just under it","Material on one side of each point",binding.Provenance){Curved=true};
    }

    private static List<(double U,double V)> ClipToCell(List<(double U,double V)> polygon,PlanarBoundaryDomain face,BoundingBox3D cell)
    {
        var inequalities=new (double A,double B,double C)[]
        {
            ( face.U.X, face.V.X, cell.Max.X-face.Origin.X),(-face.U.X,-face.V.X,-cell.Min.X+face.Origin.X),
            ( face.U.Y, face.V.Y, cell.Max.Y-face.Origin.Y),(-face.U.Y,-face.V.Y,-cell.Min.Y+face.Origin.Y),
            ( face.U.Z, face.V.Z, cell.Max.Z-face.Origin.Z),(-face.U.Z,-face.V.Z,-cell.Min.Z+face.Origin.Z),
        };
        foreach(var inequality in inequalities){polygon=Clip(polygon,inequality.A,inequality.B,inequality.C);if(polygon.Count<3)break;}
        return polygon;
    }

    private static List<(double U,double V)> Clip(IReadOnlyList<(double U,double V)> source,double a,double b,double c)
    {
        const double tolerance=1e-12;var output=new List<(double U,double V)>();
        for(var i=0;i<source.Count;i++)
        {
            var p=source[i];var q=source[(i+1)%source.Count];var dp=c-(a*p.U+b*p.V);var dq=c-(a*q.U+b*q.V);var pin=dp>=-tolerance;var qin=dq>=-tolerance;
            if(pin)Add(output,p);
            if(pin!=qin){var t=dp/(dp-dq);Add(output,(p.U+(q.U-p.U)*t,p.V+(q.V-p.V)*t));}
        }
        if(output.Count>1&&Distance(output[0],output[^1])<tolerance)output.RemoveAt(output.Count-1);return output;
    }

    private static IReadOnlyList<MechanicsBoundaryQuadraturePoint> TriangleRule(IReadOnlyList<Point3D> polygon,BoundingBox3D cell,Vector3D normal,CellBasis basis)
    {
        var result=new List<MechanicsBoundaryQuadraturePoint>();var a=polygon[0];
        for(var i=1;i<polygon.Count-1;i++)
        {
            var b=polygon[i];var c=polygon[i+1];var area=(b-a).Cross(c-a).Length*.5;
            if(basis.Order>1)
            {
                // Collapsed Gauss rule, exact to degree six: products of two quadratic traces on a lattice plane.
                foreach(var (s,ws) in Gauss)foreach(var (t,wt) in Gauss)
                {
                    double la=(1-s)/2,lb=(1-la)*(1-t)/2;
                    AddPoint(la,lb,1-la-lb,ws*wt*(1-la)/2);
                }
                continue;
            }
            // Degree-three four-point triangle rule; exactly integrates restricted trilinear Q1 functions.
            AddPoint(1d/3,1d/3,1d/3,-27d/48d);AddPoint(.6,.2,.2,25d/48d);AddPoint(.2,.6,.2,25d/48d);AddPoint(.2,.2,.6,25d/48d);
            void AddPoint(double la,double lb,double lc,double weight){var p=new Point3D(la*a.X+lb*b.X+lc*c.X,la*a.Y+lb*b.Y+lc*c.Y,la*a.Z+lb*b.Z+lc*c.Z);result.Add(new(p,area*weight,normal,basis.Shape(2*(p.X-cell.Min.X)/(cell.Max.X-cell.Min.X)-1,2*(p.Y-cell.Min.Y)/(cell.Max.Y-cell.Min.Y)-1,2*(p.Z-cell.Min.Z)/(cell.Max.Z-cell.Min.Z)-1)));}
        }
        return result;
    }

    private static readonly (double X,double W)[] Gauss=CellBasis.Gauss(4);
    private static double Area(IReadOnlyList<(double U,double V)> p){var a=0d;for(var i=0;i<p.Count;i++){var n=p[(i+1)%p.Count];a+=p[i].U*n.V-n.U*p[i].V;}return double.Abs(a)*.5;}
    private static void Add(List<(double U,double V)> values,(double U,double V) value){if(values.Count==0||Distance(values[^1],value)>1e-12)values.Add(value);}
    private static double Distance((double U,double V) a,(double U,double V)b)=>double.Sqrt((a.U-b.U)*(a.U-b.U)+(a.V-b.V)*(a.V-b.V));
    private static string Signature(IEnumerable<Point3D> points)=>string.Join(";",points.Select(p=>$"{double.Round(p.X,12).ToString("R",CultureInfo.InvariantCulture)},{double.Round(p.Y,12).ToString("R",CultureInfo.InvariantCulture)},{double.Round(p.Z,12).ToString("R",CultureInfo.InvariantCulture)}").Order(StringComparer.Ordinal));
}
