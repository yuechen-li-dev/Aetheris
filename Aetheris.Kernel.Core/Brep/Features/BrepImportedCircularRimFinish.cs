using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

/// <summary>One complete ring. Entity selects the original STEP edge or existing finish face.</summary>
public sealed record StepCircularRim(int Entity, bool EdgeSelector, int[] Edges, int[] Faces, bool Hole,
    double X, double Y, double Z, double Diameter, string? Kind, double Size);

internal static partial class BrepImportedEdgeFinish
{
    // One sector per cap arc. Each wall panel has two axial generators
    // (on a periodic wall the same seam occurs twice).
    private sealed record Sector(Coedge CapUse, Coedge WallUse, FaceId Wall, EdgeId Generator,
        VertexId Top, VertexId Shoulder, double Sweep, FaceId? Strip, EdgeId? Meridian);
    private sealed record Ring(FaceId Cap, Point3D Center, Vector3D Axis, double Radius, bool Hole,
        Sector[] Sectors, ImportedEdgeFinishKind? Kind, double Size)
    {
        internal FaceId[] Strips => Sectors.Where(s => s.Strip != null).Select(s => s.Strip!.Value).ToArray();
    }
    private sealed record CircularRim(Ring Ring, ImportedEdgeFinishKind Kind, double Size);

    private static IEnumerable<Ring> Rings(BrepBody body, double tolerance, EdgeId? edge = null, FaceId? cap = null)
    {
        var t = body.Topology;
        var uses = t.Coedges.ToLookup(c => c.EdgeId);
        foreach (var face in t.Faces)
        {
            if (cap.HasValue && cap != face.Id || Surface(body, face.Id).Plane is null) continue;
            foreach (var loop in face.LoopIds)
            {
                var ids = t.GetLoop(loop).CoedgeIds;
                if (ids.Count == 0 || edge.HasValue && !ids.Any(id => t.GetCoedge(id).EdgeId == edge)) continue;
                if (!body.Bindings.TryGetFaceBoundaryRoleBinding(loop, out var role)) continue;
                var hole = role.Role == FaceBoundaryRole.Inner;
                if (cap.HasValue && hole || Curve(body, t.GetCoedge(ids[0]).EdgeId).Circle3 is null) continue;
                Ring? ring;
                try { ring = ReadRing(body, face.Id, ids.Select(t.GetCoedge).ToArray(), uses, hole, tolerance); }
                catch (Exception e) when (IsPlanFailure(e)) { continue; }
                if (ring != null) yield return ring;
            }
        }
    }

