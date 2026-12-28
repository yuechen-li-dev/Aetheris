using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record TravelLimits(WorkPose Min, WorkPose Max);
public sealed record StockFinding(string Code, string Message, int? EventNumber = null,
    string? Operation = null, WorkPose? Witness = null, double? TargetZ = null)
{
    public FixtureContact? FixtureContact { get; init; }
}
public sealed record StockPass(string? Operation, string? Stage, string? Tool, double Removed);
/// <summary>Optional row-major center samples from one completed replay, in part coordinates.</summary>
public sealed record StockSurface(int Width, int Height, ReadOnlyMemory<double> Target, ReadOnlyMemory<double> Remaining);
public sealed record StockVerification(string Status, int Events, int Columns, double Pitch, double HorizontalBound,
    double VerticalTolerance, double Removed, double RemovalLower, double RemovalUpper,
    StockPass[] Passes, StockFinding[] Findings)
{
    public bool Verified => Status == "Verified";

    /// <summary>Check the supplied events against the actual compiled STEP. Never regenerate
    /// missing events from the planner. A partial or unsupported setup cannot pass.</summary>
    public static StockVerification Verify(CncJob job, double pitch = 0.1) => Verify(job,pitch,out _);

    internal static StockVerification Verify(CncJob job, double pitch, out StockSurface? surface)
    {
        surface = null;
        try
        {
            if (job.Setups.Length != 1 || job.Coverage.Length != 1)
                throw new InvalidDataException("Use one setup. Verification cannot transfer stock between work frames.");
            var s = job.Setups[0];
            if (s.Axis != "+Z" || !job.Coverage[0].Complete || s.Program == null)
                throw new InvalidDataException("Resolve missing and blocked operations before stock verification.");
            if (!s.Program.Ready || s.Program.Setup != s.Name)
                throw new InvalidDataException("Provide a complete motion program for this setup and resolve replay errors.");
            if (s.Travel == null)
                throw new InvalidDataException("Declare travelMin and travelMax in tool-tip work coordinates.");
            if (s.PlateCycle == null)
                throw new InvalidDataException("Declare the support and exit clearances for this setup.");
            var blank = job.Removal.Blank;
            double width = blank.Width/pitch, depth = blank.Depth/pitch;
            if (!(pitch >= 0.01 && pitch <= 0.1 && width >= 3 && depth >= 3 && width*depth <= 2_000_000 &&
                Math.Abs(width-Math.Round(width)) < 1e-8 && Math.Abs(depth-Math.Round(depth)) < 1e-8))
                throw new InvalidDataException("Use a 0.01–0.1 mm pitch that tiles the blank in 3 or more rows and columns within two million cells.");
            var box = new SdfTransformNode(new SdfBoxNode(blank.Width,blank.Depth,blank.Top-blank.Bottom),
                Transform3D.CreateTranslation(new(0,0,(blank.Top+blank.Bottom)/2)));
            var stock = new SweptStock(new SdfContinuumRegion(new("cnc.blank"),box),pitch);
            return stock.Replay(s,job.Coverage[0],job.Removal,out surface);
        }
        catch (InvalidDataException e)
        {
            return new("Inconclusive",0,0,0,0,0,0,0,0,[],[new("cnc-inconclusive",e.Message)]);
        }
    }
}

internal sealed partial class SweptStock
{
    private const double Epsilon = 1e-6;

    // A corner arc can miss a pad even when their bounding boxes overlap.
    // Every point on a subpath is at most half its length from its midpoint.
    private static bool ClearsPad(MillMove path, double radius, BondedPad pad)
    {
        var length = path.Length;
        var center = path.Center.GetValueOrDefault();
        var start = Math.Atan2(path.Start.Y-center.Y,path.Start.X-center.X);
        var r = center.Distance(path.Start);
        return Clear(0.5,0.5,0);

        bool Clear(double t,double half,int depth)
        {
            var angle = start+t*path.Sweep;
            var p = path.Center == null
                ? new MillPoint(path.Start.X+t*(path.End.X-path.Start.X),path.Start.Y+t*(path.End.Y-path.Start.Y))
                : new MillPoint(center.X+r*Math.Cos(angle),center.Y+r*Math.Sin(angle));
            double gap = double.Hypot(Math.Max(0,Math.Abs(p.X-pad.Center.X)-pad.Width/2),
                Math.Max(0,Math.Abs(p.Y-pad.Center.Y)-pad.Depth/2))-radius-Epsilon;
            if (gap > length*half) return true;
            if (gap <= 0 || depth >= 16) return false;
            return Clear(t-half/2,half/2,depth+1) && Clear(t+half/2,half/2,depth+1);
        }
    }

