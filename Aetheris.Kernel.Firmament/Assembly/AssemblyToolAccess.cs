using static Aetheris.Kernel.Firmament.Assembly.AssemblyPullSweep;
using static Aetheris.Kernel.Firmament.Assembly.AssemblyToolEnvelope;

namespace Aetheris.Kernel.Firmament.Assembly;

public sealed record AssemblyDriveTool(string Kind, double AcrossFlats, double OuterDiameter,
    double Engagement, double Clearance, double HandleLength = 0, double HandleWidth = 0,
    double Thickness = 0, double Start = 0, double Swing = 0)
{
    internal string? InvalidReason
    {
        get
        {
            if (ShapeError(Kind, AcrossFlats, OuterDiameter, HandleLength, HandleWidth, Thickness) is { } reason) return reason;
            if (new[] { AcrossFlats, OuterDiameter, Engagement, Clearance, HandleLength,
                HandleWidth, Thickness, Start, Swing }.Any(v => !double.IsFinite(v)) ||
                AcrossFlats <= 0 || Engagement <= 0 || Clearance < 0)
                return "Set acrossFlats, outerDiameter, engagement and nonnegative clearance in mm. A BoxWrench also needs handleLength, handleWidth, thickness, start and swing.";
            if (Kind == "BoxWrench" && (Thickness < Engagement || Math.Abs(Start) > 360 ||
                Math.Abs(Swing) is <= 0 or > 180))
                return "Set handleLength beyond the ring, positive handleWidth up to outerDiameter, thickness at least engagement, start within ±360deg and a signed swing up to 180deg.";
            return null;
        }
    }

    internal static string? ShapeError(string kind, double flats, double diameter, double length, double width, double thickness)
    {
        if (kind is not ("Socket" or "BoxWrench")) return "Choose Socket or BoxWrench.";
        if (!(double.IsFinite(flats) && flats > 0 && double.IsFinite(diameter) && diameter > 2*flats/Math.Sqrt(3)))
            return "The tool must fit around all six corners. Increase outerDiameter or check acrossFlats.";
        if (kind == "BoxWrench" && !(double.IsFinite(length) && length > diameter/2 &&
                width > 0 && width <= diameter && double.IsFinite(thickness) && thickness > 0))
            return "Set handleLength beyond the ring, positive handleWidth up to outerDiameter and positive thickness.";
        return null;
    }
}

public sealed record AssemblyToolWitness(string Id, string? ObstacleId, string[] RemovedIds,
    double[] CenterMm, string Direction, AssemblyDriveTool Dimensions);

public sealed record AssemblyToolCheck(string Part, string Tool, string Status, string Phase, string? Obstacle,
    double? RadialGapMm, double RequiredClearanceMm, string Message, AssemblyToolWitness? Witness = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AssemblyToolDecision? Decision { get; init; }
}

/// <summary>Check a coaxial external hex drive on the departing occurrence.
/// The head must present a matching hex at the requested seating depth.
/// All other occurrences still in the assembly are obstacles, including the base.</summary>
internal static class AssemblyToolAccess
{
    private const double Epsilon = 1e-8;
    private readonly record struct ToolFrame(int Axis, int Sign, double U, double V, double Top)
    {
        internal Point Local(Point world)
        {
            var p = world.Project(Axis);
            return new(p.X-U, Sign*(p.Y-V), Sign*p.Z-Top);
        }
    }