    private static Ring? ReadRing(BrepBody body, FaceId cap, Coedge[] rim, ILookup<EdgeId, Coedge> uses,
        bool hole, double tolerance)
    {
        const double eps = 1e-7;
        var t = body.Topology;
        var axis = Outward(body, cap);
        var normal = hole ? -axis : axis;
        var circle = Curve(body, rim[0].EdgeId).Circle3!.Value;
        var center = circle.Center;
        if (double.Abs((center - Surface(body, cap).Plane!.Value.Origin).Dot(axis)) > eps) return null;
        var sectors = new List<Sector>();
        ImportedEdgeFinishKind? kind = null;
        var size = 0d;
        var radius = circle.Radius;
        FaceId Owner(Coedge c) => body.Bindings.GetFaceBoundaryRoleBinding(c.LoopId).FaceId;
        Coedge Other(Coedge c) => uses[c.EdgeId].Single(u => u.Id != c.Id);
        Coedge[] Panel(Coedge c) => t.GetFace(Owner(c)).LoopIds is [var l] && t.GetLoop(l).CoedgeIds.Count == 4
            ? t.GetLoop(l).CoedgeIds.Select(t.GetCoedge).ToArray() : [];
        bool Parallel(Direction3D d) => d.ToVector().Cross(axis).Length < AngularTolerance;
        double Sweep(Coedge use)
        {
            var binding = body.Bindings.GetEdgeBinding(use.EdgeId);
            if (binding.TrimInterval is not { } trim) throw new ArgumentException("A circular rail needs a measured arc interval.");
            return trim.End - trim.Start;
        }
        foreach (var top in rim)
        {
            var edge = t.GetEdge(top.EdgeId);
            var vertex = top.IsReversed ? edge.EndVertexId : edge.StartVertexId;
            var sense = body.Bindings.GetEdgeBinding(top.EdgeId).OrientedEdgeSense != top.IsReversed;
            if (Curve(body, top.EdgeId).Circle3 is not { } arc || (arc.Center - center).Length > eps ||
                double.Abs(arc.Radius - circle.Radius) > eps || !Parallel(arc.Normal) ||
                (arc.Normal.ToVector().Dot(normal) > 0) != sense || Sweep(top) <= AngularTolerance) return null;
            var wallUse = Other(top);
            var surface = Surface(body, Owner(wallUse));
            var shoulder = vertex;
            FaceId? strip = null;
            EdgeId? meridian = null;
            if (surface.Torus != null || surface.Cone != null)
            {
                strip = Owner(wallUse);
                var panel = Panel(wallUse);
                var lower = panel.Single(c => c.EdgeId != top.EdgeId &&
                    Curve(body, c.EdgeId).Circle3 is { } a && Parallel(a.Normal));
                var bottom = Curve(body, lower.EdgeId).Circle3!.Value;
                var depth = (center - bottom.Center).Dot(axis);
                var type = surface.Torus != null ? ImportedEdgeFinishKind.Fillet : ImportedEdgeFinishKind.Chamfer;
                if (depth <= tolerance || (center - bottom.Center - axis * depth).Length > eps ||
                    double.Abs(bottom.Radius - circle.Radius - (hole ? -depth : depth)) > eps ||
                    double.Abs(Sweep(top) - Sweep(lower)) > eps ||
                    sectors.Count > 0 && (kind != type || double.Abs(depth - size) > eps)) return null;
                var aligned = body.Bindings.GetFaceBinding(strip.Value).Orientation.IsAlignedWithSurface;
                if (surface.Torus is { } torus && (!aligned || !Parallel(torus.Axis) ||
                    (torus.Center - bottom.Center).Length > eps || double.Abs(torus.MinorRadius - depth) > eps ||
                    double.Abs(torus.MajorRadius - circle.Radius) > eps || torus.MajorRadius <= depth)) return null;
                if (surface.Cone is { } cone && (aligned == hole || !Parallel(cone.Axis) ||
                    double.Abs(cone.SemiAngleRadians - double.Pi / 4) > AngularTolerance ||
                    (cone.Apex - center + cone.Axis.ToVector() * circle.Radius).Length > eps ||
                    (cone.Axis.ToVector().Dot(axis) > 0) != hole)) return null;
                var connector = panel.Select(c => t.GetEdge(c.EdgeId)).DistinctBy(e => e.Id)
                    .Single(e => e.Id != top.EdgeId && (e.StartVertexId == vertex || e.EndVertexId == vertex));
                meridian = connector.Id;
                shoulder = connector.StartVertexId == vertex ? connector.EndVertexId : connector.StartVertexId;
                if (type == ImportedEdgeFinishKind.Fillet
                    ? Curve(body, connector.Id).Circle3 is null ||
                        double.Abs(Sweep(panel.First(c => c.EdgeId == connector.Id)) - double.Pi / 2) > eps
                    : Curve(body, connector.Id).Line3 is null) return null;
                var direction = Direction3D.Create(Point(body, vertex) - center).ToVector();
                if ((Point(body, shoulder) - bottom.Center - direction * bottom.Radius).Length > eps) return null;
                wallUse = Other(lower);
                kind = type;
                size = depth;
                radius = bottom.Radius;
            }
            var wall = Owner(wallUse);
            if (Surface(body, wall).Cylinder is not { } cylinder || !Parallel(cylinder.Axis) ||
                body.Bindings.GetFaceBinding(wall).Orientation.IsAlignedWithSurface == hole ||
                (center - cylinder.Origin).Cross(axis).Length > eps || double.Abs(cylinder.Radius - radius) > eps)
                return null;
            var generator = Panel(wallUse).Select(c => t.GetEdge(c.EdgeId)).DistinctBy(e => e.Id)
                .Single(e => e.Id != wallUse.EdgeId && (e.StartVertexId == shoulder || e.EndVertexId == shoulder));
            var other = generator.StartVertexId == shoulder ? generator.EndVertexId : generator.StartVertexId;
            if (Curve(body, generator.Id).Line3 is not { } line || !Parallel(line.Direction) ||
                (Point(body, shoulder) - Point(body, other)).Dot(axis) <= tolerance) return null;
            sectors.Add(new(top, wallUse, wall, generator.Id, vertex, shoulder, Sweep(top), strip, meridian));
        }
        if (double.Abs(sectors.Sum(s => s.Sweep) - double.Tau) > AngularTolerance ||
            sectors.Select(s => s.Wall).Distinct().Count() != sectors.Count ||
            sectors.Any(s => s.Strip.HasValue != kind.HasValue)) return null;
        var walls = sectors.Select(s => s.Wall).ToHashSet();
        var strips = sectors.Select(s => s.Strip).ToHashSet();
        if (sectors.Any(s => uses[s.Generator].Any(c => !walls.Contains(Owner(c))) ||
            s.Meridian is { } m && uses[m].Any(c => !strips.Contains(Owner(c))))) return null;
        return new(cap, center, axis, radius, hole, sectors.ToArray(), kind, size);
    }

