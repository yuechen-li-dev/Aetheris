using System.Globalization;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Closed collision volumes and their installed positions, all in work coordinates.</summary>
public sealed record FixtureBox(string Name, double X0, double X1, double Y0, double Y1, double Z0, double Z1);
public sealed record SoftJaw(string Name, double Seat, double ContactArea, FixtureBox Blank,
    FixtureBox Wall, FixtureBox Support, string? LimitingHole)
{
    // Orient both sections as installed, with the extrusion along the jaw length.
    public string Source
    {
        get
        {
            static string Mm(double value) => value.ToString("0.############",CultureInfo.InvariantCulture)+"mm";
            var depth = Mm(Blank.Y1-Blank.Y0);
            var height = Mm(Blank.Z1-Blank.Z0);
            var floor = Mm(Support.Z1-Blank.Z0);
            var low = Mm(Wall.Y0-Blank.Y0);
            var high = Mm(Wall.Y1-Blank.Y0);
            var right = Wall.Y1 < Blank.Y1 ? $"[{depth},{floor}], [{high},{floor}], " : "";
            var left = Wall.Y0 > Blank.Y0 ? $", [{low},{floor}], [0mm,{floor}]" : "";
            return $$"""
                // Local X, Y, Z follow work Y, Z, X. Origin at blank minimum. Review geometry only.
                Model {{Name}} {
                    units: mm
                    Profile section = Polygon2 {
                        points: [[0mm,0mm], [{{depth}},0mm], {{right}}[{{high}},{{height}}], [{{low}},{{height}}]{{left}}]
                    }
                    Extrude jaw { profile: section; from: 0mm; to: {{Mm(Blank.X1-Blank.X0)}} }
                }
                """;
        }
    }
}

public sealed record ViseSetup(string Name, double Opening, double Grip, double Clearance,
    SoftJaw Fixed, SoftJaw Moving, FixtureBox[] Hardware)
{
    internal IEnumerable<FixtureBox> Obstacles =>
        [Fixed.Wall, Fixed.Support, Moving.Wall, Moving.Support, .. Hardware];
}

internal sealed partial class CncBinding
{
    private static readonly Dictionary<string,string> ViseMembers = new[]
    {
        "jawWidth","jawDepth","jawHeight","grip","minimumGrip","seat","minimumSeat",
        "minimumWall","minOpening","maxOpening","carrierDepth","carrierHeight","bedHeight","clearance"
    }.ToDictionary(k => k, _ => "Length", StringComparer.Ordinal);

    private ViseSetup BindVise(Entry cycle, MillingSetup setup, RemovalReport report)
    {
        var v = cycle.Link("vise",entries);
        var concepts = binding.Concepts;
        if (!concepts.HasContract(v.Kind))
            throw cycle.Error("vise","Choose a shop vise instance with jaw, travel and clearance dimensions.");
        if (!concepts.CheckMembers(v.Kind,ViseMembers,v.Name,v.Span,exact:true))
            throw Diagnostic(concepts.Diagnostics.Last());

        double L(string key) => Length(v,key);
        var b = report.Blank;
        var width = L("jawWidth");
        var depth = L("jawDepth");
        var height = L("jawHeight");
        var grip = L("grip");
        var wall = L("minimumWall");
        var gap = L("clearance");
        var preferred = L("seat");
        var minimum = L("minimumSeat");
        var backing = L("carrierDepth");
        var carrierHeight = L("carrierHeight");
        var bedHeight = L("bedHeight");
        var minOpen = L("minOpening");
        var maxOpen = L("maxOpening");
        if (minOpen >= maxOpen) throw v.Error("maxOpening","Set the maximum opening above the minimum.");
        if (grip < L("minimumGrip") || grip >= b.Top-b.Bottom || height-grip < wall)
            throw v.Error("grip","Meet minimumGrip, leave stock above the jaws and keep minimumWall under each seat.");
        if (preferred < minimum || preferred > depth-wall || preferred*2 >= b.Depth)
            throw v.Error("seat","Keep both seats apart, at least minimumSeat wide, with minimumWall behind each step.");
        var x = -setup.Origin[0];
        var y = -setup.Origin[1];
        var underside = b.Bottom-setup.Origin[2];
        var bed = underside + grip-height;
        FixtureBox Box(string name,double y0,double y1,double z0,double z1) =>
            new(name,x-width/2,x+width/2,Math.Min(y0,y1),Math.Max(y0,y1),z0,z1);

        // Cut one open step across the full length. Shorten only the affected
        // shelf for drill clearance, preserving the entire vertical grip face.
        SoftJaw Generate(string name,int sign)
        {
            double contact = y + sign*b.Depth/2;
            double closest = double.PositiveInfinity;
            string? limit = null;
            // After turning, the wider mouths of previously cut seats bear on
            // the ledges. Clear those as well as the exits of new drills.
            var exits = setup.Holes.Select(h => (h.Name,h.X,h.Y,h.Diameter));
            if (setup.Flipped)
                exits = exits.Concat(report.Features.Where(f => f.SeatDiameter.HasValue)
                    .Select(f => (f.Name,f.X!.Value+x,-f.Y!.Value+y,f.SeatDiameter!.Value)));
            foreach (var h in exits)
            {
                if (Math.Abs(h.X-x) > width/2+h.Diameter/2+gap) continue;
                // Measure every exit against the original contact plane.
                double available = sign*(contact-h.Y)-h.Diameter/2-gap;
                if (available <= minimum+1e-6)
                    throw v.Error("minimumSeat",$"{h.Name} exits into the {name} support. Move the hole inward or select a different fixture.");
                if (available < closest)
                {
                    closest = available;
                    limit = h.Name;
                }
            }
            if (closest > preferred+1e-6) limit = null;
            double seat = limit == null ? preferred : Math.Max(minimum,closest-gap);
            double toe = contact-sign*seat;
            double back = toe+sign*depth;
            var blank = Box(name,toe,back,bed,underside+grip);
            return new(name,seat,Math.Min(width,b.Width)*grip,blank,
                Box(name+" wall",contact,back,underside,blank.Z1),
                Box(name+" support",toe,back,bed,underside),limit);
        }

        var fixedJaw = Generate("FixedJaw",1);
        var movingJaw = Generate("MovingJaw",-1);
        double rear = fixedJaw.Blank.Y1, front = movingJaw.Blank.Y0, opening = rear-front;
        if (opening < minOpen || opening > maxOpen)
            throw v.Error("maxOpening",$"Jaw backs require {opening:0.###} mm opening, outside {minOpen}–{maxOpen} mm. Change jaw depth or vise travel.");
        return new(v.Name,opening,grip,gap,fixedJaw,movingJaw,
            [Box("Fixed carrier",rear,rear+backing,bed,bed+carrierHeight),
             Box("Moving carrier",front-backing,front,bed,bed+carrierHeight),
             Box("Vise bed",rear-maxOpen-backing,rear+backing,bed-bedHeight,bed)]);
    }
}
