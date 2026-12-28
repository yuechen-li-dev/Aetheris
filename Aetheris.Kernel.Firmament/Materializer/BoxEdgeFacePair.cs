namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>A Box edge named by two signed, perpendicular stock faces.</summary>
internal sealed record BoxEdgeFacePair(string First, string Second)
{
    private static readonly string[] Faces = ["+X", "-X", "+Y", "-Y", "+Z", "-Z"];
    public string Selector => $"SharedEdge({First},{Second})";
    public string Target => TargetFor(Second);

    public static BoxEdgeFacePair? Parse(string face, string target)
    {
        var second = Faces.FirstOrDefault(candidate => TargetFor(candidate) == target);
        return second is not null && Faces.Contains(face) && face[1] != second[1]
            ? new(face, second) : null;
    }

    public static BoxEdgeFacePair? FromFaces(string one, string two)
    {
        if (!Faces.Contains(one) || !Faces.Contains(two) || one[1] == two[1]) return null;
        return one[1] < two[1] ? new(one, two) : new(two, one);
    }

    public static BoxEdgeFacePair? FromSelector(string? selector)
    {
        if (selector is null || !selector.StartsWith("SharedEdge(", StringComparison.Ordinal) || !selector.EndsWith(')')) return null;
        var faces = selector["SharedEdge(".Length..^1].Split(',');
        return faces.Length == 2 ? FromFaces(faces[0], faces[1]) : null;
    }

    private static string TargetFor(string face) => "SharedEdge" + (face[0] == '+' ? "Plus" : "Minus") + face[1];
}