    // Stock stays in part coordinates. The caller's events, machine travel and support
    // are in work coordinates. Contact uses the same CIR strokes as feature engagement.
    internal StockVerification Replay(MillingSetup setup, SetupCoverage coverage, RemovalReport report, out StockSurface? surface)
    {
        surface = null;
        var blank = report.Blank;
        var origin = setup.Origin;
        var program = setup.Program!;
        var travel = setup.Travel!;
        var cycle = setup.PlateCycle!;
        if (Math.Abs(nx*Pitch-blank.Width)>Epsilon || Math.Abs(ny*Pitch-blank.Depth)>Epsilon)
            throw new InvalidDataException("Grid and stock bounds do not coincide.");
        var target = StepStockTarget.Read(report,nx,ny,Pitch);
        var low = (double[])heights.Clone();
        var high = (double[])heights.Clone();
        var last = new int[heights.Length];
        var passes = new List<StockPass>();
        var findings = new List<StockFinding>();
        var tools = setup.Tools.ToDictionary(t => t.Name);
        double halfDiagonal = Pitch/Math.Sqrt(2);
        double removed = 0, startVolume = 0;
        int number = 0;
        long budget = 600_000_000;
        foreach (var m in program.Events)
        {
            number++;
            if (!double.IsFinite(m.Length+m.From.Z+m.To.Z+m.Sweep) ||
                m.From.Z < travel.Min.Z-Epsilon || m.To.Z < travel.Min.Z-Epsilon ||
                m.From.Z > travel.Max.Z+Epsilon || m.To.Z > travel.Max.Z+Epsilon)
                return Fail("cnc-travel","Tool tip exceeds Z travel or has non-finite coordinates.",m);
            var move = new MillMove(m.From.XY,m.To.XY,m.Center,m.Sweep);
            var limits = new CutterStroke(move,0,0,0).Envelope();
            if (!(limits.X0 >= travel.Min.XY.X-Epsilon && limits.X1 <= travel.Max.XY.X+Epsilon &&
                limits.Y0 >= travel.Min.XY.Y-Epsilon && limits.Y1 <= travel.Max.XY.Y+Epsilon))
                return Fail("cnc-travel","Tool-tip motion including arc extrema exceeds XY travel.",m);
            if (m.Kind == "Setup") continue;
            if (m.Tool == null || !tools.TryGetValue(m.Tool,out var tool))
                return Fail("cnc-tool","Unknown tool assembly.",m);
            if (m.Mode == "State")
            {
                if (m.Kind == "Begin") startVolume = removed;
                if (m.Kind == "End") passes.Add(new(m.Operation,m.Stage,m.Tool,removed-startVolume));
                continue;
            }
            var cutter = tool.Cutter;
            double radius = cutter.Diameter/2, z = Math.Min(m.From.Z,m.To.Z);
            var xy = move.Start.Distance(move.End);
            if (m.Mode == "Rapid" && (m.Kind == "Traverse" && z < setup.ClearanceZ-Epsilon ||
                m.Kind == "Retract" && (xy > Epsilon || m.To.Z < m.From.Z)))
                return Fail("cnc-rapid","Rapid motion leaves the clearance plane or descends into the part.",m);
            // Below clearance the only admitted rapid is a vertical withdrawal
            // of the same tool from the exact endpoint of its preceding cut.
            if (m.Mode == "Rapid" && z < setup.ClearanceZ-Epsilon &&
                (m.Kind != "Retract" || number < 2 || program.Events[number-2] is not { Mode:"Feed" } prior ||
                 prior.Tool != m.Tool || prior.To != m.From || m.From.XY != m.To.XY || m.Center != null))
                return Fail("cnc-rapid","Retract vertically from the preceding feed endpoint before traversing.",m);
            if (m.Mode == "Feed" && m.To.Z > m.From.Z+Epsilon ||
                (m.Center != null || cutter.PointAngle != null && xy > Epsilon) && Math.Abs(m.From.Z-m.To.Z)>Epsilon)
                throw new InvalidDataException($"Unsupported inclined arc, taper ramp or ascending feed at event {number}.");
            if (radius <= halfDiagonal || !double.IsFinite(radius))
                throw new InvalidDataException("The cutter is too small for the verification grid.");
            if (cycle.Vise is { } vise && ViseClearance.First(vise,m,tool) is { } hit)
            {
                var fix = hit.Component switch
                {
                    "holder" => "Increase projection within the tool limits or lower the fixture.",
                    "shank" => "Use a longer flute or narrower shank, or lower the fixture.",
                    _ => "Reduce grip height, move the cut or change the fixture."
                };
                var reason = $"Event {number} · {m.Operation} / {hit.Move} · {tool.Name} {hit.Component} cannot clear {hit.Obstacle} by {hit.RequiredClearance:0.###} mm. {fix}";
                return new("Failed",number,heights.Length,Pitch,3*halfDiagonal,Epsilon,removed,0,blank.Volume,passes.ToArray(),
                    [new StockFinding("cnc-vise-"+hit.Component,reason,number,m.Operation,hit.Position) { FixtureContact = hit }]);
            }
            if (cycle.Vise == null && z+origin[2] < blank.Bottom+Epsilon)
            {
                double penetration = blank.Bottom-z-origin[2];
                if (penetration >= tool.Stickout-Epsilon)
                    return Fail("cnc-holder","Holder reaches the fixture plane. Check stickout and depth.",m);
                var pad = cycle.Profile?.Support;
                bool outside = pad != null && ClearsPad(move,radius,pad);
                bool inRelief = move.Center == null && cycle.Reliefs.Any(r =>
                    Math.Max(move.Start.Distance(r.Center),move.End.Distance(r.Center))+radius < r.Diameter/2-Epsilon &&
                    penetration < r.Depth-Epsilon);
                if (!outside && !inRelief || pad != null && penetration >= pad.Height-Epsilon)
                    return Fail("cnc-fixture","Tool envelope reaches the backing plate, relief wall or table.",m);
            }
            if (z+origin[2] > blank.Top+Epsilon) continue;
            MillPoint Part(MillPoint p) => new(p.X+origin[0],p.Y+origin[1]);
            var path = new MillMove(Part(move.Start),Part(move.End),move.Center is { } c ? Part(c) : null,move.Sweep);
            double rise = cutter.PointAngle is double angle ? 1/Math.Tan(angle*Math.PI/360) : 0;
            double floor = z+origin[2];
            var stroke = new CutterStroke(path,m.From.Z+origin[2],floor,radius,(cutter.TipDiameter ?? 0)/2,rise);
            var outer = stroke.Offset(halfDiagonal);
            var inner = stroke.Offset(-halfDiagonal);
            var holder = new CutterStroke(path,0,0,tool.HolderDiameter/2+halfDiagonal);
            bool checkHolder = floor+tool.Stickout <= blank.Top+Epsilon;
            var shank = new CutterStroke(path,0,0,(tool.ShankDiameter ?? cutter.Diameter)/2+halfDiagonal);
            bool checkShank = tool.ShankDiameter > cutter.Diameter && floor+cutter.FluteLength <= blank.Top+Epsilon;
            var envelope = checkHolder ? holder.Envelope() : checkShank ? shank.Envelope() : outer.Envelope();
            int i0 = Math.Max(0,(int)Math.Floor((envelope.X0-x0)/Pitch));
            int i1 = Math.Min(nx-1,(int)Math.Floor((envelope.X1-x0)/Pitch));
            int j0 = Math.Max(0,(int)Math.Floor((envelope.Y0-y0)/Pitch));
            int j1 = Math.Min(ny-1,(int)Math.Floor((envelope.Y1-y0)/Pitch));
            if (i0>i1 || j0>j1) continue;
            budget -= (long)(i1-i0+1)*(j1-j0+1);
            if (budget<0) throw new InvalidDataException("Motion exceeds the stock replay work budget.");
            if (m.Mode == "Feed") history.Add(stroke);
            for (int j=j0;j<=j1;j++)
            for (int i=i0;i<=i1;i++)
            {
                int k=j*nx+i;
                if (high[k] <= floor && !checkHolder) continue;
                double x=X(i),y=Y(j);
                if (checkHolder && high[k] >= floor+tool.Stickout-Epsilon && holder.Contact(x,y,out _,out _))
                    return Fail("cnc-holder","Holder envelope lacks clearance over remaining stock.",m);
                if (checkShank && high[k] >= floor+cutter.FluteLength-Epsilon && shank.Contact(x,y,out _,out _))
                    return Fail("cnc-shank","Shank envelope lacks clearance over remaining stock.",m);
                if (high[k] <= floor || !outer.Contact(x,y,out _,out var deepest)) continue;
                if (high[k] > floor+cutter.FluteLength+Epsilon)
                    return Fail("cnc-shank","Unfluted shank may contact remaining stock.",m);
                if (m.Mode == "Rapid")
                {
                    // An empty column stops at the bottom of the blank. Below it
                    // only the backing and exit relief checks apply.
                    if (stroke.Contact(x,y,out _,out var rapid) && heights[k] > Math.Max(blank.Bottom,rapid)+Epsilon)
                        return Fail("cnc-rapid","Rapid tool envelope intersects remaining stock.",m);
                    continue;
                }
                low[k] = Math.Min(low[k],Math.Max(blank.Bottom,deepest));
                if (inner.Contact(x,y,out _,out var shallowest))
                    high[k] = Math.Min(high[k],Math.Max(blank.Bottom,shallowest));
                if (heights[k] > floor && stroke.Contact(x,y,out _,out var cut) && cut < heights[k])
                {
                    cut = Math.Max(blank.Bottom,cut);
                    removed += (heights[k]-cut)*Pitch*Pitch;
                    heights[k]=cut;
                    last[k]=number;
                }
            }
        }

        // Require each bounded stock cell to lie between nearby STEP heights.
        // Every witness in the 3x3 stencil is within 3 half-diagonals of any point in the cell.
        double minVolume=0,maxVolume=0;
        int unresolved=-1;
        for (int j=0;j<ny;j++)
        for (int i=0;i<nx;i++)
        {
            int k=j*nx+i;
            minVolume += (blank.Top-high[k])*Pitch*Pitch;
            maxVolume += (blank.Top-low[k])*Pitch*Pitch;
            if (low[k] >= target[k]-Epsilon && high[k] <= target[k]+Epsilon) continue;
            double min=target[k],max=min;
            for (int v=Math.Max(j-1,0);v<=Math.Min(j+1,ny-1);v++)
            for (int u=Math.Max(i-1,0);u<=Math.Min(i+1,nx-1);u++)
            {
                min=Math.Min(min,target[v*nx+u]);
                max=Math.Max(max,target[v*nx+u]);
            }
            if (heights[k] < min-Epsilon) Witness("cnc-gouge","Cut below the protected STEP surface.",k,i,j);
            if (heights[k] > max+Epsilon) Witness("cnc-residual","Material remains above the STEP surface.",k,i,j);
            if (unresolved < 0 && (low[k] < min-Epsilon || high[k] > max+Epsilon)) unresolved=k;
        }
        var required = blank.Volume-report.StepVolume;
        if (required < minVolume-Epsilon || required > maxVolume+Epsilon)
            findings.Add(new("cnc-volume","STEP removal falls outside the swept volume interval."));
        foreach (var reason in MotionProgram.Replay(setup,coverage,blank,program.Events))
            findings.Add(new("cnc-motion",reason));
        string status = findings.Count>0 ? "Failed" : unresolved>=0 ? "Inconclusive" : "Verified";
        if (status=="Inconclusive")
            Witness("cnc-unresolved","Cell bounds exceed the local STEP envelope. Refine the grid.",unresolved,unresolved%nx,unresolved/nx);
        surface = new(nx,ny,target,heights);
        return new(status,number,heights.Length,Pitch,3*halfDiagonal,Epsilon,removed,minVolume,maxVolume,passes.ToArray(),findings.ToArray());

        void Witness(string code,string message,int k,int i,int j)
        {
            if (findings.Any(f => f.Code==code)) return;
            int n=code=="cnc-gouge" ? last[k] : 0;
            findings.Add(new(code,message,n==0?null:n,n==0?null:program.Events[n-1].Operation,
                new(new(X(i)-origin[0],Y(j)-origin[1]),heights[k]-origin[2]),target[k]-origin[2]));
        }

        StockVerification Fail(string code,string message,MotionEvent motion) =>
            new("Failed",number,heights.Length,Pitch,3*halfDiagonal,Epsilon,removed,0,blank.Volume,passes.ToArray(),
                [new(code,message,number,motion.Operation,motion.To)]);
    }
}
