using Aetheris.Kernel.Core.Brep.Surgery;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

public sealed record StepFootprint(string Kind, double X, double Y, double Width, double Length, double Radius);
public sealed record StepPrism(int Entity, int Cap, int[] Walls, int Deck, bool Boss, double Level,
    double Bottom, double Size, StepFootprint Profile, int Bores);

public static partial class BrepThroughHoleRevision
{
    private static IEnumerable<Region> PrismBores(BrepBody body, StepPrism feature)
    {
        var cap = new FaceId(feature.Cap);
        var z = feature.Level + feature.Size;
        var incidence = Incidence(body);
        var capFace = body.Topology.GetFace(cap);
        foreach (var loop in capFace.LoopIds.Where(l => body.Bindings.GetFaceBoundaryRoleBinding(l).Role == FaceBoundaryRole.Inner))
        {
            var e = body.Topology.GetCoedge(body.Topology.GetLoop(loop).CoedgeIds.First()).EdgeId;
            const string message = "This boss needs straight through bores to the underside. " +
                "Remove any blind hole, recess or nested feature first, or choose a different boss.";
            Region region;
            try { region = Recognize(body, incidence[e].Single(id => id != cap), incidence, allowAxialBands: true); }
            catch (Exception ex) when (IsRecognitionFailure(ex)) { throw new ArgumentException(message, ex); }
            if (!feature.Boss || region.Axis != 2 || double.Abs(region.Low - feature.Bottom) > Tol ||
                double.Abs(region.High - z) > Tol)
                throw new ArgumentException(message);
            yield return region;
        }
    }

    // Suppress the entire closed extrusion and its openings in one rewrite.
    // Never collapse the walls to zero height. A retained bore is rebuilt on
    // the deck and its original exit, independent of axial STEP patch splits.
    internal static (BrepBody Body, HashSet<FaceId> Removed) RemovePrism(
        BrepBody body, StepPrism feature, bool? keepBores, double tolerance)
    {
        RequireQualified(body, tolerance);
        if (feature.Bores > 0 && keepBores is null)
            throw new ArgumentException("Choose bores: Keep to keep the through hole or bores: Fill to close it.");
        if (feature.Bores == 0 && keepBores.HasValue)
            throw new ArgumentException("This feature has no bore. Omit the bores setting.");
        var cap = new FaceId(feature.Cap);
        var deck = new FaceId(feature.Deck);
        var removed = feature.Walls.Select(i => new FaceId(i)).ToHashSet();
        var wallEdges = removed.SelectMany(id => Edges(body, body.Topology.GetFace(id))).ToHashSet();
        var rim = body.Topology.GetFace(deck).LoopIds.Where(l =>
            body.Bindings.GetFaceBoundaryRoleBinding(l).Role == FaceBoundaryRole.Inner &&
            body.GetCoedgeIds(l).Select(body.GetCoedgeEdgeId).Any(wallEdges.Contains)).ToArray();
        if (rim.Length != 1 || !body.GetCoedgeIds(rim[0]).Select(body.GetCoedgeEdgeId).All(wallEdges.Contains))
            throw new ArgumentException("Select a feature with one complete, isolated rim on the supporting face.");

        removed.Add(cap);
        var loops = rim.ToHashSet();
        var bores = PrismBores(body, feature).ToArray();
        foreach (var bore in bores)
        {
            removed.UnionWith(bore.Walls);
            loops.Add(bore.Openings.Single(o => o.Face.Id != cap).Loop.Id);
        }
        var output = BrepLocalBoundaryRewrite.Apply(body, removed, loops);
        BrepLocalEditValidation.RequireQualified(output, tolerance, body);
        if (keepBores == true)
        {
            foreach (var bore in bores)
            {
                var c = bore.Cylinder;
                var exit = bore.Openings.Single(o => o.Face.Id != cap).Face.Id;
                var cut = TryInsert(output, deck, exit, new(c.Origin.X, c.Origin.Y, feature.Level),
                    2 * c.Radius, tolerance, double.Max(.1, 2 * tolerance));
                if (!cut.IsSuccess)
                    throw new ArgumentException("Cannot keep this bore. " + cut.Diagnostics[0].Message +
                        " Review nearby features or choose Fill to close the bore.");
                output = cut.Value.Body;
            }
        }
        return (output, removed);
    }

