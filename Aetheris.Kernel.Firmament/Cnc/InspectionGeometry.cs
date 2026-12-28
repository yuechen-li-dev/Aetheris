using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Cnc;

// The section stack supplies occupancy. The final B-rep supplies signed normals and trimmed touch patches.
internal sealed class InspectionGeometry
{
    internal sealed record Patch(int Id, Vector3D Normal, Point3D[] Vertices, Point3D[] Arc, Point3D? Axis, double Radius, int Sense)
    {
        internal double HalfAngle { get; init; }
        public double Low => Vertices.Min(p=>p.Z);
        public double High => Vertices.Max(p=>p.Z);
        public double X0 => Vertices.Min(p=>p.X);
        public double X1 => Vertices.Max(p=>p.X);
        public double Y0 => Vertices.Min(p=>p.Y);
        public double Y1 => Vertices.Max(p=>p.Y);
    }

    internal readonly FixturePlate Base;
    internal readonly FixturePost[] Posts = [];
    internal readonly Dictionary<int,Patch> Faces;
    internal readonly double Top;
    private readonly Patch[] bevels;
    private readonly Patch[] sinks;
    internal StepPlateEvidence? Recovered { get; }
    private readonly Section[] regions;
    private readonly Section[] bottom;
    private const double Eps = 1e-6;

    internal InspectionGeometry(FirmamentStepExportResult model, string[]? posts = null)
    {
        var bound = model.RuntimeComposition;
        if (posts==null && bound==null && model.ExportedBodyCategory=="inline-step")
        {
            bound = StepPlateRecovery.Read(model,out var recovered);
            Recovered = recovered;
        }
        if (bound?.Feature is not { } feature || model.RuntimeBody is not { } body)
            throw new InvalidDataException("Use a single Mechanical Compose with a rectangular base and bound semantic faces.");
        var stack = PrismaticSectionStackCompiler.Normalize(bound,out var diagnostics);
        if (stack == null || diagnostics.Count > 0) throw new InvalidDataException(string.Join(" | ",diagnostics));
        if (feature.Frame!="XY" || feature.Axis!="+Z" || feature.Placement is not
            { AnchorX:0, AnchorY:0, AnchorZ:0, Axis:"+Z", ReferenceDirection:"+X", ProfileConstructionPlane:null }
            || stack.Slabs.Any(s=>s.UpperRegionSet!=null) || stack.VariableOuterIntervals?.Count>0 || feature.Roof!=null
            || (Recovered==null && feature.CountersinkHoles?.Count>0) || feature.FaceHoles?.Count>0 || feature.Hollow!=null ||
            feature.PlanarCapAdditions.Count!=0 || feature.PlanarBlindDrills.Count!=0 || feature.Ends!=null)
            throw new InvalidDataException("Use constant XY sections along +Z without drafted, hollow, side-drilled or countersunk features.");
        var bases = feature.Operations.Where(o=>o.Intent==PrismaticProfileIntent.Base).ToArray();
        if (bases.Length!=1 || bases[0].From!=stack.Slabs.Min(s=>s.From) || bound.Profiles[bases[0].ProfileReference].Loops.Count!=1)
            throw new InvalidDataException("Use one rectangular base at the lowest level.");
        var stock = bases[0];
        if (feature.Operations.Any(o=>o.Intent==PrismaticProfileIntent.Add && o.From<stock.To))
            throw new InvalidDataException("Use bosses supported on the top of the base.");
        var box = PerimeterPlanning.Footprint(bound.Profiles[stock.ProfileReference]);
        Base = new(box.X0,box.Y0,box.X1,box.Y1,stock.From,stock.To);
        Top = stack.Slabs.Max(s=>s.To);
        Faces = body.Topology.Faces.Select(f=>Read(body,f.Id.Value)).ToDictionary(p=>p.Id);
        // StepPlateRecovery proved isolated, coaxial upward mouths. The section stack
        // already subtracts the core. Subtract the opening within the same finite plate.
        sinks = Faces.Values.Where(f=>f.HalfAngle>0).ToArray();
        if (sinks.Length>0 && Recovered==null) throw new InvalidDataException("Only recovered +Z countersinks support inspection.");
        // A top edge break may be absent from the nominal section stack. Clip only by a plane
        // supporting the entire final body. Include circular extrema, not just sampled vertices.
        bevels = Faces.Values.Where(f=>f.Normal.Z is >Eps and <1-Eps && Supports(f)).ToArray();
        bool Supports(Patch f)
        {
            var n = f.Normal;
            var o = f.Vertices[0];
            foreach (var patch in Faces.Values)
            {
                if (patch.Vertices.Any(p=>(p-o).Dot(n)>1e-9)) return false;
                if (patch.Axis is { } axis && ((axis with { Z=patch.High })-o).Dot(n)
                    + patch.Radius*double.Hypot(n.X,n.Y)>1e-9) return false;
            }
            return true;
        }
        if (Faces.Values.Any(f=>f.Vertices.Any(p=>p.X<Base.X0-Eps || p.X>Base.X1+Eps ||
            p.Y<Base.Y0-Eps || p.Y>Base.Y1+Eps || p.Z<Base.Bottom-Eps || p.Z>Top+Eps)))
            throw new InvalidDataException("Keep the entire part inside its plate footprint and section height.");
        if (Faces.Values.Any(f=>f.Normal.Z is < -Eps and > -1+Eps))
            throw new InvalidDataException("Underside edge breaks need a separate support-footprint check.");
        regions = stack.Slabs.SelectMany(s=>s.MaterialRegions.Select(r=>Extrude(r,s.From,s.To))).ToArray();
        bottom = stack.Slabs.Where(s=>s.From==Base.Bottom).SelectMany(s=>s.MaterialRegions)
            .Select(r=>Extrude(r,Base.Bottom-10000,Base.Bottom+10000)).ToArray();
        if (posts == null) return;

        const string error = "Keep one rectangular plate and six named circular bosses on plate.Top. Edit centers, heights and radii only.";
        if (feature.Operations.Count!=posts.Length+1 || Faces.Values.Any(p=>p.Axis==null && Math.Abs(p.Normal.Z) is >Eps and <1-Eps))
            throw new InvalidDataException(error);
        Posts = posts.Select(name =>
        {
            var op = feature.Operations.SingleOrDefault(o=>o.Name==name);
            if (op==null || op.Intent!=PrismaticProfileIntent.Add || op.From!=stock.To ||
                bound.Profiles[op.ProfileReference].Loops is not [{ Segments: [{ Geometry: LineArcFullCircle2D c }] }])
                throw new InvalidDataException(error);
            var (x,y) = c.Center;
            if (x-c.Radius<=Base.X0 || x+c.Radius>=Base.X1 || y-c.Radius<=Base.Y0 || y+c.Radius>=Base.Y1)
                throw new InvalidDataException($"Enlarge the base to contain {name}.");
            return new FixturePost(name,x,y,c.Radius,op.To);
        }).ToArray();
    }

