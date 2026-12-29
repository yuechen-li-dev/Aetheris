using Aetheris.Cloth3D;

namespace Aetheris.Kernel.Firmament.Garment;

/// <summary>Named fabrics. Weights and bending stiffness are typical textbook values for each cloth,
/// not measurements of one bolt; stretch and shear are chosen to behave right at garment scale.</summary>
public static class GarmentFabrics
{
    private static readonly ClothFabric3D[] All =
    [
        new() { Name = "Cotton", ArealDensity = .12f, BendStiffness = 5e-6f, ShearStiffness = 25 },
        new() { Name = "Linen", ArealDensity = .18f, BendStiffness = 1.2e-5f, ShearStiffness = 30 },
        new() { Name = "Denim", ArealDensity = .40f, BendStiffness = 5e-5f, ShearStiffness = 80, WarpStiffness = 2000, WeftStiffness = 1500 },
        new() { Name = "Wool", ArealDensity = .25f, BendStiffness = 1.5e-5f, ShearStiffness = 30, WarpStiffness = 600, WeftStiffness = 500 },
        new() { Name = "Silk", ArealDensity = .06f, BendStiffness = 2e-6f, ShearStiffness = 10, WarpStiffness = 500, WeftStiffness = 500, Friction = .2f },
        new() { Name = "Jersey", ArealDensity = .18f, BendStiffness = 3e-6f, ShearStiffness = 40, WarpStiffness = 150, WeftStiffness = 90, Friction = .4f },
    ];

    public static IEnumerable<string> Names => All.Select(fabric => fabric.Name);

    public static bool TryGet(string name, out ClothFabric3D? fabric)
    {
        fabric = All.FirstOrDefault(candidate => candidate.Name == name);
        return fabric is not null;
    }
}
