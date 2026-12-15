using Aetheris.Continuum.Cir;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Contact along a tool sweep, in fractions of move length. Constant-Z
/// lines and circular arcs need first contact. A descending ramp also needs last
/// contact, which sets the lowest cut height at this XY.</summary>
internal readonly struct CutterStroke(MillMove move, double startZ, double endZ, double radius,
    double flatRadius = 0, double rise = 0)
{
    private readonly double dx = move.End.X - move.Start.X, dy = move.End.Y - move.Start.Y;
    private readonly double r2 = radius * radius;
    private readonly double arc = move.Center?.Distance(move.Start) ?? 0;
    private readonly double angle = move.Center is { } c ? Math.Atan2(move.Start.Y - c.Y, move.Start.X - c.X) : 0;
    internal double Length { get; } = double.Hypot(move.Length, endZ - startZ);
    internal double MinZ => endZ;
    // Dilation and erosion by a cell's enclosing disk bound contact at every point
    // of that cell. The flat tip radius may go negative for an eroded drill cone.
    internal CutterStroke Offset(double delta) => new(move,startZ,endZ,radius+delta,flatRadius+delta,rise);

    // Axis-aligned envelope of a monotone line or an arc (extrema included).
    internal (double X0, double Y0, double X1, double Y1) Envelope()
    {
        double x0 = Math.Min(move.Start.X, move.End.X), y0 = Math.Min(move.Start.Y, move.End.Y);
        double x1 = Math.Max(move.Start.X, move.End.X), y1 = Math.Max(move.Start.Y, move.End.Y);
        if (move.Center is { } center)
        {
            if (Turn(0) <= Math.Abs(move.Sweep)) x1 = center.X + arc;
            if (Turn(Math.PI) <= Math.Abs(move.Sweep)) x0 = center.X - arc;
            if (Turn(Math.PI / 2) <= Math.Abs(move.Sweep)) y1 = center.Y + arc;
            if (Turn(-Math.PI / 2) <= Math.Abs(move.Sweep)) y0 = center.Y - arc;
        }
        return (x0 - radius, y0 - radius, x1 + radius, y1 + radius);
    }

    private double Turn(double a) => ((a - angle) * Math.Sign(move.Sweep) + Math.Tau) % Math.Tau;

    internal bool Contact(double x, double y, out double first, out double height)
    {
        if (!Disk(x,y,out first,out height)) return false;
        if (rise == 0) return true;
        // Admitted tapers move either axially or at constant Z.
        var u = x-move.Start.X;
        var v = y-move.Start.Y;
        double distance;
        if (move.Center is { } center)
        {
            var a = x-center.X;
            var b = y-center.Y;
            distance = Turn(Math.Atan2(b,a)) <= Math.Abs(move.Sweep)
                ? Math.Abs(Math.Sqrt(a*a+b*b)-arc)
                : Math.Sqrt(Math.Min(u*u+v*v,(u-dx)*(u-dx)+(v-dy)*(v-dy)));
        }
        else
        {
            var l2 = dx*dx+dy*dy;
            var t = l2 == 0 ? 0 : Math.Clamp((u*dx+v*dy)/l2,0,1);
            u -= t*dx;
            v -= t*dy;
            distance = Math.Sqrt(u*u+v*v);
        }
        height += rise*Math.Max(0,distance-flatRadius);
        return true;
    }

    private bool Disk(double x, double y, out double first, out double height)
    {
        first = 0;
        height = endZ;
        double u = x - move.Start.X, v = y - move.Start.Y;
        if (move.Center is { } center)
        {
            if (u*u + v*v <= r2) return true;
            double a = x - center.X, b = y - center.Y;
            var d = Math.Sqrt(a*a + b*b);
            if (d == 0 || Math.Abs(d - arc) > radius) return false;
            var half = Math.Acos(Math.Clamp((d*d + arc*arc - r2) / (2*d*arc), -1, 1));
            first = Math.Max(0, Turn(Math.Atan2(b, a)) - half) / Math.Abs(move.Sweep);
            return first <= 1;
        }
        var len2 = dx*dx + dy*dy;
        if (len2 == 0) return u*u + v*v <= r2;
        var cross = u*dy - v*dx;
        var disc = r2 * len2 - cross*cross;
        if (disc < 0) return false;
        var along = u*dx + v*dy;
        var reach = Math.Sqrt(disc);
        if (along + reach < 0 || along - reach > len2) return false;
        first = Math.Max(0, (along - reach) / len2);
        if (startZ != endZ)
            height = startZ + (endZ - startZ) * Math.Min(1, (along + reach) / len2);
        return true;
    }
}

