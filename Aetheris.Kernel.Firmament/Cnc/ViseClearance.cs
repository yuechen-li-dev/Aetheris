namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record FixtureContact(string Component, string Obstacle, string Tool, string Move,
    double Fraction, WorkPose Position, double RequiredClearance);

/// <summary>Check continuous work-coordinate sweeps. Cylinders enclose the cutter
/// (including its tip), exposed shank and holder. The holder extends upward.</summary>
internal static class ViseClearance
{
    internal static FixtureContact? First(ViseSetup vise, MotionEvent move, CncAssembly tool)
        => First(vise.Obstacles,vise.Clearance,move,tool);

    internal static FixtureContact? First(IEnumerable<FixtureBox> obstacles,double clearance,MotionEvent move,CncAssembly tool)
    {
        FixtureContact? first = null;
        double dz = move.To.Z-move.From.Z;
        var start = move.From.XY;
        var end = move.To.XY;
        var center = move.Center.GetValueOrDefault();
        double radius = start.Distance(center);
        double angle = Math.Atan2(start.Y-center.Y,start.X-center.X);
        double length = move.Length;
        WorkPose At(double t)
        {
            var a = angle+t*move.Sweep;
            MillPoint xy = move.Center == null
                ? new(start.X+t*(end.X-start.X),start.Y+t*(end.Y-start.Y))
                : new(center.X+radius*Math.Cos(a),center.Y+radius*Math.Sin(a));
            return new(xy,move.From.Z+t*dz);
        }

        foreach (var box in obstacles)
        {
            Check("cutter",box,0,tool.Cutter.FluteLength,tool.Cutter.Diameter/2);
            if (tool.Stickout > tool.Cutter.FluteLength)
                Check("shank",box,tool.Cutter.FluteLength,tool.Stickout,(tool.ShankDiameter ?? tool.Cutter.Diameter)/2);
            Check("holder",box,tool.Stickout,double.PositiveInfinity,tool.HolderDiameter/2);
        }
        return first;

        void Check(string component,FixtureBox box,double low,double high,double r)
        {
            const double epsilon = 1e-6;
            var gap = clearance+epsilon;
            if (Math.Min(move.From.Z,move.To.Z)+low > box.Z1+gap ||
                Math.Max(move.From.Z,move.To.Z)+high < box.Z0-gap) return;
            int budget = 2048;
            Search(0,first?.Fraction ?? 1,0);

            void Search(double a,double b,int level)
            {
                var mid = (a+b)*.5;
                var pose = At(mid);
                var dx = Math.Max(0,Math.Max(box.X0-pose.XY.X,pose.XY.X-box.X1));
                var dy = Math.Max(0,Math.Max(box.Y0-pose.XY.Y,pose.XY.Y-box.Y1));
                var radial = Math.Max(0,double.Hypot(dx,dy)-r);
                var axial = Math.Max(0,Math.Max(box.Z0-pose.Z-high,pose.Z+low-box.Z1));
                // On straight moves, also bound the entire swept box. This proves
                // clearance for long moves running parallel to a nearby jaw.
                if (move.Center == null)
                {
                    var half = (b-a)*.5;
                    var x = Math.Max(0,dx-Math.Abs(end.X-start.X)*half);
                    var y = Math.Max(0,dy-Math.Abs(end.Y-start.Y)*half);
                    if (double.Hypot(Math.Max(0,double.Hypot(x,y)-r),Math.Max(0,axial-Math.Abs(dz)*half)) > gap) return;
                }
                // Distance to a fixed solid is 1-Lipschitz under translation.
                // Every pose on this subpath lies within half its arc length.
                var reach = length*(b-a)*.5;
                if (double.Hypot(radial,axial) > gap+reach) return;
                if (reach <= epsilon || level >= 40 || --budget <= 0)
                {
                    if (first == null || a < first.Fraction)
                        first = new(component,box.Name,tool.Name,move.Kind,a,At(a),clearance);
                    return;
                }
                Search(a,mid,level+1);
                if (first == null || mid < first.Fraction) Search(mid,b,level+1);
            }
        }
    }
}
