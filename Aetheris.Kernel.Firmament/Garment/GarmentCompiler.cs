using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Aetheris.Cloth3D;

namespace Aetheris.Kernel.Firmament.Garment;

/// <summary>The flat pieces, cut and meshed. Positions are the pattern in metres; Coordinates are the same points
/// along warp and weft; Placed is where each piece is laid out around the body.</summary>
public sealed record GarmentCut(ImmutableArray<Vector2> Positions, ImmutableArray<Vector2> Coordinates,
    ImmutableArray<Vector3> Placed, ImmutableArray<int> Indices)
{
    public string ContentKey { get; } = Key(Positions, Coordinates, Placed, Indices);

    private static string Key(ImmutableArray<Vector2> positions, ImmutableArray<Vector2> coordinates,
        ImmutableArray<Vector3> placed, ImmutableArray<int> indices)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(MemoryMarshal.AsBytes(positions.AsSpan()));
        hash.AppendData(MemoryMarshal.AsBytes(coordinates.AsSpan()));
        hash.AppendData(MemoryMarshal.AsBytes(placed.AsSpan()));
        hash.AppendData(MemoryMarshal.AsBytes(indices.AsSpan()));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}

public sealed record CompiledGarment(GarmentSource Source, GarmentCut Cut, ImmutableArray<GarmentMeshPanel> Panels)
{
    /// <summary>Tapes and elastics, as edges of the cut panels.</summary>
    public ImmutableArray<ClothStay3D> Stays { get; init; } = [];
    /// <summary>Matching vertices on the two sides of every seam, in sewing order.</summary>
    public ImmutableArray<GarmentSeam> Seams { get; init; } = [];
}

public sealed record GarmentSeam(string Name, ImmutableArray<(int A, int B)> Pairs);

public sealed record GarmentCompilationResult(CompiledGarment? Garment, IReadOnlyList<GarmentDiagnostic> Diagnostics)
{
    public bool IsSuccess => Garment is not null && Diagnostics.Count == 0;
}

public static class GarmentCompiler
{
    public static GarmentCompilationResult Compile(string source, string sourceIdentity = "<memory>", GarmentFigureBinding? figureBinding = null)
    {
        var parsed = GarmentAuthoring.Parse(source, sourceIdentity, figureBinding);
        if (!parsed.IsSuccess)
        {
            return new(null, parsed.Diagnostics);
        }
        try
        {
            return new(Compile(parsed.Source!), []);
        }
        catch (GarmentAuthoringException exception)
        {
            return new(null, [new(exception.Code, exception.Message, sourceIdentity)]);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return new(null, [new("garment-cloth-invalid", exception.Message, sourceIdentity)]);
        }
    }

