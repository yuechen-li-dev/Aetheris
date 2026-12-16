using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

/// <summary>
/// Bounded display lane for natural rectangular spline patches and simple planar caps.
/// Samples each source edge once; every face reuses those boundary positions. Arbitrary
/// trimmed splines and holes remain outside this lane. Never alters BRep.
/// </summary>
public static class RectangularSplineDisplayTessellator
{
    private const double BoundaryTolerance = 1e-5;

    public static bool TryTessellate(BrepBody body, DisplayTessellationOptions options, out DisplayTessellationResult result)
    {
        result = default!;
        if (options.Validate().Count != 0 || options.MaximumSegments > 256
            || !body.Geometry.Surfaces.Any(s => s.Value.Kind == SurfaceGeometryKind.BSplineSurfaceWithKnots)
            || body.Geometry.Surfaces.Any(s => s.Value.Kind is not (SurfaceGeometryKind.Plane or SurfaceGeometryKind.BSplineSurfaceWithKnots))) return false;
        for (var segments = options.MinimumSegments; ; segments = int.Min(segments * 2, options.MaximumSegments))
        {
            if (!TryBuild(body, options, segments, out result, out var withinTolerance)) return false;
            if (withinTolerance) return true;
            if (segments == options.MaximumSegments) break;
        }
        // A square grid cannot fit a long, thin patch such as a wire wound into a spring:
        // it needs hundreds of samples along the wire and a handful around it.
        return TryAnisotropic(body, options, out result);
    }

    /// <summary>
    /// Opposite sides of a rectangular patch share a sample count, so edges fall into
    /// classes that neighbouring faces agree on. Each class doubles on its own until
    /// every cell meets the tolerances in its direction, within a per-face cell budget
    /// of <see cref="DisplayTessellationOptions.MaximumSegments"/> squared.
    /// </summary>
    private static bool TryAnisotropic(BrepBody body, DisplayTessellationOptions options, out DisplayTessellationResult result)
    {
        result = default!;
        var parent = new Dictionary<EdgeId, EdgeId>();
        EdgeId Find(EdgeId e)
        {
            while (parent.TryGetValue(e, out var p) && p != e) e = parent[e] = parent.TryGetValue(p, out var g) ? g : p;
            return e;
        }
        void Union(EdgeId a, EdgeId b) { var (ra, rb) = (Find(a), Find(b)); if (ra != rb) parent[ra.Value < rb.Value ? rb : ra] = ra.Value < rb.Value ? ra : rb; }
        foreach (var face in body.Topology.Faces)
        {
            if (!body.TryGetFaceSurfaceGeometry(face.Id, out var support) || support?.BSplineSurfaceWithKnots is null) continue;
            var loops = body.GetLoopIds(face.Id).ToArray();
            if (loops.Length != 1) return false;
            var coedges = body.GetCoedgeIds(loops[0]).Select(body.Topology.GetCoedge).ToArray();
            if (coedges.Length != 4) return false;
            Union(coedges[0].EdgeId, coedges[2].EdgeId);
            Union(coedges[1].EdgeId, coedges[3].EdgeId);
        }
        var counts = new Dictionary<EdgeId, int>();
        int Count(EdgeId edge) => counts.TryGetValue(Find(edge), out var n) ? n : options.MinimumSegments;
        var limit = options.MaximumSegments * 16;
        for (var round = 0; round < 32; round++)
        {
            var failing = new HashSet<EdgeId>();
            if (!TryBuild(body, options, options.MinimumSegments, out result, out var withinTolerance, Count, failing)) return false;
            if (withinTolerance) return true;
            var grow = failing.Select(Find).Distinct().ToArray();
            if (grow.Length == 0) break;
            foreach (var root in grow)
            {
                var next = Count(root) * 2;
                if (next > limit) { result = default!; return false; }
                counts[root] = next;
            }
        }
        result = default!;
        return false;
    }

