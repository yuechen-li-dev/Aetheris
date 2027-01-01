using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using static Aetheris.Kernel.Firmament.Drawing.FirmamentDrawingCompiler;

namespace Aetheris.Kernel.Firmament.Drawing;

/// <summary>
/// What each face of a part is called, in words that need no picture: <c>H3.2</c>, <c>SLOT1</c>, <c>FLAT Z 78.108</c>,
/// <c>R6.35 AT (12, 4, 0)</c>. Drawings, manufacturing checks and revision compares use the same names and the same zero,
/// so a finding in one can be looked up in another.
/// </summary>
public sealed class PartFeatureNames
{
    private readonly BrepBody body;
    private readonly SheetZero[] zeros;
    private readonly ILookup<FaceId, SheetHole> holeOf;
    private readonly Dictionary<FaceId, SurveyedPlane> planes;
    private readonly Dictionary<FaceId, SurveyedRound> rounds;
    private readonly Dictionary<FaceId, string> named = [];
    private readonly Dictionary<FaceId, Point3D> inside;

    public BrepFeatureSurvey Survey { get; }
    public IReadOnlyList<(string Tag, string Type, SurveyedHole Hole)> Holes { get; }
    /// <summary>Where each axis is measured from: a datum of the file, or the part's lowest face.</summary>
    public IReadOnlyList<(double Station, string From)> Zero => zeros.Select(z => (z.Station, z.From)).ToArray();

    public static PartFeatureNames? Read(BrepBody body, IReadOnlyList<Step242SemanticPmiInspectionItem>? pmi = null)
    {
        if (BrepFeatureSurvey.Read(body) is not { } survey) return null;
        var faceMap = FaceMap(body);
        return new(body, survey, NumberHoles(survey, pmi ?? [], faceMap), Zeros(survey, pmi ?? [], faceMap));
    }

    /// <summary>The face each STEP entity became.</summary>
    public static IReadOnlyDictionary<int, FaceId> FaceMap(BrepBody body) =>
        body.FaceOrientationReport?.Faces.Where(f => f.SourceEvidence.SourceEntityId.HasValue).ToDictionary(f => f.SourceEvidence.SourceEntityId!.Value, f => f.FaceId) ?? [];

    internal PartFeatureNames(BrepBody body, BrepFeatureSurvey survey, IReadOnlyList<SheetHole> holes, SheetZero[] zeros)
    {
        this.body = body; this.zeros = zeros; Survey = survey;
        Holes = holes.Select(h => (h.Tag, h.Type.Name, h.Hole)).ToArray();
        holeOf = holes.SelectMany(h => h.Hole.Faces.Select(f => (f, h))).ToLookup(x => x.f, x => x.h);
        planes = survey.Planes.ToDictionary(p => p.Face); rounds = survey.Rounds.ToDictionary(r => r.Face);
        foreach (var (slot, i) in survey.Slots.Select((s, i) => (s, i))) foreach (var face in slot.Faces) named[face] = $"SLOT{i + 1}";
        foreach (var (boss, i) in survey.Bosses.Select((b, i) => (b, i))) named[boss.Face] = $"BOSS{i + 1}";
        inside = survey.Patches.GroupBy(p => p.FaceId).ToDictionary(g => g.Key, g => { var p = g.First(); return p.Positions[p.TriangleIndices[0]]; });
    }

    /// <summary>A point as the drawings write it, from the part's zero.</summary>
    public string Place(Point3D p, int decimals = 1) => $"({string.Join(", ", Enumerable.Range(0, 3).Select(a => Model(Math.Round(Read(p, a), decimals))))})";

    /// <summary>One coordinate from the part's zero.</summary>
    public double Read(Point3D p, int axis) => zeros[axis].Read(Axis(p, axis));

    public string Of(FaceId face)
    {
        if (holeOf[face].FirstOrDefault() is { } hole) return hole.Tag;
        if (named.TryGetValue(face, out var name)) return name;
        if (planes.TryGetValue(face, out var plane))
            return Square(plane.Normal) is var axis and >= 0 ? $"FLAT {"XYZ"[axis]} {Model(zeros[axis].Read(plane.Offset * Axis(plane.Normal, axis)))}" : $"SLOPED FLAT AT {Place(plane.Inside)}";
        if (rounds.TryGetValue(face, out var round)) return $"R{Model(round.Radius)} AT {Place(round.Center)}";
        var kind = body.TryGetFaceSurfaceGeometry(face, out var surface) ? surface!.Kind.ToString().ToUpperInvariant() : "FACE";
        return $"{(kind.Contains("SPLINE", StringComparison.Ordinal) ? "CURVED" : kind)} FACE AT {(inside.TryGetValue(face, out var at) ? Place(at) : "?")}";
    }

    /// <summary>Several faces at once: a whole hole type by its name, the rest one by one, four at most.</summary>
    public string Of(IReadOnlyList<FaceId> faces, int most = 4)
    {
        var names = new List<string>();
        foreach (var group in faces.SelectMany(f => holeOf[f]).Distinct().GroupBy(h => h.Type.Name))
            names.Add(group.Count() == group.First().Type.Count ? group.Count() == 1 ? group.Key : $"{group.Key} (ALL {group.Count()})" : string.Join(", ", group.Select(h => h.Tag)));
        names.AddRange(faces.Where(f => !holeOf[f].Any()).Select(Of).Distinct());
        return string.Join(", ", names.Take(most)) + (names.Count > most ? $" AND {names.Count - most} MORE" : "");
    }
}
