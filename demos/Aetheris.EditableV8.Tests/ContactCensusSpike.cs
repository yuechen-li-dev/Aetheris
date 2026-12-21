using System.Text.RegularExpressions;
using System.Diagnostics;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.EditableV8.Tests;

/// <summary>
/// SPIKE, not product (docs/development/proposals/fea-named-regions-and-assembly-analysis.md, spike 2).
/// Finds every pair of occurrence faces that touch or nearly touch in a compiled assembly. Plane and cylinder
/// pairs are classified analytically (coplanar with opposed normals; coaxial with opposed normals); their
/// overlap area is estimated by projecting the sample face's tessellation onto the other face's exact surface
/// and keeping samples that land on its patch. Other surface pairs are counted, not analysed.
/// </summary>
internal static class ContactCensusSpike
{
    internal sealed record Contact(string A, string B, string Kind, double GapMm, double AreaMm2);

    internal sealed record Census(IReadOnlyList<Contact> Contacts, int OccurrencePairsTested, int FacePairsNotAnalysed, IReadOnlyDictionary<string, int> NotAnalysedKinds, TimeSpan Elapsed);

    private sealed record Patch(BrepBody Body, int Face, SurfaceGeometry Surface, List<(Point3D Point, Vector3D Normal, double Area)> Samples,
        List<(Point3D A, Point3D B, Point3D C)> Triangles, (Point3D Min, Point3D Max) Bounds);

    internal static Census Run(AssemblyM1CompilationResult compiled, double nearMm = 0.5)
    {
        var clock = Stopwatch.StartNew();
        var paths = compiled.Ir!.Instances.ToDictionary(i => i.StableId, i => i.Path.ToString(), StringComparer.Ordinal);
        var bodies = compiled.Geometry!.InstanceBodies.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
        var patches = bodies.Select(p => Patches(p.Value)).ToArray();
        var boxes = patches.Select(list => Union(list.Select(x => x.Bounds))).ToArray();
        var contacts = new List<Contact>(); var tested = 0; var skipped = 0; var kinds = new Dictionary<string, int>();
        for (var i = 0; i < bodies.Length; i++)
            for (var j = i + 1; j < bodies.Length; j++)
            {
                if (!Overlap(boxes[i], boxes[j], nearMm)) continue;
                tested++;
                var found = new Dictionary<string, (double Gap, double Area)>();
                foreach (var a in patches[i])
                    foreach (var b in patches[j])
                    {
                        if (!Overlap(a.Bounds, b.Bounds, nearMm)) continue;
                        var classified = Classify(a, b, nearMm);
                        if (classified is null)
                        {
                            if (a.Surface.Kind is not (SurfaceGeometryKind.Plane or SurfaceGeometryKind.Cylinder) || b.Surface.Kind is not (SurfaceGeometryKind.Plane or SurfaceGeometryKind.Cylinder))
                            {
                                skipped++;
                                var key2 = string.Join("-", new[] { a.Surface.Kind.ToString(), b.Surface.Kind.ToString() }.Order());
                                kinds[key2] = kinds.GetValueOrDefault(key2) + 1;
                            }
                            continue;
                        }
                        var (kind, gap) = classified.Value;
                        var area = a.Samples.Sum(x => x.Area) <= b.Samples.Sum(x => x.Area) ? OverlapArea(a, b, nearMm) : OverlapArea(b, a, nearMm);
                        if (area <= 0) continue;
                        var key = kind + (gap <= 1e-6 ? "" : " (gap)");
                        var previous = found.GetValueOrDefault(key);
                        found[key] = (double.Max(previous.Gap, gap), previous.Area + area);
                    }
                foreach (var (kind, (gap, area)) in found)
                    contacts.Add(new(paths[bodies[i].Key], paths[bodies[j].Key], kind, gap, area));
            }
        return new(contacts, tested, skipped, kinds, clock.Elapsed);
    }