    // Some STEP writers reverse the entire wire on a periodic fillet. Both
    // rails then run with their neighbours. Permit orientation recovery only
    // for that complete pattern, before the usual strict manifold checks.
    private static BrepBody OrientCircularBands(BrepBody body, double tolerance)
    {
        var conflicts = body.Topology.Coedges.GroupBy(c => c.EdgeId)
            .Where(g => g.Count() == 2 && g.First().IsReversed == g.Last().IsReversed)
            .Select(g => g.Key).ToHashSet();
        if (conflicts.Count == 0) return body;
        foreach (var ring in Rings(body, tolerance).Where(r => r.Kind == ImportedEdgeFinishKind.Fillet))
        {
            if (!ring.Sectors.All(s => conflicts.Contains(s.CapUse.EdgeId) && conflicts.Contains(s.WallUse.EdgeId))) continue;
            foreach (var s in ring.Sectors)
            {
                conflicts.Remove(s.CapUse.EdgeId);
                conflicts.Remove(s.WallUse.EdgeId);
            }
        }
        if (conflicts.Count != 0) return body;
        var oriented = BrepLocalEditValidation.PrepareNativeBoundary(body);
        oriented.BoundaryEvidence = body.BoundaryEvidence;
        return oriented;
    }

    internal static StepCircularRim[] CircularRims(BrepBody body, double tolerance)
    {
        var result = new List<StepCircularRim>();
        foreach (var ring in Rings(body, tolerance))
        {
            var edges = ring.Sectors.Select(s => s.CapUse.EdgeId).ToArray();
            var seed = ring.Strips.Select(id => body.Bindings.GetFaceBinding(id).FinishGroupSeed).FirstOrDefault();
            var entity = seed ?? (ring.Kind == null
                ? edges.Select(id => body.Bindings.GetEdgeBinding(id).SourceStepEntityId).Min()
                : ring.Strips.Select(id => body.Bindings.GetFaceBinding(id).SourceStepEntityId).Min());
            if (entity is not { } selector) continue;
            var p = ring.Center;
            result.Add(new(selector, ring.Kind == null || body.Bindings.GetFaceBinding(ring.Strips[0]).FinishSeedIsEdge, edges.Select(id => id.Value).ToArray(),
                ring.Strips.Select(id => id.Value).ToArray(), ring.Hole, p.X, p.Y, p.Z, ring.Radius * 2, ring.Kind?.ToString(), ring.Size));
        }
        return result.OrderBy(r => r.Entity).ToArray();
    }