    // Keep each loop in its own CIR node. Their combined span count can exceed the shader limit.
    private sealed record Section(SdfNode[] Loops,double From,double To)
    {
        internal double Evaluate(Point3D p)
        {
            var xy = p with { Z=0 };
            double d = Loops[0].Evaluate(xy);
            for (int i=1;i<Loops.Length;i++) d = Math.Max(d,-Loops[i].Evaluate(xy));
            double cap = Math.Max(From-p.Z,p.Z-To);
            return d>0 && cap>0 ? double.Hypot(d,cap) : Math.Max(d,cap);
        }
    }

    private static Section Extrude(PrismaticSectionRegion region, double from, double to)
    {
        var loops = region.Holes.Prepend(region.Outer).SelectMany(p=>p.Loops).Select(l=>l.Segments.Select(s=>
            s.Geometry switch
            {
                LineArcLineSegment2D e => (SdfProfileEdge)new SdfProfileLine(e.Start,e.End),
                LineArcCircularArc2D e => new SdfProfileArc(e.Center,e.Radius,e.StartAngleRadians,e.SweepAngleRadians),
                LineArcFullCircle2D e => new SdfProfileArc(e.Center,e.Radius,0,Math.Tau),
                _ => throw new InvalidDataException("Use line and arc inspection sections.")
            }));
        return new(loops.Select(loop=>SdfProfileExtrusionNode.TryCreate([loop],-1e6,1e6)
            ?? throw new InvalidDataException("Inspection loop exceeds CIR precision.")).ToArray(),from,to);
    }

