using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record TravelLimits(WorkPose Min, WorkPose Max);
public sealed record StockFinding(string Code, string Message, int? EventNumber = null,
    string? Operation = null, WorkPose? Witness = null, double? TargetZ = null)
{
    public FixtureContact? FixtureContact { get; init; }
}
public sealed record OpenRow(int Row,int Start,int Count);
public sealed record StockTransfer(FlipRegistration Registration,int FirstEvents,double FirstRemoved,
    double RemainingVolume,int ThroughColumns,int FixedSupportColumns,int MovingSupportColumns,string? Problem,
    OpenRow[] ThroughRuns);
public sealed record StockPass(string? Operation, string? Stage, string? Tool, double Removed);
/// <summary>Optional row-major center samples from one completed replay, in part coordinates.</summary>
public sealed record StockSurface(int Width, int Height, ReadOnlyMemory<double> Target, ReadOnlyMemory<double> Remaining);
public sealed record StockVerification(string Status, int Events, int Columns, double Pitch, double HorizontalBound,
    double VerticalTolerance, double Removed, double RemovalLower, double RemovalUpper,
    StockPass[] Passes, StockFinding[] Findings)
{
    public StockTransfer? Transfer { get; init; }
    public string? FailedSetup { get; init; }
    public bool Verified => Status == "Verified";

    /// <summary>Check the supplied events against the actual compiled STEP. Never regenerate
    /// missing events from the planner. A partial or unsupported setup cannot pass.</summary>
    public static StockVerification Verify(CncJob job, double pitch = 0.1) => Verify(job,pitch,out _);

    internal static StockVerification Verify(CncJob job, double pitch, out StockSurface? surface)
    {
        surface = null;
        try
        {
            var paired = job.Setups is [var first,var second] && first.Transfer is { } t &&
                first.Name == t.From && second.Name == t.To && second.Transfer == t &&
                first.PlateCycle?.Vise != null && second.PlateCycle?.Vise != null;
            if (job.Setups.Length != job.Coverage.Length || !paired &&
                (job.Setups.Length != 1 || job.Setups[0].Transfer != null))
                throw new InvalidDataException("Use one setup or a registered pair of vise setups in OP10 then OP20 order.");
            for (int i=0;i<job.Setups.Length;i++)
            {
                var s = job.Setups[i];
                if (s.Axis != "+Z" || job.Coverage[i].Setup != s.Name || !job.Coverage[i].Complete || s.Program == null)
                    throw new InvalidDataException("Resolve missing and blocked operations before stock verification.");
                if (!s.Program.Ready || s.Program.Setup != s.Name)
                    throw new InvalidDataException("Provide a complete motion program for this setup and resolve replay errors.");
                if (s.Travel == null)
                    throw new InvalidDataException("Declare travelMin and travelMax in tool-tip work coordinates.");
                if (s.PlateCycle == null)
                    throw new InvalidDataException("Declare the support and exit clearances for this setup.");
            }
            var blank = job.Removal.Blank;
            var stock = CreateGrid(blank,pitch);
            return stock.Replay(job,out surface);
        }
        catch (InvalidDataException e)
        {
            return new("Inconclusive",0,0,0,0,0,0,0,0,[],[new("cnc-inconclusive",e.Message)]);
        }
    }

    internal static SweptStock CreateGrid(Blank blank,double pitch)
    {
        double width = blank.Width/pitch, depth = blank.Depth/pitch;
        if (!(pitch >= 0.01 && pitch <= 0.1 && width >= 3 && depth >= 3 && width*depth <= 2_000_000 &&
            Math.Abs(width-Math.Round(width)) < 1e-8 && Math.Abs(depth-Math.Round(depth)) < 1e-8))
            throw new InvalidDataException("Use a 0.01–0.1 mm pitch that tiles the blank in 3 or more rows and columns within two million cells.");
        var box = new SdfTransformNode(new SdfBoxNode(blank.Width,blank.Depth,blank.Top-blank.Bottom),
            Transform3D.CreateTranslation(new(0,0,(blank.Top+blank.Bottom)/2)));
        return new SweptStock(new SdfContinuumRegion(new("cnc.blank"),box),pitch);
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

    private sealed class Columns(double[] values)
    {
        internal readonly double[] Mid = values;
        internal readonly double[] Low = (double[])values.Clone();
        internal readonly double[] High = (double[])values.Clone();
        internal readonly int[] Last = new int[values.Length];
    }

    // XY indexing stays in original part space. At the flip, each column's
    // actual OP10 top becomes its own lower stop in the reversed Z frame.
    internal StockVerification Replay(CncJob job, out StockSurface? surface)
    {
        surface = null;
        var report = job.Removal;
        var blank = report.Blank;
        var setup = job.Setups[0];
        var turn = setup.Transfer;
        if (Math.Abs(nx*Pitch-blank.Width)>Epsilon || Math.Abs(ny*Pitch-blank.Depth)>Epsilon)
            throw new InvalidDataException("Grid and stock bounds do not coincide.");
        var targetReport = turn == null ? report : report with
        {
            Blank = blank with { Bottom = turn.FinishedBottom },
            Bands = report.Bands[..^1]
        };
        var target = StepStockTarget.Read(targetReport,nx,ny,Pitch);
        var front = new Columns(heights);
        var low = front.Low;
        var high = front.High;
        var last = front.Last;
        var passes = new List<StockPass>();
        var findings = new List<StockFinding>();
        double halfDiagonal = Pitch/Math.Sqrt(2);
        double removed = 0;
        int number = 0;
        StockTransfer? receipt = null;
        for (int side=0; side<job.Setups.Length; side++)
        {
            var s = job.Setups[side];
            var stock = s.Flipped ? turn!.Back(blank) : blank;
            var result = front;
            if (s.Flipped)
            {
                receipt = CheckSeating(s,front,removed,number);
                if (receipt.Problem != null)
                    return new StockVerification("Failed",number,heights.Length,Pitch,3*halfDiagonal,Epsilon,removed,0,blank.Volume,
                        passes.ToArray(),[new("cnc-reseat",s.Name+" · "+receipt.Problem)]) { Transfer = receipt, FailedSetup = s.Name };
                // Even a through hole has a defined start plane. Its stop is
                // coincident with that plane, so no material can be removed twice.
                result = new Columns(Enumerable.Repeat(stock.Top,heights.Length).ToArray());
            }
            var failure = Sweep(s,stock,result,s.Flipped ? front : null,passes,ref removed);
            if (failure != null)
                return failure with { Transfer=receipt, FailedSetup=s.Name, Events=number+failure.Events,
                    Findings=failure.Findings.Select(f=>f with { Message=s.Name+" · "+f.Message }).ToArray() };
            var program = s.Program!;
            number += program.Events.Length;
            foreach (var reason in MotionProgram.Replay(s,job.Coverage[side],stock,program.Events))
                findings.Add(new("cnc-motion",s.Name+" · "+reason));
            // Never transfer an invalid first setup. On the final setup keep
            // the independent STEP comparison even if motion replay failed.
            if (findings.Count!=0 && side+1<job.Setups.Length)
                return new StockVerification("Failed",number,heights.Length,Pitch,3*halfDiagonal,Epsilon,removed,0,blank.Volume,
                    passes.ToArray(),findings.ToArray()) { Transfer=receipt, FailedSetup=s.Name };
            if (!s.Flipped) continue;
            // Map both endpoints back to part Z. A full facing pass proves
            // the lower datum. Do not let matching thickness hide a shifted slab.
            for (int k=0;k<heights.Length;k++)
            {
                if (heights[k]+result.Mid[k]>Epsilon && Math.Abs(-result.Mid[k]-turn!.FinishedBottom)>Epsilon)
                {
                    findings.Add(new("cnc-back-face",$"{s.Name} · Back surface misses the finished datum at column {k}."));
                    break;
                }
                // Keep back-side events distinct for part-space gouge witnesses.
                if (-result.Mid[k] > turn!.FinishedBottom+Epsilon && result.Last[k]>0)
                    last[k]=receipt!.FirstEvents+result.Last[k];
                double Join(double a,double b) => turn.FinishedBottom+Math.Max(0,a+b);
                heights[k]=Join(heights[k],result.Mid[k]);
                low[k]=Join(low[k],result.Low[k]);
                high[k]=Join(high[k],result.High[k]);
            }
        }

        // Require each bounded stock cell to lie between nearby STEP heights.
        // Every witness in the 3x3 stencil is within 3 half-diagonals of any point in the cell.
        double minVolume=0,maxVolume=0;
        double bottomAllowance = targetReport.Blank.Bottom-blank.Bottom;
        int unresolved=-1;
        double[]? frontEdge=null, backEdge=null;
        for (int j=0;j<ny;j++)
        for (int i=0;i<nx;i++)
        {
            int k=j*nx+i;
            minVolume += (blank.Top-high[k]+bottomAllowance)*Pitch*Pitch;
            maxVolume += (blank.Top-low[k]+bottomAllowance)*Pitch*Pitch;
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
            if (unresolved >= 0 || low[k] >= min-Epsilon && high[k] <= max+Epsilon) continue;
            // A shallow runout can cross the edge cell between its center and
            // the blank edge. There is no neighboring row outside stock. Sample
            // the STEP in the same three columns, only for the interval test.
            // The center gouge/residual checks above remain unchanged.
            if (j==0 || j==ny-1)
            {
                var edge = j==0
                    ? (frontEdge ??= StepStockTarget.Read(targetReport,nx,1,Pitch,1.0/16))
                    : (backEdge ??= StepStockTarget.Read(targetReport,nx,1,Pitch,ny-1.0/16));
                for(int u=Math.Max(0,i-1);u<=Math.Min(i+1,nx-1);u++)
                {
                    min=Math.Min(min,edge[u]);
                    max=Math.Max(max,edge[u]);
                }
            }
            if (low[k] < min-Epsilon || high[k] > max+Epsilon) unresolved=k;
        }
        var required = blank.Volume-report.StepVolume;
        if (required < minVolume-Epsilon || required > maxVolume+Epsilon)
            findings.Add(new("cnc-volume","STEP removal falls outside the swept volume interval."));
        string status = findings.Count>0 ? "Failed" : unresolved>=0 ? "Inconclusive" : "Verified";
        if (status=="Inconclusive")
            Witness("cnc-unresolved","Cell bounds exceed the local STEP envelope. Refine the grid.",unresolved,unresolved%nx,unresolved/nx);
        surface = new(nx,ny,target,heights);
        return new StockVerification(status,number,heights.Length,Pitch,3*halfDiagonal,Epsilon,removed,minVolume,maxVolume,passes.ToArray(),findings.ToArray()) { Transfer=receipt };

        void Witness(string code,string message,int k,int i,int j)
        {
            if (findings.Any(f => f.Code==code)) return;
            int n=code=="cnc-gouge" ? last[k] : 0;
            if (receipt!=null && n>receipt.FirstEvents)
            {
                n-=receipt.FirstEvents;
                var cut=job.Setups[1].Program!.Events[n-1];
                findings.Add(new(code,$"{turn!.To} · Back cut enters retained material at part XY ({X(i):0.###}, {Y(j):0.###}).",n,cut.Operation,cut.To));
                return;
            }
            var origin=setup.Origin;
            findings.Add(new(code,turn == null ? message : $"{turn.From} frame · "+message,n==0?null:n,
                n==0?null:setup.Program!.Events[n-1].Operation,new(new(X(i)-origin[0],Y(j)-origin[1]),heights[k]-origin[2]),target[k]-origin[2]));
        }

    }

    private StockTransfer CheckSeating(MillingSetup setup, Columns front, double removed,int events)
    {
        var turn = setup.Transfer!;
        double bottom = Bounds.Min.Z;
        var vise = setup.PlateCycle!.Vise!;
        var fixedCells = 0;
        var movingCells = 0;
        var through = 0;
        var runs = new List<OpenRow>();
        double volume = 0;
        var datum = false;
        string? problem = null;
        if (setup.Origin is not [0,0,_] || Math.Abs(setup.Origin[2]+bottom)>Epsilon)
            problem="Re-zero the flipped setup on the raw back face.";
        for (int j=0;j<ny;j++)
        for (int i=0;i<nx;i++)
        {
            var k=j*nx+i;
            double x=X(i), y=-Y(j);
            double z=front.Mid[k];
            volume+=(z-bottom)*Pitch*Pitch;
            if (z<=bottom+Epsilon)
            {
                through++;
                if (i==0 || front.Mid[k-1]>bottom+Epsilon)
                {
                    int end=i+1;
                    while (end<nx && front.Mid[j*nx+end]<=bottom+Epsilon) end++;
                    runs.Add(new(j,i,end-i));
                }
                if (Math.Abs(x-turn.DatumXY.X)<=Pitch/2+Epsilon && Math.Abs(y-turn.DatumXY.Y)<=Pitch/2+Epsilon &&
                    front.High[k]<=bottom+Epsilon) datum=true;
            }
            if (front.High[k]>turn.FinishedTop+Epsilon)
                problem ??= "OP10 left high stock. Finish the seating face before turning.";
            void Support(SoftJaw jaw,ref int count)
            {
                var seat=jaw.Support;
                if (x<seat.X0-Pitch/2 || x>seat.X1+Pitch/2 || y<seat.Y0-Pitch/2 || y>seat.Y1+Pitch/2) return;
                if (Math.Abs(front.Low[k]-turn.FinishedTop)>Epsilon ||
                    Math.Abs(seat.Z1+setup.Origin[2]+turn.FinishedTop)>Epsilon)
                    problem ??= $"{jaw.Name} lacks continuous support at work XY ({x:0.###}, {y:0.###}). Shorten its seat or move the opening.";
                count++;
            }
            Support(vise.Fixed,ref fixedCells);
            Support(vise.Moving,ref movingCells);
        }
        if (!datum) problem ??= $"No through opening at {turn.DatumHole}. Check OP10 and the flip direction.";
        if (fixedCells==0 || movingCells==0) problem ??= "Both jaws must support the faced stock.";
        if (Math.Abs(volume+removed-nx*ny*Pitch*Pitch*(Bounds.Max.Z-bottom)) > 1e-6*Math.Max(1,volume))
            problem ??= "OP10 removal and transferred material do not balance. Recheck the stock and toolpaths.";
        return new(turn,events,removed,volume,through,fixedCells,movingCells,problem,runs.ToArray());
    }

    private StockVerification? Sweep(MillingSetup setup, Blank blank, Columns state, Columns? prior,
        List<StockPass> passes, ref double totalRemoved)
    {
        var origin = setup.Origin;
        var program = setup.Program!;
        var travel = setup.Travel!;
        var cycle = setup.PlateCycle!;
        var heights = state.Mid;
        var low = state.Low;
        var high = state.High;
        var last = state.Last;
        double startVolume = 0;
        int number = 0;
        double halfDiagonal = Pitch/Math.Sqrt(2);
        double removed = totalRemoved;
        var tools = setup.Tools.ToDictionary(t => t.Name);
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
                (m.Kind != "Retract" || number < 2 || program.Events[number-2] is not { Mode:"Feed" } preceding ||
                 preceding.Tool != m.Tool || preceding.To != m.From || m.From.XY != m.To.XY || m.Center != null))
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
            MillPoint Part(MillPoint p) => new(p.X+origin[0],setup.Flipped ? -p.Y-origin[1] : p.Y+origin[1]);
            var path = new MillMove(Part(move.Start),Part(move.End),move.Center is { } c ? Part(c) : null,setup.Flipped ? -move.Sweep : move.Sweep);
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
            if (m.Mode == "Feed" && prior == null) history.Add(stroke);
            for (int j=j0;j<=j1;j++)
            for (int i=i0;i<=i1;i++)
            {
                int k=j*nx+i;
                if (high[k] <= floor && !checkHolder) continue;
                double stop = prior == null ? blank.Bottom : -prior.Mid[k];
                double lowerStop = prior == null ? blank.Bottom : -prior.Low[k];
                double upperStop = prior == null ? blank.Bottom : -prior.High[k];
                if (high[k] <= upperStop+Epsilon) continue;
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
                    if (stroke.Contact(x,y,out _,out var rapid) && heights[k] > Math.Max(stop,rapid)+Epsilon)
                        return Fail("cnc-rapid","Rapid tool envelope intersects remaining stock.",m);
                    continue;
                }
                low[k] = Math.Min(low[k],Math.Max(lowerStop,deepest));
                if (inner.Contact(x,y,out _,out var shallowest))
                    high[k] = Math.Min(high[k],Math.Max(upperStop,shallowest));
                if (heights[k] > floor && stroke.Contact(x,y,out _,out var cut) && cut < heights[k])
                {
                    cut = Math.Max(stop,cut);
                    removed += (heights[k]-cut)*Pitch*Pitch;
                    heights[k]=cut;
                    last[k]=number;
                }
            }
        }

        totalRemoved = removed;
        return null;

        StockVerification Fail(string code,string message,MotionEvent motion) =>
            new("Failed",number,heights.Length,Pitch,3*halfDiagonal,Epsilon,removed,0,blank.Volume,passes.ToArray(),
                [new(code,message,number,motion.Operation,motion.To)]);
    }
}
