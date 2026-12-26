using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

/// <summary>The displacement field of a solid lattice cell.</summary>
public enum SolidCellOrder
{
    /// <summary>Eight corner nodes and nine condensed bending modes. Stress is nearly constant in a cell.</summary>
    Linear = 1,
    /// <summary>Twenty nodes: corners and edge midpoints. Displacement is a full quadratic, so stress varies linearly in a cell.</summary>
    Quadratic = 2,
}

/// <summary>
/// Shape functions of a rectangular cell over natural coordinates in [-1, 1]. Nodes sit on a lattice <see cref="Order"/>
/// times as fine as the cells. On a rectangular cell the twenty-node functions contain every quadratic, and the trace of
/// a cell on part of its own face is a trace of the smaller cell there, so a refined neighbour can follow it exactly.
/// </summary>
internal sealed class CellBasis
{
    public static readonly CellBasis Linear = new(1), Quadratic = new(2);
    public static CellBasis Of(SolidCellOrder order) => order == SolidCellOrder.Quadratic ? Quadratic : Linear;

    private readonly (double X, double Y, double Z)[] natural;

    private CellBasis(int order)
    {
        Order = order;
        var offsets = new List<(int X, int Y, int Z)>();
        // Corners first, in the order the linear cell has always used.
        foreach (var (x, y, z) in new[] { (0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0), (0, 0, 1), (1, 0, 1), (1, 1, 1), (0, 1, 1) })
            offsets.Add((x * order, y * order, z * order));
        if (order == 2)
            for (int z = 0; z <= 2; z++) for (int y = 0; y <= 2; y++) for (int x = 0; x <= 2; x++)
                if (x % 2 + y % 2 + z % 2 == 1) offsets.Add((x, y, z));
        Offsets = offsets.ToArray();
        Count = offsets.Count;
        natural = Offsets.Select(o => (2d * o.X / order - 1, 2d * o.Y / order - 1, 2d * o.Z / order - 1)).ToArray();
        // The mean of N^2 over a full cell, by a rule that is exact for it.
        var mass = new double[Count];
        foreach (var (z, wz) in Gauss(4)) foreach (var (y, wy) in Gauss(4)) foreach (var (x, wx) in Gauss(4))
        {
            var shape = Shape(x, y, z);
            for (int n = 0; n < Count; n++) mass[n] += shape[n] * shape[n] * wx * wy * wz / 8;
        }
        MeanSquare = mass;
    }

    public int Order { get; }
    /// <summary>Node positions in the cell, in steps of the node lattice.</summary>
    public IReadOnlyList<(int X, int Y, int Z)> Offsets { get; }
    public int Count { get; }
    public int DegreesOfFreedom => 3 * Count;
    /// <summary>Mean of each shape function squared over a full cell.</summary>
    public IReadOnlyList<double> MeanSquare { get; }
    /// <summary>Gauss points per axis that integrate a full cell's stiffness exactly.</summary>
    public int FullCellPoints => Order + 1;
    /// <summary>Points per axis of the fitted rule of a cut cell, enough for every product of two gradients.</summary>
    public int CutCellPoints => 2 * Order + 1;
    /// <summary>Unknowns added when a leaf splits into eight, before its neighbours share them.</summary>
    public int DegreesOfFreedomPerSplit => Order == 1 ? 3 * 19 : 3 * 61;

    /// <summary>The node at an offset within the cell, or -1 where the cell has none.</summary>
    public int IndexOf(int x, int y, int z)
    {
        for (int n = 0; n < Offsets.Count; n++) if (Offsets[n] == (x, y, z)) return n;
        return -1;
    }

    public double[] Shape(double xi, double eta, double zeta)
    {
        var values = new double[Count];
        for (int n = 0; n < values.Length; n++)
        {
            var (x, y, z) = natural[n];
            if (Order == 1) values[n] = .125 * (1 + x * xi) * (1 + y * eta) * (1 + z * zeta);
            else if (n < 8) values[n] = .125 * (1 + x * xi) * (1 + y * eta) * (1 + z * zeta) * (x * xi + y * eta + z * zeta - 2);
            else values[n] = .25 * Side(x, xi) * Side(y, eta) * Side(z, zeta);
        }
        return values;
        static double Side(double node, double t) => node == 0 ? 1 - t * t : 1 + node * t;
    }

