namespace Aetheris.Cloth3D;

/// <summary>A woven or knitted sheet in SI units. Stretch is resisted separately along warp and weft,
/// shear is the angle between them, and compression is almost free because real cloth buckles
/// at a scale far below any simulation triangle.</summary>
public sealed record ClothFabric3D
{
    public string Name { get; init; } = "Cotton";
    /// <summary>Kilograms per square metre.</summary>
    public float ArealDensity { get; init; } = .15f;
    /// <summary>Metres. The distance kept between two layers of this cloth.</summary>
    public float Thickness { get; init; } = .002f;
    /// <summary>Newtons per metre of width at full strain.</summary>
    public float WarpStiffness { get; init; } = 800;
    public float WeftStiffness { get; init; } = 800;
    public float ShearStiffness { get; init; } = 25;
    /// <summary>Newton metres.</summary>
    public float BendStiffness { get; init; } = 5e-6f;
    /// <summary>Share of the stretch stiffness that remains in compression.</summary>
    public float CompressionShare { get; init; } = .02f;
    public float Friction { get; init; } = .35f;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || !Positive(ArealDensity) || !Positive(Thickness) || !Positive(WarpStiffness)
            || !Positive(WeftStiffness) || !Positive(ShearStiffness) || !Positive(BendStiffness)
            || !Positive(CompressionShare) || CompressionShare > 1 || !float.IsFinite(Friction) || Friction is < 0 or > 2)
        {
            throw new ArgumentException("Cloth fabric needs positive finite properties, a compression share up to 1 and friction from 0 to 2.");
        }

        static bool Positive(float value) => float.IsFinite(value) && value > 0;
    }
}