    internal double Distance(Point3D point)
    {
        double d = double.PositiveInfinity;
        foreach (var region in regions) d = Math.Min(d,region.Evaluate(point));
        foreach (var f in bevels) d = Math.Max(d,(point-f.Vertices[0]).Dot(f.Normal));
        foreach (var sink in sinks)
        {
            var v = point-sink.Axis!.Value;
            d = Math.Max(d,v.Z*Math.Sin(sink.HalfAngle)-double.Hypot(v.X,v.Y)*Math.Cos(sink.HalfAngle));
        }
        return d;
    }

    internal bool SupportsBevel(Patch face) => bevels.Contains(face) && face.Arc.Length==0 &&
        face.Vertices.Distinct().Count()==4;

    internal bool Seated(double x,double y,double radius) => bottom.Any(s=>s.Evaluate(new(x,y,Base.Bottom)) < -radius-Eps);

    internal Vector3D Datum(int id,bool primary,string name)
    {
        var f = Faces[id];
        var n = f.Normal;
        if (primary ? n.Z < -1+Eps && Math.Abs(f.Low-Base.Bottom)<Eps :
            f.Low==Base.Bottom && (Math.Abs(n.X)>1-Eps && Math.Abs(f.X0-(n.X<0?Base.X0:Base.X1))<Eps
                || Math.Abs(n.Y)>1-Eps && Math.Abs(f.Y0-(n.Y<0?Base.Y0:Base.Y1))<Eps))
            return n;
        throw new InvalidDataException($"Datum {name} must be " + (primary ? "the underside." : "an outer vertical base wall."));
    }

    internal double SideTop(Vector3D normal) => Faces.Values.Where(f=>f.Normal==normal && f.Low==Base.Bottom).Min(f=>f.High);
    internal bool OnSide(Point3D p,Vector3D normal) =>
        Distance(p-normal*.001)<0 && Distance(p+normal*.001)>0 &&
        Faces.Values.Any(f=>f.Normal==normal && f.Low==Base.Bottom &&
            (normal.X==0 ? p.X>f.X0 && p.X<f.X1 : p.Y>f.Y0 && p.Y<f.Y1));

    private static Patch Read(BrepBody body,int id)
    {
        var face = body.Topology.GetFace(new(id));
        const string error = "Inspection requires planar faces and vertical cylindrical patches with line or circular trims.";
        if (!body.TryGetFaceSurfaceGeometry(face.Id,out var surface) || surface==null ||
            !body.Bindings.TryGetFaceBinding(face.Id,out var binding) ||
            surface.Plane==null && surface.Cone==null && !(surface.Cylinder is { } c && Math.Abs(c.Axis.ToVector().Z)>1-Eps))
            throw new InvalidDataException(error);
        var pts = new List<Point3D>();
        var arc = new List<Point3D>();
        foreach (var edgeId in face.LoopIds.SelectMany(body.GetCoedgeIds).Select(body.GetCoedgeEdgeId))
        {
            var edge = body.Topology.GetEdge(edgeId);
            if (!body.TryGetVertexPoint(edge.StartVertexId,out var a) || !body.TryGetVertexPoint(edge.EndVertexId,out var b) ||
                !body.TryGetEdgeCurveGeometry(edgeId,out var curve) || curve==null) throw new InvalidDataException(error);
            pts.Add(a);
            pts.Add(b);
            if (curve.Line3!=null) continue;
            if (curve.Circle3 is not { } circle || Math.Abs(circle.Normal.ToVector().Z)<1-Eps || !body.Bindings.TryGetEdgeBinding(edgeId,out var eb) || eb.TrimInterval is not { } t)
                throw new InvalidDataException(error);
            for(int i=0;i<8;i++)
            {
                var p = circle.Evaluate(t.Start+(t.End-t.Start)*(i+.5)/8);
                pts.Add(p);
                if (arc.Count<8) arc.Add(p);
            }
        }
        var sense = binding.Orientation.IsAlignedWithSurface ? 1 : -1;
        return new(id,surface.Plane is { } plane ? sense*plane.Normal.ToVector() : Vector3D.Zero,
            pts.ToArray(),arc.ToArray(),surface.Cylinder?.Origin ?? surface.Cone?.Apex,surface.Cylinder?.Radius??0,sense)
            { HalfAngle = surface.Cone?.SemiAngleRadians ?? 0 };
    }
}