/// <summary>+Z removal stock. CIR occupancy is the input prism minus the ordered
/// cutter sweeps. The XY cache integrates volume and tracks engagement. Off-grid
/// queries replay the same swept columns, without snapping to a nearby cell.</summary>
internal sealed partial class SweptStock : IContinuumRegion
{
    private readonly IContinuumRegion initial;
    private readonly List<CutterStroke> history = [];
    private readonly double[] heights;
    private readonly double x0, y0;
    private readonly int nx, ny;
    internal double Pitch { get; }
    public RegionId Id => new("milling.swept-stock");
    public BoundingBox3D Bounds => initial.Bounds;

    internal SweptStock(IContinuumRegion initial, double pitch)
    {
        this.initial = initial;
        Pitch = pitch;
        x0 = Bounds.Min.X;
        y0 = Bounds.Min.Y;
        nx = (int)Math.Ceiling((Bounds.Max.X - x0) / pitch);
        ny = (int)Math.Ceiling((Bounds.Max.Y - y0) / pitch);
        heights = new double[nx * ny];
        double top = Bounds.Max.Z, bottom = Bounds.Min.Z;
        for (int j = 0; j < ny; j++)
        for (int i = 0; i < nx; i++)
            heights[j*nx+i] = initial.Contains(new(X(i),Y(j),(top+bottom)/2), 0) ? top : bottom;
    }

    private SweptStock(SweptStock source)
    {
        initial = source.initial;
        Pitch = source.Pitch;
        (x0,y0,nx,ny) = (source.x0,source.y0,source.nx,source.ny);
        heights = (double[])source.heights.Clone();
        history.AddRange(source.history);
    }

    internal SweptStock Fork() => new(this);
    // For sampled engagement only. Clearance and stock verification use their own checks.
    internal bool MaterialAt(double x, double y, double z)
    {
        int i = (int)Math.Floor((x-x0)/Pitch), j = (int)Math.Floor((y-y0)/Pitch);
        return (uint)i < nx && (uint)j < ny && heights[j*nx+i] > z+1e-8;
    }
    internal bool Matches(SweptStock other)
    {
        if (Pitch != other.Pitch || initial != other.initial) return false;
        for (int i = 0; i < heights.Length; i++)
            if (Math.Abs(heights[i] - other.heights[i]) > 1e-8) return false;
        return true;
    }

    private double X(int i) => x0 + (i + 0.5) * Pitch;
    private double Y(int j) => y0 + (j + 0.5) * Pitch;

    public ContinuumPointClassification Classify(Point3D p, double tolerance = 1e-9)
    {
        var original = initial.Classify(p, tolerance);
        if (original == ContinuumPointClassification.Outside) return original;
        int i = (int)((p.X-x0)/Pitch), j = (int)((p.Y-y0)/Pitch);
        double z = Bounds.Max.Z;
        if (i >= 0 && i < nx && j >= 0 && j < ny && X(i) == p.X && Y(j) == p.Y)
            z = heights[j*nx+i];
        else
            foreach (var stroke in history)
                if (stroke.MinZ < z && stroke.Contact(p.X,p.Y,out _,out var cut)) z = Math.Min(z,cut);
        if (p.Z > z + tolerance) return ContinuumPointClassification.Outside;
        return p.Z >= z - tolerance ? ContinuumPointClassification.Boundary : original;
    }

    // Each sample contributes only the newly removed height. Repeating the same
    // stroke at the same depth contributes zero, even after a ramp or an arc.
    internal void Subtract(CutterStroke stroke, Span<double> bins)
    {
        history.Add(stroke);
        var (left,bottom,right,top) = stroke.Envelope();
        int i0 = Math.Max(0,(int)Math.Floor((left-x0)/Pitch)), i1 = Math.Min(nx-1,(int)Math.Floor((right-x0)/Pitch));
        int j0 = Math.Max(0,(int)Math.Floor((bottom-y0)/Pitch)), j1 = Math.Min(ny-1,(int)Math.Floor((top-y0)/Pitch));
        for (int j = j0; j <= j1; j++)
        for (int i = i0; i <= i1; i++)
        {
            ref double z = ref heights[j*nx+i];
            if (z <= stroke.MinZ || !stroke.Contact(X(i),Y(j),out var first,out var cut) || z <= cut) continue;
            int k = Math.Min(bins.Length-1, (int)(first*bins.Length));
            bins[k] += (z - cut) * Pitch * Pitch;
            z = cut;
        }
    }
}