    private static (string Kind, double Gap)? Classify(Patch a, Patch b, double near)
    {
        if (a.Surface.Plane is { } pa && b.Surface.Plane is { } pb)
        {
            var na = pa.Normal.ToVector(); var nb = pb.Normal.ToVector();
            if (na.Cross(nb).Length > 1e-7) return null;
            var gap = double.Abs((pb.Origin - pa.Origin).Dot(na));
            if (gap > near || !Opposed(a, b)) return null;
            return ("planar", gap);
        }
        if (a.Surface.Cylinder is { } ca && b.Surface.Cylinder is { } cb)
        {
            var axis = ca.Axis.ToVector();
            if (axis.Cross(cb.Axis.ToVector()).Length > 1e-7) return null;
            var offset = cb.Origin - ca.Origin; var offAxis = (offset - axis * offset.Dot(axis)).Length;
            if (offAxis > 1e-6) return null;
            var gap = double.Abs(ca.Radius - cb.Radius);
            if (gap > near || !Opposed(a, b)) return null;
            return ("cylindrical", gap);
        }
        return null;
    }

    /// <summary>Material on opposite sides: the outward normals at nearby samples oppose.</summary>
    private static bool Opposed(Patch a, Patch b)
    {
        var sa = a.Samples[a.Samples.Count / 2];
        var sb = b.Samples.MinBy(s => (s.Point - sa.Point).Length);
        return sa.Normal.Dot(sb.Normal) < -0.5;
    }

    private static double OverlapArea(Patch a, Patch b, double near)
    {
        var area = 0d;
        foreach (var (point, _, weight) in a.Samples)
        {
            var projected = Project(b.Surface, point);
            if ((projected - point).Length > near + 1e-9) continue;
            if (b.Triangles.Any(t => OnTriangle(projected, t, 0.06))) area += weight;
        }
        return area;
    }

    private static Point3D Project(SurfaceGeometry surface, Point3D point)
    {
        if (surface.Plane is { } plane) { var n = plane.Normal.ToVector(); return point - n * (point - plane.Origin).Dot(n); }
        if (surface.Cylinder is not { } c) return point;   // other kinds are counted, not analysed
        var axis = c.Axis.ToVector(); var d = point - c.Origin;
        var radial = d - axis * d.Dot(axis);
        return c.Origin + axis * d.Dot(axis) + radial / radial.Length * c.Radius;
    }

    private static bool OnTriangle(Point3D p, (Point3D A, Point3D B, Point3D C) t, double tolerance)
    {
        var ab = t.B - t.A; var ac = t.C - t.A; var n = ab.Cross(ac); var area2 = n.Length;
        if (area2 <= 1e-18) return false;
        n /= area2;
        var height = (p - t.A).Dot(n);
        if (double.Abs(height) > tolerance) return false;
        var q = p - n * height; var ap = q - t.A;
        double d00 = ab.Dot(ab), d01 = ab.Dot(ac), d11 = ac.Dot(ac), d20 = ap.Dot(ab), d21 = ap.Dot(ac);
        var denominator = d00 * d11 - d01 * d01;
        var v = (d11 * d20 - d01 * d21) / denominator; var w = (d00 * d21 - d01 * d20) / denominator;
        const double slack = 1e-6;
        return v >= -slack && w >= -slack && v + w <= 1 + slack;
    }

    private static List<Patch> Patches(BrepBody body)
    {
        var options = new DisplayTessellationOptions(double.Pi / 32, .05, 6, 128);
        var mesh = BrepDisplayTessellator.TessellateSurfaceMeshIr(body, options);
        if (!mesh.IsSuccess) mesh = BrepDisplayTessellator.TessellateBounded(body, options);
        var result = new List<Patch>();
        if (!mesh.IsSuccess) return result;
        foreach (var patch in mesh.Value.FacePatches)
        {
            if (!body.TryGetFaceSurfaceGeometry(patch.FaceId, out var surface) || surface is null) continue;
            var pending = new List<(Point3D A, Point3D B, Point3D C, Vector3D N)>();
            var samples = new List<(Point3D, Vector3D, double)>(); var triangles = new List<(Point3D, Point3D, Point3D)>();
            var min = new Point3D(double.MaxValue, double.MaxValue, double.MaxValue); var max = new Point3D(double.MinValue, double.MinValue, double.MinValue);
            for (var k = 0; k < patch.TriangleIndices.Count; k += 3)
            {
                int ia = patch.TriangleIndices[k], ib = patch.TriangleIndices[k + 1], ic = patch.TriangleIndices[k + 2];
                Point3D a = patch.Positions[ia], b = patch.Positions[ib], c = patch.Positions[ic];
                triangles.Add((a, b, c));
                var normal = patch.Normals[ia] + patch.Normals[ib] + patch.Normals[ic];
                pending.Add((a, b, c, normal / normal.Length));
                foreach (var p in new[] { a, b, c })
                {
                    min = new(double.Min(min.X, p.X), double.Min(min.Y, p.Y), double.Min(min.Z, p.Z));
                    max = new(double.Max(max.X, p.X), double.Max(max.Y, p.Y), double.Max(max.Z, p.Z));
                }
            }
            // Samples: centroids of facets refined until every edge is under sqrt(patch area)/24, so the overlap of a
            // small face against a large one is not quantised by the large face's few big facets.
            var patchArea = pending.Sum(t => (t.B - t.A).Cross(t.C - t.A).Length / 2);
            var h = double.Max(0.05, Math.Sqrt(patchArea) / 24);
            foreach (var t in pending) Refine(t.A, t.B, t.C, t.N, h, surface, samples, 0);
            if (samples.Count > 0) result.Add(new(body, patch.FaceId.Value, surface, samples, triangles, (min, max)));
        }
        return result;
    }