    /// <summary>Derivatives of node n's function with respect to the natural coordinates.</summary>
    public (double Xi, double Eta, double Zeta) Gradient(int n, double xi, double eta, double zeta)
    {
        var (x, y, z) = natural[n];
        double a = 1 + x * xi, b = 1 + y * eta, c = 1 + z * zeta;
        if (Order == 1) return (.125 * x * b * c, .125 * y * a * c, .125 * z * a * b);
        if (n < 8)
        {
            double sum = x * xi + y * eta + z * zeta - 2;
            return (.125 * x * b * c * (sum + a), .125 * y * a * c * (sum + b), .125 * z * a * b * (sum + c));
        }
        if (x == 0) return (-.5 * xi * b * c, .25 * (1 - xi * xi) * y * c, .25 * (1 - xi * xi) * b * z);
        if (y == 0) return (.25 * x * (1 - eta * eta) * c, -.5 * eta * a * c, .25 * a * (1 - eta * eta) * z);
        return (.25 * x * b * (1 - zeta * zeta), .25 * a * y * (1 - zeta * zeta), -.5 * zeta * a * b);
    }

    /// <summary>Derivatives of every node's function with respect to position.</summary>
    public void Gradients(BoundingBox3D bounds, double xi, double eta, double zeta, Span<Vector3D> gradients)
    {
        double sx = 2 / (bounds.Max.X - bounds.Min.X), sy = 2 / (bounds.Max.Y - bounds.Min.Y), sz = 2 / (bounds.Max.Z - bounds.Min.Z);
        for (int n = 0; n < Count; n++) { var g = Gradient(n, xi, eta, zeta); gradients[n] = new(g.Xi * sx, g.Eta * sy, g.Zeta * sz); }
    }

    /// <summary>The strain at a point for the cell's displacements, as <see cref="StrainMatrix"/> times them.</summary>
    public double[] Strain(BoundingBox3D bounds, double xi, double eta, double zeta, ReadOnlySpan<double> displacements)
    {
        Span<Vector3D> gradients = stackalloc Vector3D[Count];
        Gradients(bounds, xi, eta, zeta, gradients);
        double xx = 0, yy = 0, zz = 0, xy = 0, yz = 0, xz = 0;
        for (int n = 0; n < gradients.Length; n++)
        {
            var g = gradients[n]; double x = displacements[3 * n], y = displacements[3 * n + 1], z = displacements[3 * n + 2];
            xx += g.X * x; yy += g.Y * y; zz += g.Z * z;
            xy += g.Y * x; xy += g.X * y;
            yz += g.Z * y; yz += g.Y * z;
            xz += g.Z * x; xz += g.X * z;
        }
        return [xx, yy, zz, xy, yz, xz];
    }

    /// <summary>Strain (xx, yy, zz, xy, yz, xz; engineering shear) from the cell's displacements.</summary>
    public double[,] StrainMatrix(BoundingBox3D bounds, double xi, double eta, double zeta)
    {
        var b = new double[6, 3 * Count];
        double sx = 2 / (bounds.Max.X - bounds.Min.X), sy = 2 / (bounds.Max.Y - bounds.Min.Y), sz = 2 / (bounds.Max.Z - bounds.Min.Z);
        for (int n = 0; n < Count; n++)
        {
            var g = Gradient(n, xi, eta, zeta);
            double dx = g.Xi * sx, dy = g.Eta * sy, dz = g.Zeta * sz;
            int c = 3 * n;
            b[0, c] = dx; b[1, c + 1] = dy; b[2, c + 2] = dz;
            b[3, c] = dy; b[3, c + 1] = dx;
            b[4, c + 1] = dz; b[4, c + 2] = dy;
            b[5, c] = dz; b[5, c + 2] = dx;
        }
        return b;
    }

    /// <summary>Gauss-Legendre points and weights on [-1, 1].</summary>
    public static (double X, double W)[] Gauss(int n)
    {
        var result = new (double, double)[n];
        for (int i = 0; i < n; i++)
        {
            double x = -Math.Cos(Math.PI * (i + .75) / (n + .5)), slope = 0;
            for (int step = 0; step < 100; step++)
            {
                double p0 = 1, p1 = x;
                for (int k = 2; k <= n; k++) (p0, p1) = (p1, ((2 * k - 1) * x * p1 - (k - 1) * p0) / k);
                slope = n * (x * p1 - p0) / (x * x - 1);
                double dx = p1 / slope;
                x -= dx;
                if (Math.Abs(dx) < 1e-15) break;
            }
            result[i] = (Math.Abs(x) < 1e-15 ? 0 : x, 2 / ((1 - x * x) * slope * slope));
        }
        return result;
    }
}