    private static CircularRim PlanCircularRim(BrepBody source, EdgeId? selected, FaceId? requestedCap,
        ImportedEdgeFinishKind kind, double size, double tolerance, double clearance)
    {
        var ring = Rings(source, tolerance, selected, requestedCap).SingleOrDefault(r => r.Kind == null)
            ?? throw new ArgumentException("Select a complete sharp circular rim between a flat face and a cylindrical wall. For an existing round or bevel, edit its face.");
        var axis = ring.Axis;
        var radial = Direction3D.Create(Point(source, ring.Sectors[0].Top) - ring.Center).ToVector();
        var side = axis.Cross(radial);
        var margin = tolerance + clearance;
        var low = ring.Hole ? ring.Radius : ring.Radius - size;
        var high = ring.Hole ? ring.Radius + size : ring.Radius;
        if (low <= margin || kind == ImportedEdgeFinishKind.Fillet && !ring.Hole && low <= size + tolerance)
            throw new ArgumentException("Reduce the size to leave a positive cap and a ring torus for a fillet.");
        var excluded = ring.Sectors.SelectMany(s => new[] { s.CapUse.EdgeId, s.Generator }).ToHashSet();
        var walls = ring.Sectors.Select(s => s.Wall).ToHashSet();
        foreach (var s in ring.Sectors)
        {
            var generator = source.Topology.GetEdge(s.Generator);
            var end = generator.StartVertexId == s.Top ? generator.EndVertexId : generator.StartVertexId;
            var length = (ring.Center - Point(source, end)).Dot(axis);
            if (length <= size + margin)
                throw new ArgumentException(FormattableString.Invariant($"Only {length:G6} mm of straight wall remains here. Reduce size plus clearance below {length - tolerance:G6} mm."));
        }
        foreach (var e in source.Topology.Edges.Where(e => !excluded.Contains(e.Id)))
        {
            if (Curve(source, e.Id).Circle3 is { } c && c.Normal.ToVector().Cross(axis).Length < AngularTolerance &&
                RadiallyClear(c.Center, c.Radius, c.Radius)) continue;
            if (!Clears(direction => CurveRange(source, e.Id, ring.Center, direction)))
                throw new ArgumentException($"The rim finish reaches boundary edge {e.Id.Value}. Reduce the size or use the other end.");
        }
        foreach (var face in source.Topology.Faces.Where(f => f.Id != ring.Cap && !walls.Contains(f.Id)))
        {
            var surface = Surface(source, face.Id);
            if (surface.Cylinder is { } c && c.Axis.ToVector().Cross(axis).Length < AngularTolerance &&
                RadiallyClear(c.Origin, c.Radius, c.Radius)) continue;
            if (surface.Torus is { } t && t.Axis.ToVector().Cross(axis).Length < AngularTolerance &&
                RadiallyClear(t.Center, t.MajorRadius - t.MinorRadius, t.MajorRadius + t.MinorRadius)) continue;
            if (!Clears(direction => FaceRange(source, face, ring.Center, direction)))
                throw new ArgumentException($"The rim finish may reach face {face.Id.Value}. Reduce the size or use the other end.");
        }
        return new(ring, kind, size);

        // An AABB fills the central void of a ring. Use the true radial
        // interval for parallel analytic surfaces, including eccentric bores.
        bool RadiallyClear(Point3D p, double min, double max)
        {
            var d = (p - ring.Center).Cross(axis).Length;
            return d + max + margin < low || d - max > high + margin || min - d > high + margin;
        }
        bool Clears(Func<Vector3D, Range> project)
        {
            if (new Range(-size, 0).Clears(project(axis), margin)) return true;
            var x = project(radial);
            var y = project(side);
            var outer = double.Hypot(double.Max(double.Abs(x.Low), double.Abs(x.High)), double.Max(double.Abs(y.Low), double.Abs(y.High)));
            var inner = double.Hypot(double.Max(0, double.Max(x.Low, -x.High)), double.Max(0, double.Max(y.Low, -y.High)));
            return outer + margin < low || inner > high + margin;
        }
    }

    private static ImportedEdgeFinishWitness SpliceCircularRim(BrepBody source, CircularRim region, double tolerance)
        => RewriteRing(source, region.Ring, region.Kind, region.Size, tolerance);