    private static bool TryBuild(BrepBody body, DisplayTessellationOptions options, int segments,
        out DisplayTessellationResult result, out bool withinTolerance,
        Func<EdgeId, int>? edgeCount = null, HashSet<EdgeId>? failingEdges = null)
    {
        result = default!;
        withinTolerance = true;
        var edges = new Dictionary<EdgeId, Point3D[]>();
        foreach (var edge in body.Topology.Edges)
        {
            if (!body.Bindings.TryGetEdgeBinding(edge.Id, out var binding) || binding.TrimInterval is not { } interval
                || !body.TryGetEdgeCurveGeometry(edge.Id, out var curve)) return false;
            Func<double, Point3D>? evaluate = curve?.Kind switch
            {
                CurveGeometryKind.Line3 => curve.Line3!.Value.Evaluate,
                CurveGeometryKind.BSpline3 => curve.BSpline3!.Value.Evaluate,
                _ => null
            };
            if (evaluate is null) return false;
            var count = edgeCount?.Invoke(edge.Id) ?? segments;
            var points = Enumerable.Range(0, count + 1).Select(i => evaluate(interval.Start + (interval.End - interval.Start) * i / count)).ToArray();
            if (!body.TryGetVertexPoint(edge.StartVertexId, out var start) || !body.TryGetVertexPoint(edge.EndVertexId, out var end)
                || (points[0] - start).Length > BoundaryTolerance || (points[^1] - end).Length > BoundaryTolerance) return false;
            points[0] = start; points[^1] = end;
            edges.Add(edge.Id, points);
        }
        var patches = new List<DisplayFaceMeshPatch>();
        foreach (var face in body.Topology.Faces.OrderBy(f => f.Id.Value))
        {
            if (!body.Bindings.TryGetFaceBinding(face.Id, out var binding) || !body.TryGetFaceSurfaceGeometry(face.Id, out var support)) return false;
            var loops = body.GetLoopIds(face.Id).ToArray();
            if (loops.Length != 1) return false;
            var coedges = body.GetCoedgeIds(loops[0]).Select(body.Topology.GetCoedge).ToArray();
            var sign = binding.Orientation.IsAlignedWithSurface ? 1d : -1d;
            if (support?.Plane is { } plane)
            {
                var boundary = coedges.SelectMany(c => (c.IsReversed ? edges[c.EdgeId].Reverse() : edges[c.EdgeId]).Take(edges[c.EdgeId].Length - 1)).ToArray();
                if (boundary.Length < 3) return false;
                var center = new Point3D(boundary.Average(p => p.X), boundary.Average(p => p.Y), boundary.Average(p => p.Z));
                var normal = plane.Normal.ToVector() * sign;
                // Keep the existing convex fan. Concave caps reuse the ordinary
                // simple-polygon triangulator over these same shared edge samples.
                var winding = 0;
                var convex = true;
                for (var i = 0; i < boundary.Length; i++)
                {
                    if (double.Abs((boundary[i] - plane.Origin).Dot(plane.Normal.ToVector())) > BoundaryTolerance) return false;
                    var cross = (boundary[i] - center).Cross(boundary[(i + 1) % boundary.Length] - center).Dot(normal);
                    if (double.Abs(cross) < 1e-12) { convex = false; continue; }
                    var direction = System.Math.Sign(cross);
                    if (winding != 0 && winding != direction) convex = false;
                    winding = direction;
                    var a = boundary[(i + 1) % boundary.Length] - boundary[i];
                    var b = boundary[(i + 2) % boundary.Length] - boundary[(i + 1) % boundary.Length];
                    if (a.Cross(b).Dot(normal) * winding < -1e-8) convex = false;
                }
                if (!convex)
                {
                    if (!PlanarPolygonTriangulator.TryTriangulate(boundary, normal, out var capIndices, out _)) return false;
                    patches.Add(new(face.Id, boundary, Enumerable.Repeat(normal, boundary.Length).ToArray(), capIndices));
                    continue;
                }
                var positions = boundary.Append(center).ToArray();
                var indices = new List<int>();
                for (var i = 0; i < boundary.Length; i++) AddTriangle(indices, boundary.Length, i, (i + 1) % boundary.Length, positions, normal);
                patches.Add(new(face.Id, positions, Enumerable.Repeat(normal, positions.Length).ToArray(), indices));
                continue;
            }
            if (support?.BSplineSurfaceWithKnots is not { } spline || coedges.Length != 4) return false;
            Point3D Evaluate(double u, double v) => spline.Evaluate(spline.DomainStartU + (spline.DomainEndU - spline.DomainStartU) * u,
                spline.DomainStartV + (spline.DomainEndV - spline.DomainStartV) * v);
            Vector3D Normal(double u, double v)
            {
                const double h = 1e-5;
                var du = Evaluate(double.Min(1, u + h), v) - Evaluate(double.Max(0, u - h), v);
                var dv = Evaluate(u, double.Min(1, v + h)) - Evaluate(u, double.Max(0, v - h));
                if (!du.TryNormalize(out du) || !dv.TryNormalize(out dv) || !du.Cross(dv).TryNormalize(out var n)) return default;
                return n * sign;
            }
            // A square grid (edgeCount null) keeps the historical criterion and output exactly.
            var pairA = edgeCount?.Invoke(coedges[0].EdgeId) ?? segments;
            var pairB = edgeCount?.Invoke(coedges[1].EdgeId) ?? segments;
            Point3D[]? pointsGrid = null;
            Vector3D[] normals = [];
            int su = 0, sv = 0;
            EdgeId uEdge = default, vEdge = default;
            foreach (var (tryU, tryV) in pairA == pairB ? [(pairA, pairB)] : new[] { (pairA, pairB), (pairB, pairA) })
            {
                if (edgeCount is not null && (long)tryU * tryV > (long)options.MaximumSegments * options.MaximumSegments) return false;
                if (TryGrid(tryU, tryV, out var grid, out var gridNormals, out var alongU, out var alongV, out var degenerate))
                {
                    (pointsGrid, normals, su, sv, uEdge, vEdge) = (grid, gridNormals, tryU, tryV, alongU, alongV);
                    break;
                }
                if (degenerate) return false;
            }
            if (pointsGrid is null) return false;
            int Id(int u, int v) => v * (su + 1) + u;
            var triangles = new List<int>();
            var cosine = double.Cos(options.AngularToleranceRadians);
            bool failU = false, failV = false, failCell = false;
            for (var v = 0; v < sv; v++) for (var u = 0; u < su; u++)
            {
                var a = Id(u, v); var b = Id(u + 1, v); var c = Id(u + 1, v + 1); var d = Id(u, v + 1);
                var midpoint = Evaluate((u + .5) / su, (v + .5) / sv);
                var linear = pointsGrid[a] + (pointsGrid[c] - pointsGrid[a]) * .5;
                var normal = Normal((u + .5) / su, (v + .5) / sv);
                if ((midpoint - linear).Length > options.ChordTolerance || new[] { a, b, c, d }.Any(i => normals[i].Dot(normal) < cosine))
                {
                    withinTolerance = false;
                    failCell = true;
                }
                if (failingEdges is not null)
                {
                    // Attribute a failure to the direction that causes it.
                    var uMid = Evaluate((u + .5) / su, (double)v / sv);
                    if ((uMid - (pointsGrid[a] + (pointsGrid[b] - pointsGrid[a]) * .5)).Length > options.ChordTolerance || normals[a].Dot(normals[b]) < cosine) failU = true;
                    var vMid = Evaluate((double)u / su, (v + .5) / sv);
                    if ((vMid - (pointsGrid[a] + (pointsGrid[d] - pointsGrid[a]) * .5)).Length > options.ChordTolerance || normals[a].Dot(normals[d]) < cosine) failV = true;
                }
                AddTriangle(triangles, a, b, c, pointsGrid, normal); AddTriangle(triangles, a, c, d, pointsGrid, normal);
            }
            if (failingEdges is not null && failCell)
            {
                if (failU || !failV) failingEdges.Add(uEdge);
                if (failV || !failU) failingEdges.Add(vEdge);
            }

            bool TryGrid(int gu, int gv, out Point3D[] grid, out Vector3D[] gridNormals, out EdgeId alongU, out EdgeId alongV, out bool degenerate)
            {
                alongU = default; alongV = default; degenerate = false;
                var points = grid = new Point3D[(gu + 1) * (gv + 1)];
                gridNormals = new Vector3D[points.Length];
                int G(int u, int v) => v * (gu + 1) + u;
                for (var v = 0; v <= gv; v++) for (var u = 0; u <= gu; u++)
                {
                    grid[G(u, v)] = Evaluate((double)u / gu, (double)v / gv);
                    gridNormals[G(u, v)] = Normal((double)u / gu, (double)v / gv);
                    if (gridNormals[G(u, v)].Length < .5) { degenerate = true; return false; }
                }
                var sides = new[] {
                    Enumerable.Range(0,gu+1).Select(i=>G(i,0)).ToArray(),
                    Enumerable.Range(0,gv+1).Select(i=>G(gu,i)).ToArray(),
                    Enumerable.Range(0,gu+1).Select(i=>G(i,gv)).ToArray(),
                    Enumerable.Range(0,gv+1).Select(i=>G(0,i)).ToArray() };
                var used = new HashSet<EdgeId>();
                for (var k = 0; k < sides.Length; k++)
                {
                    var side = sides[k];
                    var matched = false;
                    foreach (var coedge in coedges.Where(c => !used.Contains(c.EdgeId)))
                    {
                        var edge = edges[coedge.EdgeId];
                        if (edge.Length != side.Length) continue;
                        var last = side.Length - 1;
                        var reverse = (grid[side[0]] - edge[^1]).Length < BoundaryTolerance;
                        if (side.Where((id, i) => (points[id] - edge[reverse ? last - i : i]).Length > BoundaryTolerance).Any()) continue;
                        for (var i = 0; i <= last; i++) grid[side[i]] = edge[reverse ? last - i : i];
                        used.Add(coedge.EdgeId); matched = true;
                        if (k == 0) alongU = coedge.EdgeId;
                        if (k == 1) alongV = coedge.EdgeId;
                        break;
                    }
                    if (!matched) return false;
                }
                return true;
            }
            patches.Add(new(face.Id, pointsGrid, normals, triangles));
        }
        result = new(patches, edges.Select(e => new DisplayEdgePolyline(e.Key, e.Value, false)).ToArray(), MeshPipeline: DisplayMeshPipeline.StructuredSpline);
        return true;
    }

    private static void AddTriangle(List<int> indices, int a, int b, int c, IReadOnlyList<Point3D> points, Vector3D normal)
    {
        if ((points[b] - points[a]).Cross(points[c] - points[a]).Dot(normal) < 0) (b, c) = (c, b);
        indices.Add(a); indices.Add(b); indices.Add(c);
    }
}