    private static void Refine(Point3D a, Point3D b, Point3D c, Vector3D n, double h, SurfaceGeometry surface, List<(Point3D, Vector3D, double)> samples, int depth)
    {
        if (depth >= 10 || double.Max((b - a).Length, double.Max((c - b).Length, (a - c).Length)) <= h)
        {
            var centroid = new Point3D((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3, (a.Z + b.Z + c.Z) / 3);
            samples.Add((Project(surface, centroid), n, (b - a).Cross(c - a).Length / 2));
            return;
        }
        Point3D ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
        Refine(a, ab, ca, n, h, surface, samples, depth + 1); Refine(ab, b, bc, n, h, surface, samples, depth + 1);
        Refine(ca, bc, c, n, h, surface, samples, depth + 1); Refine(ab, bc, ca, n, h, surface, samples, depth + 1);
    }

    private static Point3D Mid(Point3D a, Point3D b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2, (a.Z + b.Z) / 2);

    private static (Point3D Min, Point3D Max) Union(IEnumerable<(Point3D Min, Point3D Max)> boxes)
    {
        var min = new Point3D(double.MaxValue, double.MaxValue, double.MaxValue); var max = new Point3D(double.MinValue, double.MinValue, double.MinValue);
        foreach (var (lo, hi) in boxes)
        {
            min = new(double.Min(min.X, lo.X), double.Min(min.Y, lo.Y), double.Min(min.Z, lo.Z));
            max = new(double.Max(max.X, hi.X), double.Max(max.Y, hi.Y), double.Max(max.Z, hi.Z));
        }
        return (min, max);
    }

    private static bool Overlap((Point3D Min, Point3D Max) a, (Point3D Min, Point3D Max) b, double near) =>
        a.Min.X <= b.Max.X + near && b.Min.X <= a.Max.X + near && a.Min.Y <= b.Max.Y + near && b.Min.Y <= a.Max.Y + near
        && a.Min.Z <= b.Max.Z + near && b.Min.Z <= a.Max.Z + near;
}

/// <summary>
/// Spike 2 of docs/development/proposals/fea-named-regions-and-assembly-analysis.md: how many contacts does a real
/// assembly have, and how many of them already coincide with a declared Mate, joint or placement? Results are written
/// to the test output and recorded in docs/development/reports/2026-12/fea-contact-spikes.md; the assertions pin the
/// facts the report relies on.
/// </summary>
public sealed class ContactCensusSpikeTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Trait("Category", "Slow")]
    [Fact]
    public void V8Census_FindsEveryAnalyticContactAndShowsWhichAreUndeclared()
    {
        var result = new AssemblyM1Pipeline().CompileProject(new EngineAuthor(new()).Engine(8).Snapshot);
        Assert.True(result.IsSuccess);
        var census = ContactCensusSpike.Run(result);
        var touching = census.Contacts.Where(c => c.GapMm <= 1e-6).ToArray();
        var clearance = census.Contacts.Where(c => c.GapMm > 1e-6).ToArray();

        // Repetition: strip the Pattern entry key and numeric suffixes so contacts collapse into families.
        static string Family(string path) => Regex.Replace(Regex.Replace(path, @"\.C\d+\.", ".Cn."), @"(?<=[A-Za-z])\d+", "#");
        var paths = result.Ir!.Instances.ToDictionary(x => x.StableId, x => x.Path.ToString(), StringComparer.Ordinal);
        var occurrencePaths = paths.Values.OrderByDescending(x => x.Length).ToArray();
        string Owner(string path) => occurrencePaths.FirstOrDefault(o => path == o || path.StartsWith(o + ".", StringComparison.Ordinal)) ?? path;
        var related = new HashSet<(string, string)>();
        void Relate(string a, string b) { related.Add((a, b)); related.Add((b, a)); }
        foreach (var mate in result.Ir.Mates)
            foreach (var x in mate.Roles) foreach (var y in mate.Roles) if (x != y) Relate(Owner(x.ParticipantPath.ToString()), Owner(y.ParticipantPath.ToString()));
        foreach (var j in (result.Ir.Joints ?? []).Concat(result.Ir.FrameDependencies))
            if (paths.TryGetValue(j.ParentOccurrenceId, out var pa) && paths.TryGetValue(j.ChildOccurrenceId, out var ch)) Relate(pa, ch);
        var undeclared = census.Contacts.Where(c => !related.Contains((c.A, c.B))).ToArray();
        var families = undeclared.GroupBy(c => (Family(c.A), Family(c.B), c.Kind)).OrderByDescending(g => g.Count()).ToArray();

        output.WriteLine($"{result.Ir.Instances.Count} occurrences, {census.OccurrencePairsTested} box-overlapping pairs, {census.Elapsed.TotalSeconds:F1} s");
        output.WriteLine($"touching: {touching.Length} (planar {touching.Count(c => c.Kind == "planar")}), clearance <= 0.5 mm: {clearance.Length}");
        output.WriteLine($"with a declared relation: {census.Contacts.Count - undeclared.Length} of {census.Contacts.Count}; undeclared families: {families.Length}");
        output.WriteLine("not analysed: " + string.Join(", ", census.NotAnalysedKinds.Select(k => $"{k.Key} {k.Value}")));
        foreach (var g in families) output.WriteLine($"  {g.Count(),2} x {g.Key.Item1} | {g.Key.Item2} : {g.Key.Kind}");
        foreach (var g in census.Contacts.GroupBy(c => (Family(c.A), Family(c.B), c.Kind)).OrderBy(g => g.Key.Item1))
            output.WriteLine($"  all {g.Count(),2} x {g.Key.Item1} | {g.Key.Item2} : {g.Key.Kind}, gap {g.Max(c => c.GapMm):G3} mm, area {g.Average(c => c.AreaMm2):F1} mm2");

        // Area is the tessellation's: the chord deficit of a 44 mm disc and a 50 mm disc, both under 0.2 %.
        var pin = census.Contacts.Single(c => c.A.EndsWith("Crankshaft.CrankWeb1A") && c.B.EndsWith("Crankshaft.Crankpin1"));
        Assert.Equal(double.Pi * 22 * 22, pin.AreaMm2, double.Pi * 22 * 22 * 2e-3);
        var journal = census.Contacts.Single(c => c.A.EndsWith("Crankshaft.CrankWeb1A") && c.B.EndsWith("Crankshaft.MainJournal1"));
        Assert.Equal(double.Pi * 25 * 25, journal.AreaMm2, double.Pi * 25 * 25 * 2e-3);
        // Every cylindrical pair in the V8 is a modelled clearance fit; none touches exactly.
        Assert.DoesNotContain(touching, c => c.Kind == "cylindrical");
        Assert.All(clearance, c => Assert.InRange(c.GapMm, 0.19, 0.41));
        // Two valves are off their seats at the compiled configuration: a seat checked there would fail for them.
        Assert.Equal(14, touching.Count(c => c.B.EndsWith("Valve") && c.A.EndsWith("Cylinder.Head") || c.A.EndsWith("Valve") && c.B.EndsWith("Cylinder.Head")));
        // The finding the proposal needs: most contacts are not where the kinematic relations are.
        Assert.True(undeclared.Length > census.Contacts.Count / 2);
    }
}
