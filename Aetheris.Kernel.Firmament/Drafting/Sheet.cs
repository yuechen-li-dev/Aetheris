namespace Aetheris.Kernel.Firmament.Drafting;

/// <summary>What the drawing holds, in drawing units, with nothing interpreted. A DXF file or the AutoCAD add-in fills this in.</summary>
public readonly record struct P2(double X, double Y)
{
    public static P2 operator +(P2 a, P2 b) => new(a.X + b.X, a.Y + b.Y);
    public static P2 operator -(P2 a, P2 b) => new(a.X - b.X, a.Y - b.Y);
    public static P2 operator *(P2 a, double k) => new(a.X * k, a.Y * k);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public static double Dot(P2 a, P2 b) => a.X * b.X + a.Y * b.Y;
    public static double Cross(P2 a, P2 b) => a.X * b.Y - a.Y * b.X;
}

/// <summary>A line, or an arc when the bulge is not zero (the tangent of a quarter of its angle, positive counter-clockwise).</summary>
public sealed record Stroke(string Id, P2 From, P2 To, double Bulge = 0);

public sealed record Ring(string Id, P2 Center, double Radius);

public enum SizeKind { Linear, Diameter, Radius }

/// <summary>A dimension. A linear one runs from one extension line origin to the other along <paramref name="Angle"/>.
/// A diameter or radius runs from the centre to a point on the curve. The size is measured from these points, never read off the text.</summary>
/// <param name="Text">The typed text override; empty or <c>&lt;&gt;</c> shows the measured size.</param>
/// <param name="Plus">Upper deviation in drawing units; null when the dimension shows no tolerance.</param>
/// <param name="Minus">Lower deviation in drawing units, positive below the nominal.</param>
/// <param name="Factor">The dimension's linear scale factor (DIMLFAC).</param>
/// <param name="Basic">Drawn in a box: theoretically exact.</param>
public sealed record Size(string Id, SizeKind Kind, P2 From, P2 To, double Angle = 0, string Text = "",
    double? Plus = null, double? Minus = null, double Factor = 1, bool Basic = false);

/// <summary>A tolerance frame, and the point its leader touches.</summary>
public sealed record Frame(string Id, string Text, P2? At);

/// <param name="Noted">What the reader of the file already found: objects it could not read, or passed over.</param>
public sealed record Sheet(IReadOnlyList<Stroke> Strokes, IReadOnlyList<Ring> Rings, IReadOnlyList<Size> Sizes,
    IReadOnlyList<Frame> Frames, double MillimetresPerUnit = 1, IReadOnlyList<Finding>? Noted = null);

/// <summary>What the drawing cannot say by itself.</summary>
/// <param name="GeneralTolerance">ISO 2768-1 class for sizes without their own tolerance: f, m, c or v.</param>
/// <param name="BackDatum">The datum letter of the back face, which a plan view cannot show.</param>
public sealed record PartRequest(string Name, double Thickness, char? GeneralTolerance = null, char? BackDatum = null);

public enum FindingKind
{
    /// <summary>The part is not built until this is fixed.</summary>
    Refused,
    /// <summary>The part is built, and this requirement is not in it.</summary>
    LeftOut,
    /// <summary>The part is built from the drawn position because no dimension states it.</summary>
    NotDimensioned,
}

public sealed record Finding(FindingKind Kind, string Message, params string[] Ids);

/// <param name="Source">The Firmament part, or null when something was refused.</param>
/// <param name="Origin">The part's origin on the drawing, in drawing units.</param>
public sealed record Draft(string? Source, P2 Origin, double MillimetresPerUnit, IReadOnlyList<Finding> Findings)
{
    public bool Refused => Source is null;
}