    // The same patch restores a sharp corner or cuts a complete new band.
    // Cap rails run in cap traversal order. Neighbour sectors share a meridian.
    private static ImportedEdgeFinishWitness RewriteRing(BrepBody source, Ring ring, ImportedEdgeFinishKind? kind,
        double size, double tolerance)
    {
        var sectors = ring.Sectors;
        var removed = sectors.SelectMany(s => new[] { s.Top, s.Shoulder }).ToHashSet();
        var patch = new Patch(source, tolerance, removed, ring.Strips.ToHashSet());
        var axis = ring.Axis;
        var center = ring.Center;
        var shoulder = center - axis * size;
        var radius = ring.Radius + (ring.Hole ? size : -size);
        var normal = Direction3D.Create(ring.Hole ? -axis : axis);
        var radial = sectors.Select(s => Direction3D.Create(Point(source, s.Top) - center)).ToArray();
        var top = radial.Select(d => patch.Vertex(center + d.ToVector() * radius)).ToArray();
        var bottom = kind == null ? top : radial.Select(d => patch.Vertex(shoulder + d.ToVector() * ring.Radius)).ToArray();
        var generators = new Dictionary<EdgeId, EdgeId>();
        var retired = new HashSet<EdgeId>();
        var meridians = new EdgeId[sectors.Length];
        var finishes = new List<FaceId>();
        var boundary = new List<Use>();
        for (var i = 0; i < sectors.Length; ++i)
        {
            var s = sectors[i];
            var line = source.Topology.GetEdge(s.Generator);
            generators[s.Generator] = line.StartVertexId == s.Shoulder
                ? patch.Line(bottom[i], line.EndVertexId) : patch.Line(line.StartVertexId, bottom[i]);
            retired.UnionWith([s.Generator, s.CapUse.EdgeId, s.WallUse.EdgeId]);
            if (s.Meridian is { } old) retired.Add(old);
            if (kind == ImportedEdgeFinishKind.Chamfer) meridians[i] = patch.Line(top[i], bottom[i]);
            if (kind == ImportedEdgeFinishKind.Fillet)
            {
                var section = new Circle3Curve(shoulder + radial[i].ToVector() * radius,
                    Direction3D.Create(normal.ToVector().Cross(radial[i].ToVector())), size, Direction3D.Create(axis));
                meridians[i] = patch.Edge(top[i], bottom[i], CurveGeometry.FromCircle(section), new(0, double.Pi / 2));
            }
        }
        for (var i = 0; i < sectors.Length; ++i)
        {
            var j = (i + 1) % sectors.Length;
            var s = sectors[i];
            EdgeId Rail(VertexId[] vertices, Point3D origin, double r) => patch.Edge(vertices[i], vertices[j],
                CurveGeometry.FromCircle(new(origin, normal, r, radial[i])), new(0, s.Sweep));
            var capEdge = Rail(top, center, radius);
            var wallEdge = kind == null ? capEdge : Rail(bottom, shoulder, ring.Radius);
            boundary.Add(new(capEdge, false));
            patch.Loop(s.WallUse.LoopId, s.Wall, source.Topology.GetLoop(s.WallUse.LoopId).CoedgeIds
                .Select(source.Topology.GetCoedge).Select(use => use.EdgeId == s.WallUse.EdgeId ? new Use(wallEdge, true)
                    : generators.TryGetValue(use.EdgeId, out var replacement) ? new Use(replacement, use.IsReversed)
                    : new Use(use.EdgeId, use.IsReversed, use.Id)).ToArray());
            if (kind == null) continue;
            var surface = kind == ImportedEdgeFinishKind.Chamfer
                ? SurfaceGeometry.FromCone(new(center, Direction3D.Create(-normal.ToVector()), radius, double.Pi / 4, radial[i]))
                : SurfaceGeometry.FromTorus(new(shoulder, Direction3D.Create(axis), radius, size, radial[i]));
            finishes.Add(patch.Finish(surface, [new(capEdge, true), new(meridians[i], false),
                new(wallEdge, false), new(meridians[j], true)], kind == ImportedEdgeFinishKind.Fillet || !ring.Hole));
        }
        patch.Loop(sectors[0].CapUse.LoopId, ring.Cap, boundary);
        return new(patch.Build(retired), finishes, [ring.Cap, .. sectors.Select(s => s.Wall)], retired.ToArray());
    }

    private static (BrepBody Body, FaceId[] Removed)? EditRing(BrepBody body, int entity, bool edgeSelector, bool add,
        string? kind, double size, double clearance, double tolerance)
    {
        var old = add ? null : Rings(body, tolerance).SingleOrDefault(r => r.Strips.Any(id =>
        {
            var binding = body.Bindings.GetFaceBinding(id);
            return binding.FinishSeedIsEdge == edgeSelector && (binding.FinishGroupSeed ?? binding.SourceStepEntityId) == entity;
        }));
        EdgeId edge;
        if (old == null)
        {
            if (!edgeSelector) return null;
            if (!add) throw new ArgumentException("This edge has no circular finish to edit. Select the original finish face or add a circular rim first.");
            var matches = body.Bindings.EdgeBindings.Where(e => e.SourceStepEntityId == entity).ToArray();
            if (matches is not [var selected]) throw new ArgumentException("Select an original sharp circular STEP edge that is still present.");
            edge = selected.EdgeId;
        }
        else
        {
            if (old.Kind.ToString() == kind && double.Abs(size - old.Size) < 1e-7)
                throw new ArgumentException("Change the size or type, or choose Remove.");
            var sharp = RewriteRing(body, old, null, 0, tolerance);
            BrepLocalEditValidation.RequireQualified(sharp.Body, tolerance, body);
            body = sharp.Body;
            edge = body.Topology.GetCoedge(body.Topology.GetLoop(old.Sectors[0].CapUse.LoopId).CoedgeIds[0]).EdgeId;
            PlanCircularRim(body, edge, null, old.Kind!.Value, old.Size, tolerance, tolerance);
            if (kind == null) return (body, old.Strips);
        }
        if (!double.IsFinite(size) || !double.IsFinite(clearance) || size <= tolerance || clearance <= tolerance)
            throw new ArgumentException("Finish size and clearance must exceed the import tolerance.");
        var plan = PlanCircularRim(body, edge, null, Enum.Parse<ImportedEdgeFinishKind>(kind!), size, tolerance, clearance);
        var result = SpliceCircularRim(body, plan, tolerance);
        BrepLocalEditValidation.RequireQualified(result.Body, tolerance, body);
        foreach (var face in result.FinishFaces) result.Body.Bindings.SetFinishGroupSeed(face, entity, edgeSelector);
        return (result.Body, old?.Strips ?? []);
    }
}