    internal static CompiledGarment Compile(GarmentSource source)
    {
        _ = GarmentPatternInspection.Inspect(source);
        var rest = new List<Vector2>();
        var initial = new List<Vector3>();
        var coordinates = new List<Vector2>();
        var indices = new List<int>();
        var panels = ImmutableArray.CreateBuilder<GarmentMeshPanel>();
        var seamSamples = GarmentSeamSampling.Plan(source);
        foreach (var panel in source.Panels)
        {
            var mesh = GarmentPanelMesher.Mesh(panel, source.MeshSize, seamSamples.GetValueOrDefault(panel.Identity));
            int offset = rest.Count;
            float minimumY = mesh.Points.Min(point => point.Y);
            float maximumY = mesh.Points.Max(point => point.Y);
            var edges = mesh.Edges.ToDictionary(entry => entry.Key,
                entry => entry.Value.Select(vertex => vertex + offset).ToImmutableArray(), StringComparer.Ordinal);
            panels.Add(new(panel.Name, panel.Identity, offset, mesh.Points.Count, indices.Count, mesh.Indices.Count, edges));
            foreach (Vector2 point in mesh.Points)
            {
                rest.Add(point);
                Vector3 placed = panel.Origin + panel.U * point.X + panel.V * point.Y;
                if (panel.WrapRadius is { } radius)
                {
                    float fraction = (point.Y - minimumY) / (maximumY - minimumY);
                    float arrangedRadius = radius + ((panel.WrapTopRadius ?? radius) - radius) * fraction;
                    float offsetAngle = panel.WrapAngle + (panel.WrapTopAngle - panel.WrapAngle) * fraction;
                    float angle = point.X / arrangedRadius + offsetAngle;
                    Vector3 topOrigin = panel.WrapTopOrigin ?? (panel.Origin + panel.V * (maximumY - minimumY));
                    Vector3 center = Vector3.Lerp(panel.Origin, topOrigin, fraction);
                    Vector3 outward = -Vector3.Cross(panel.U, panel.V);
                    placed = center + panel.U * (arrangedRadius * MathF.Sin(angle))
                        + outward * (arrangedRadius * MathF.Cos(angle)) + panel.V * minimumY;
                }
                initial.Add(placed);
                Vector2 across = new(panel.Grain.Y, -panel.Grain.X);
                coordinates.Add(new(Vector2.Dot(point, panel.Grain), Vector2.Dot(point, across)));
            }
            indices.AddRange(mesh.Indices.Select(index => index + offset));
        }
        var compiledPanels = panels.ToImmutable();
        var usedEdges = new HashSet<string>(StringComparer.Ordinal);
        var seams = ImmutableArray.CreateBuilder<GarmentSeam>();
        foreach (var seam in source.Stitches)
        {
            var a = Boundary(seam.A);
            var b = Boundary(seam.B);
            if (a.SequenceEqual(b))
            {
                GarmentAuthoring.Fail("garment-stitch-self", seam.Name + " cannot stitch an edge to itself.");
            }
            if (a.Length != b.Length)
            {
                GarmentAuthoring.Fail("garment-seam-mesh", seam.Name + " got " + a.Length + " and " + b.Length + " vertices on its two sides.");
            }
            seams.Add(new(seam.Name, a.Select((vertex, i) => (vertex, b[seam.Reversed ? b.Length - 1 - i : i]))
                .Where(pair => pair.Item1 != pair.Item2).ToImmutableArray()));
        }
        var stays = ImmutableArray.CreateBuilder<ClothStay3D>();
        foreach (var stay in source.Stays)
        {
            foreach (string reference in stay.Edges)
            {
                var boundary = Boundary(reference, false);
                for (int i = 1; i < boundary.Length; i++)
                {
                    stays.Add(new(boundary[i - 1], boundary[i],
                        Vector2.Distance(rest[boundary[i - 1]], rest[boundary[i]]) * stay.Length, stay.Stiffness));
                }
            }
        }
        return new(source, new(rest.ToImmutableArray(), coordinates.ToImmutableArray(), initial.ToImmutableArray(), indices.ToImmutableArray()), compiledPanels)
        {
            Seams = seams.ToImmutable(),
            Stays = stays.ToImmutable(),
        };

        ImmutableArray<int> Boundary(string reference, bool seam = true)
        {
            int separator = reference.IndexOf(".edges.", StringComparison.Ordinal);
            if (separator < 1)
            {
                GarmentAuthoring.Fail(seam ? "garment-stitch-reference" : "garment-stay-reference", "Use panel.edges.namedSpan: " + reference);
            }
            string panelName = reference[..separator];
            string edgeName = reference[(separator + 7)..];
            var panel = compiledPanels.SingleOrDefault(panel => panel.Name == panelName || panel.Identity == panelName);
            if (panel is null || !panel.Edges.ContainsKey(edgeName))
            {
                GarmentAuthoring.Fail(seam ? "garment-stitch-edge-unknown" : "garment-stay-edge-unknown", reference);
            }
            string canonical = panel!.Identity + ".edges." + edgeName;
            if (seam && !usedEdges.Add(canonical))
            {
                GarmentAuthoring.Fail("garment-stitch-edge-reused", canonical + " already has a seam.");
            }
            return panel.Edges[edgeName];
        }
    }
}