    internal static AssemblyToolCheck Check(AssemblyDriveTool tool, Part target, int direction,
        List<Part> remaining, Budget budget)
    {
        string path = target.Item.Path;
        AssemblyToolCheck Unknown(string message) => new(path, tool.Kind, "Unresolved", "Seat", null, null,
            double.IsFinite(tool.Clearance) ? tool.Clearance : 0, $"{path}: {message}");
        if (tool.InvalidReason is { } reason) return Unknown(reason);
        int axis = direction/2, sign = direction%2 == 0 ? 1 : -1;
        double Center(int k) => (target.Low[k]+target.High[k])/2;
        var frame = new ToolFrame(axis, sign, Center((axis+1)%3), Center((axis+2)%3),
            sign > 0 ? target.High[axis] : -target.Low[axis]);
        if (!Fits(target, frame, tool, budget))
            return Unknown($"Cannot confirm a {tool.AcrossFlats:G5} mm external hex at {tool.Engagement:G5} mm depth from {AssemblyRemoval.Directions[direction]}. Check the head side, acrossFlats and engagement.");

        var start = Ray(tool.Start);
        var end = Ray(tool.Start+tool.Swing);
        double bottom = -tool.Engagement-tool.Clearance, top = -tool.Engagement+tool.Thickness+tool.Clearance;
        double best = double.PositiveInfinity;
        string? obstacle = null;
        string phase = "Seat";
        Span<Point> triangle = stackalloc Point[3], entry = stackalloc Point[4], band = stackalloc Point[5];
        foreach (var part in remaining)
        {
            if (part == target) continue;
            void Record(double gap, string stage)
            {
                if (gap >= best) return;
                best = gap;
                phase = stage;
                obstacle = part.Item.Path;
            }
            for (int i = 0; i < part.Indices.Length; i += 3)
            {
                budget.Spend();
                for (int j = 0; j < 3; j++) triangle[j] = frame.Local(part.Vertices[part.Indices[i+j]]);
                int n = Clip(triangle, entry, new(0,0,1), bottom);
                if (n == 0) continue;
                var approach = entry[..n];
                Record(Radius(approach)-tool.OuterDiameter/2, "Approach");
                if (tool.Kind != "BoxWrench") continue;
                Record(Handle(approach,start,tool.HandleLength)-tool.HandleWidth/2, "Handle entry");
                Record(Handle(approach,end,tool.HandleLength)-tool.HandleWidth/2, "Handle withdrawal");
                n = Clip(approach, band, new(0,0,-1), -top);
                if (n == 0) continue;
                var distance = tool.Swing > 0 ? Swing(band[..n],start,end,tool.HandleLength)
                    : Swing(band[..n],end,start,tool.HandleLength);
                Record(distance-tool.HandleWidth/2, "Swing");
            }
        }
        bool blocked = best <= tool.Clearance + Epsilon;
        string fix = phase == "Approach" ? "Use a slimmer tool or increase space around the head." :
            "Change the handle angle, shorten the handle or use a socket.";
        string margin = double.IsFinite(best) ? FormattableString.Invariant($" Radial gap {best:F3} mm, required > {tool.Clearance:G5} mm.") : "";
        string message = blocked ? $"{path} fits, but {obstacle} blocks {tool.Kind} ({phase}).{margin} {fix}" :
            $"{path}: {tool.Kind} clear." + margin;
        double[] center = [Center(0),Center(1),Center(2)];
        center[axis] = sign * frame.Top;
        var witness = new AssemblyToolWitness(target.Item.Id, remaining.FirstOrDefault(p => p.Item.Path == obstacle)?.Item.Id,
            [], center, AssemblyRemoval.Directions[direction], tool);
        return new(path,tool.Kind,blocked ? "Blocked" : "Clear",phase,obstacle,
            double.IsFinite(best) ? best : null,tool.Clearance,message,witness);
    }

    private static Point Ray(double degrees)
    {
        var (sin,cos) = Math.SinCos(degrees*Math.PI/180);
        return new(cos,sin,0);
    }

    private static bool Fits(Part part, ToolFrame frame, AssemblyDriveTool tool, Budget budget)
    {
        // A chamfered top may be circular. Use the actual slice at the bottom
        // of the engagement, then check containment all the way up to the top.
        double radius = tool.AcrossFlats/Math.Sqrt(3);
        const double tolerance = 1e-5;
        if (radius < 100*tolerance || tool.Engagement < 100*tolerance) return false;
        var slice = new List<Point>();
        Span<Point> triangle = stackalloc Point[3], clipped = stackalloc Point[4];
        for (int i = 0; i < part.Indices.Length; i += 3)
        {
            budget.Spend();
            for (int j = 0; j < 3; j++) triangle[j] = frame.Local(part.Vertices[part.Indices[i+j]]);
            int n = Clip(triangle, clipped, new(0,0,1), -tool.Engagement);
            foreach (var p in clipped[..n])
                if (Math.Abs(p.Z+tool.Engagement) < Epsilon) slice.Add(p);
        }
        if (slice.Count < 6) return false;
        var corner = slice.MaxBy(p => double.Hypot(p.X,p.Y));
        double angle = Math.Atan2(corner.Y,corner.X)*180/Math.PI;
        for (int i = 0; i < 6; i++)
        {
            var c = Ray(angle+60*i);
            var normal = Ray(angle+60*i+30);
            if (!slice.Any(p => double.Hypot(p.X-radius*c.X,p.Y-radius*c.Y) <= tolerance)) return false;
            bool Outside(Point p) => normal.X*p.X+normal.Y*p.Y > tool.AcrossFlats/2+tolerance;
            if (slice.Any(Outside)) return false;
            foreach (var vertex in part.Vertices)
            {
                var p = frame.Local(vertex);
                if (p.Z >= -tool.Engagement && Outside(p)) return false;
            }
        }
        return true;
    }
}