    // The caller resolves the pinned cap anew on the current solid. Preserve
    // topology, including seams where the STEP writer split a cylinder.
    internal static (BrepBody Body, HashSet<FaceId> Through) RevisePrism(BrepBody body, StepPrism feature,
        StepFootprint next, double size, double clearance, double tolerance)
    {
        RequireQualified(body, tolerance);
        var old = feature.Profile;
        var cap = new FaceId(feature.Cap);
        var deck = new FaceId(feature.Deck);
        var walls = feature.Walls.Select(i=>new FaceId(i)).ToHashSet();
        var z = feature.Level + (feature.Boss ? feature.Size : -feature.Size);
        var dz = (size-feature.Size) * (feature.Boss ? 1 : -1);
        var margin = double.Max(.1, 2*tolerance);
        if (!double.IsFinite(clearance) || clearance < margin)
            throw new ArgumentException($"Keep at least {margin:G6} mm of clearance.");
        if (!new[] {next.X,next.Y,next.Width,next.Length,next.Radius,size}.All(double.IsFinite)
            || size < margin || double.Min(next.Width,next.Length) < margin)
            throw new ArgumentException($"Use finite dimensions of at least {margin:G6} mm.");
        var shortSide = double.Min(next.Width,next.Length);
        if (next.Kind != old.Kind || next.Kind switch
        {
            "Circle" => next.Width != next.Length || next.Width != 2*next.Radius,
            "Rect" => next.Radius != 0,
            "RoundedRect" => next.Radius < margin || shortSide - 2*next.Radius < margin,
            "Slot" => next.Radius != shortSide/2 || double.Abs(next.Width-next.Length)<margin ||
                (next.Width>next.Length)!=(old.Width>old.Length),
            _ => true
        }) throw new ArgumentException("Keep the profile family and orientation. Reduce the corner radius or increase the smaller dimension to leave a straight edge.");
        if (!feature.Boss && feature.Level - feature.Bottom - size < clearance - Tol)
            throw new ArgumentException($"Reduce depth to {feature.Level-feature.Bottom-clearance:G7} mm or less to keep {clearance:G6} mm under the pocket.");

        var points = Points(body);
        var through = new HashSet<FaceId>();
        foreach (var region in PrismBores(body, feature))
        {
            through.UnionWith(region.Walls);
            var c = region.Cylinder;
            var dx = double.Abs(c.Origin.X-old.X) - next.Width/2 + next.Radius;
            var dy = double.Abs(c.Origin.Y-old.Y) - next.Length/2 + next.Radius;
            var room = next.Radius - double.Hypot(double.Max(0,dx),double.Max(0,dy)) - double.Min(0,double.Max(dx,dy)) - c.Radius;
            if (room < clearance-Tol)
                throw new ArgumentException($"Enlarge the boss. Its through bore needs {clearance:G6} mm of wall.");
        }
        // A single rectangular outer rim certifies containment, even on
        // chamfered stock. Exclude unrelated faces conservatively in XY.
        Box Rectangle(Face face)
        {
            var outer = face.LoopIds.Single(l=>body.Bindings.GetFaceBoundaryRoleBinding(l).Role==FaceBoundaryRole.Outer);
            var rim = body.GetCoedgeIds(outer).Select(body.GetCoedgeEdgeId).ToArray();
            if (rim.Length!=4 || rim.Any(id=>Curve(body,id).Line3 is not { } l ||
                double.Abs(l.Direction.X*l.Direction.Y)>Tol))
                throw new ArgumentException("Choose a feature on a rectangular deck with a flat rectangular underside.");
            return Bounds(rim.SelectMany(id=>CurveHull(body,id)).ToArray());
        }
        var footprint = Rectangle(body.Topology.GetFace(deck));
        var floor = body.Topology.Faces.Single(f=>Surface(body,f.Id).Plane is { } p &&
            double.Abs(p.Normal.Z)>1-Tol && double.Abs(p.Origin.Z-feature.Bottom)<Tol);
        void Inside(Box bounds)
        {
            if (next.X-next.Width/2 < bounds.Min.X+clearance-Tol || next.X+next.Width/2 > bounds.Max.X-clearance+Tol ||
                next.Y-next.Length/2 < bounds.Min.Y+clearance-Tol || next.Y+next.Length/2 > bounds.Max.Y-clearance+Tol)
                throw new ArgumentException($"Move toward the center or shrink the profile to keep {clearance:G6} mm from the outside rim.");
        }
        Inside(footprint);
        Inside(Rectangle(floor));
        foreach (var f in body.Topology.Faces)
        {
            if (f.Id==deck || f.Id==cap || f.Id==floor.Id || walls.Contains(f.Id) || through.Contains(f.Id)) continue;
            var box = FaceBounds(body,f);
            var x = double.Max(box.Min.X-next.X,next.X-box.Max.X) - next.Width/2 + next.Radius;
            var y = double.Max(box.Min.Y-next.Y,next.Y-box.Max.Y) - next.Length/2 + next.Radius;
            if (double.Hypot(double.Max(0,x),double.Max(0,y))-next.Radius < clearance-Tol)
                throw new ArgumentException($"Move or shrink the profile to keep {clearance:G6} mm from the nearby feature (face {f.Id.Value}).");
        }

        var offsets = new Vector3D(next.X-old.X,next.Y-old.Y,0);
        double Shift(double value,double origin,double width,double target)
        {
            var half = width/2-old.Radius;
            var local = value-origin;
            if (half < Tol) return local*next.Radius/old.Radius;
            var inner = double.Clamp(local,-half,half);
            return inner*(target/2-next.Radius)/half + (old.Radius==0 ? 0 : (local-inner)*next.Radius/old.Radius);
        }
        Point3D Move(Point3D p, bool bore)
        {
            var height = bore ? dz * double.Clamp((p.Z-feature.Level)/feature.Size,0,1)
                : double.Abs(p.Z-z)<Tol ? dz : 0;
            return bore ? p + offsets + new Vector3D(0,0,height) :
                new(next.X+Shift(p.X,old.X,old.Width,next.Width), next.Y+Shift(p.Y,old.Y,old.Length,next.Length), p.Z+height);
        }
        var patch = walls.Concat(through).ToHashSet();
        var edges = patch.SelectMany(id=>Edges(body,body.Topology.GetFace(id))).ToHashSet();
        var bores = through.SelectMany(id=>Edges(body,body.Topology.GetFace(id))).ToHashSet();
        var original = Points(body);
        foreach (var id in edges)
        {
            var edge = body.Topology.GetEdge(id);
            foreach (var v in new[] {edge.StartVertexId,edge.EndVertexId})
                points[v] = Move(original[v],bores.Contains(id));
        }
        var geometry = body.Geometry.Clone();
        var nextCurve = geometry.Curves.Max(p=>p.Key.Value);
        var nextSurface = geometry.Surfaces.Max(p=>p.Key.Value);
        var bindings = new BrepBindingModel();
        foreach (var binding in body.Bindings.FaceBindings)
        {
            var id = binding.FaceId;
            if (id != cap && !patch.Contains(id)) { bindings.AddFaceBinding(binding); continue; }
            var surface = Surface(body,id);
            var vertex = body.Topology.GetEdge(Edges(body,body.Topology.GetFace(id)).First()).StartVertexId;
            SurfaceGeometry replacement;
            if (surface.Plane is { } p)
            {
                var shift = id==cap ? new Vector3D(0,0,dz) : points[vertex]-original[vertex];
                replacement = SurfaceGeometry.FromPlane(new(p.Origin+shift,p.Normal,p.UAxis));
            }
            else if (surface.Cylinder is { } c)
            {
                bool bore = through.Contains(id);
                var center = Move(c.Origin,bore);
                replacement = SurfaceGeometry.FromCylinder(new(new(center.X,center.Y,c.Origin.Z),c.Axis,
                    bore ? c.Radius : next.Radius,c.XAxis));
            }
            else throw new ArgumentException("A drafted or blended wall cannot be resized.");
            var key = new SurfaceGeometryId(++nextSurface);
            geometry.AddSurface(key,replacement);
            bindings.AddFaceBinding(binding with { SurfaceGeometryId = key });
        }
        foreach (var binding in body.Bindings.EdgeBindings)
        {
            if (!edges.Contains(binding.EdgeId)) { bindings.AddEdgeBinding(binding); continue; }
            var e = body.Topology.GetEdge(binding.EdgeId);
            var curve = Curve(body,e.Id);
            var trim = binding.TrimInterval ?? throw new ArgumentException("Missing profile trim.");
            CurveGeometry replacement;
            if (curve.Circle3 is { } arc)
            {
                var bore = bores.Contains(e.Id);
                replacement = CurveGeometry.FromCircle(new(Move(arc.Center,bore),arc.Normal,
                    bore ? arc.Radius : next.Radius,arc.XAxis));
            }
            else if (curve.Line3 is not null)
            {
                var a = points[e.StartVertexId]; var b = points[e.EndVertexId];
                if (!binding.OrientedEdgeSense) (a,b)=(b,a);
                replacement = CurveGeometry.FromLine(new(a,Direction3D.Create(b-a)));
                trim = new(0,(b-a).Length);
            }
            else throw new ArgumentException("A wall edge is neither circular nor straight.");
            var key = new CurveGeometryId(++nextCurve);
            geometry.AddCurve(key,replacement);
            bindings.AddEdgeBinding(binding with {CurveGeometryId=key,TrimInterval=trim});
        }
        foreach(var role in body.Bindings.FaceBoundaryRoleBindings) bindings.AddFaceBoundaryRoleBinding(role);
        foreach(var loop in body.Bindings.VertexLoopParameterBindings) bindings.AddVertexLoopParameterBinding(loop);
        foreach(var use in body.Bindings.PcurveBindings)
            if (!edges.Contains(body.Topology.GetCoedge(use.CoedgeId).EdgeId)) bindings.AddPcurveBinding(use);
        var recovery = BrepPcurveRecovery.Populate(body.Topology,geometry,bindings);
        if (!recovery.IsSuccess) throw new ArgumentException(string.Join(" ", recovery.Diagnostics.Select(d=>d.Message)));
        var output = new BrepBody(body.Topology.Clone(),geometry,bindings,points,body.ShellRepresentation);
        BrepLocalEditValidation.RequireQualified(output,tolerance,body);
        return (output,through);
    }
}
