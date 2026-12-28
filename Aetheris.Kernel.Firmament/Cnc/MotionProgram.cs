namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Modal changes occur at a pose. Arc centers are absolute work XY, sweeps signed radians.</summary>
public readonly record struct WorkPose(MillPoint XY, double Z);
public sealed record MotionEvent(string Kind, string Mode, string? Operation, string? Feature, string? Tool,
    string? Stage, WorkPose From, WorkPose To, MillPoint? Center = null, double Sweep = 0)
{
    // Keep the process state on the same ordered stream that stock verification consumes.
    public int? Slot { get; init; }
    public CuttingData? Cutting { get; init; }
    public double? FeedMmPerMin { get; init; }

    public double Length => Center is { } c ? From.XY.Distance(c)*Math.Abs(Sweep)
        : double.Hypot(From.XY.Distance(To.XY), From.Z-To.Z);
}

public sealed record MotionProgram(string Setup, MotionEvent[] Events, bool CoverageComplete, string[] Errors)
{
    public bool Ready => CoverageComplete && Errors.Length == 0;

    internal static MotionProgram Build(MillingSetup setup, SetupCoverage coverage, Blank blank)
    {
        var moves = new List<MotionEvent>();
        var tools = setup.Tools.ToDictionary(t => t.Name,StringComparer.Ordinal);
        WorkPose cursor = default;
        string? active = null;
        foreach (var (op,stage) in PassScheduling.Sequence(setup,coverage))
        {
            if (!tools.TryGetValue(stage.Tool,out var tool))
                return new(setup.Name, [], false, [$"{op.Id} · mount {stage.Tool} in {setup.Name}."]);
            long count = stage.Links.Length + (long)stage.Depths.Length * stage.Chains.Sum(c => c.Length);
            if (count + moves.Count + 4 > 250_000)
                return new(setup.Name, [], coverage.Complete, ["Replay exceeds 250,000 events. Increase the milling increments."]);
            if (moves.Count == 0)
            {
                cursor = new(stage.Links[0].Start, setup.ClearanceZ);
                moves.Add(new("Setup","State",null,null,null,null,cursor,cursor));
            }
            if (active != stage.Tool)
            {
                active = stage.Tool;
                State("ToolChange");
            }
            State("Begin");
            int link = 0;
            for (int level = 0; level < stage.Depths.Length; level++)
            for (int chain = 0; chain <= stage.Chains.Length; chain++)
            {
                while (link < stage.Links.Length && stage.Links[link].Level == level && stage.Links[link].BeforeChain == chain)
                {
                    var m = stage.Links[link++];
                    Move(m.Kind, m.Kind is "Traverse" or "Retract" ? "Rapid" : "Feed",
                        new(m.Start,m.StartZ), new(m.End,m.EndZ));
                }
                if (chain == stage.Chains.Length) continue;
                double z = stage.Depths[level];
                foreach (var m in stage.Chains[chain])
                    Move(m.Center == null ? "Line" : "Arc","Feed",new(m.Start,z),new(m.End,z),m.Center,m.Sweep);
            }
            if (link != stage.Links.Length) return new(setup.Name, [], false, [$"{op.Id} has unordered links."]);
            State("End");

            void State(string kind) => Move(kind,"State",cursor,cursor);
            void Move(string kind, string mode, WorkPose from, WorkPose to, MillPoint? center = null, double sweep = 0)
            {
                moves.Add(new(kind,mode,op.Id,op.Feature,stage.Tool,stage.Kind,from,to,center,sweep)
                {
                    Slot = kind == "ToolChange" ? tool.Slot : null,
                    Cutting = kind == "Begin" ? tool.CuttingData : null,
                    FeedMmPerMin = tool.CuttingData?.FeedFor(mode,kind)
                });
                cursor = to;
            }
        }
        var events = moves.ToArray();
        return new(setup.Name, events, coverage.Complete, Replay(setup,coverage,blank,events));
    }

    // Structural replay checks the supplied stream. Stock/fixture collision simulation remains separate.
    public static string[] Replay(MillingSetup setup, SetupCoverage coverage, Blank blank, IReadOnlyList<MotionEvent> events)
    {
        const double tol = 1e-7;
        if (setup.Name != coverage.Setup) return ["Coverage belongs to a different setup."];
        bool Near(double a, double b) => Math.Abs(a-b) < tol;
        bool Same(WorkPose a, WorkPose b) => Near(a.Z,b.Z) && a.XY.Distance(b.XY) < tol;
        if (coverage.Complete && ProcessPlan.CheckOrder(setup,coverage) is { } errorMessage)
            return [errorMessage];
        var tools = setup.Tools.ToDictionary(t => t.Name);
        if (PassScheduling.Check(setup,coverage) is { } scheduleError) return [scheduleError];
        var expected = PassScheduling.Sequence(setup,coverage);
        if (events.Count == 0) return expected.Length == 0 ? [] : ["Missing setup and cutting events."];
        var cursor = events[0].From;
        if (events[0].Kind != "Setup" || events[0].Mode != "State" || !Same(cursor,events[0].To) ||
            events[0] is not { Slot: null, Cutting: null, FeedMmPerMin: null } ||
            !Near(cursor.Z,setup.ClearanceZ)) return ["Start at setup clearance."];
        string? active = null;
        int i = 1;
        foreach (var (op,stage) in expected)
        {
            string error = $"{op.Id} / {stage.Kind}";
            if (!tools.TryGetValue(stage.Tool,out var tool)) return [$"{error} · tool is absent."];
            if (ProcessPlan.CheckTool(setup,op.Kind,stage,tool) is { } issue) return [$"{error} · {issue}"];
            if (active != stage.Tool)
            {
                if (!State("ToolChange")) return [$"{error} · select {stage.Tool} at clearance."];
                active = stage.Tool;
            }
            if (!State("Begin")) return [$"{error} · missing or out-of-order operation, or mismatched cutting data."];
            int first = i;
            double length = 0;
            while (i < events.Count && events[i].Mode != "State")
            {
                var m = events[i++];
                if (!Tagged(m) || !Same(cursor,m.From) || !double.IsFinite(m.Length))
                    return [$"{error} · discontinuity or incorrect feature/tool at event {i}."];
                if (m.Slot != null || m.Cutting != null || m.FeedMmPerMin != tool.CuttingData?.FeedFor(m.Mode,m.Kind))
                    return [$"{error} · unexpected process change or feed at event {i}. Rebuild with the selected cutting data."];
                if (m.Mode == "Rapid")
                {
                    bool valid = m.Kind switch
                    {
                        "Traverse" => Near(cursor.Z,setup.ClearanceZ) && Near(m.To.Z,setup.ClearanceZ),
                        "Retract" => cursor.XY.Distance(m.To.XY) < tol && Near(m.To.Z,setup.ClearanceZ) && m.To.Z >= cursor.Z,
                        _ => false
                    };
                    if (!valid) return [$"{error} · invalid rapid at event {i}."];
                }
                else if (m.Mode != "Feed" || m.Kind is not ("Line" or "Arc" or "Ramp" or "Lead" or "StayDown"
                    or "SideFeed" or "Outside" or "OpenCore" or "Approach" or "Drill" or "Counterbore" or "Countersink" or "BoreRough" or "BoreFinish"))
                    return [$"{error} · unexpected motion mode."];
                if (m.Center is { } center)
                {
                    var a = m.From.XY;
                    double angle = Math.Atan2(a.Y-center.Y,a.X-center.X) + m.Sweep;
                    double r = a.Distance(center);
                    var end = new MillPoint(center.X+r*Math.Cos(angle),center.Y+r*Math.Sin(angle));
                    if (m.Kind != "Arc" || !Near(cursor.Z,m.To.Z) || end.Distance(m.To.XY) > tol)
                        return [$"{error} · arc does not reach the declared end."];
                }
                else if (m.Kind == "Arc" || m.Sweep != 0) return [$"{error} · missing arc center."];
                length += m.Length;
                cursor = m.To;
            }
            int last = i;
            if (!State("End")) return [$"{error} · retract to clearance before ending the pass."];
            if (op.Kind is "Shaft" or "Seat")
            {
                var hole = setup.Holes.Single(h => h.Name == op.Feature);
                var xy = new MillPoint(hole.X,hole.Y);
                bool seat = op.Kind == "Seat";
                var cycle = setup.PlateCycle!;
                var diameter = hole.CutDiameter(stage.Kind, cycle);
                var tip = tool.Cutter.PointAngle is double angle ? diameter/2/Math.Tan(angle*Math.PI/360) : 0;
                var target = seat ? hole.EntryZ-hole.SeatDepth!.Value : hole.EndZ-cycle.Breakthrough-tip;
                if (seat && hole.SinkAngle is double angleDeg)
                {
                    var cutter = tool.Cutter;
                    if (stage.Kind != "Countersink" || cutter.PointAngle != angleDeg ||
                        cutter.TipDiameter is not double flat || flat >= hole.Diameter || cutter.Diameter <= diameter)
                        return [$"{error} · the taper does not span the countersink."];
                    target = hole.EntryZ-(diameter-flat)/(2*Math.Tan(angleDeg*Math.PI/360));
                    diameter = cutter.Diameter;
                }
                if (last-first < 3) return [$"{error} · missing axial motion."];
                var cut = events[last-2];
                if (last-first > 4 || last-first == 4 && events[first].Kind != "Traverse" ||
                    events[last-3].Kind != "Approach" || events[last-1].Kind != "Retract" ||
                    !Same(events[last-3].From,new(xy,setup.ClearanceZ)) ||
                    cut.Kind != stage.Kind || !Same(cut.From,new(xy,hole.EntryZ)) ||
                    !Same(cut.To,new(xy,target)) || !Near(tool.Cutter.Diameter,diameter))
                    return [$"{error} · incorrect {(seat ? "seat depth" : "drill breakthrough")}, diameter or location."];
                if (!seat && cycle.Vise == null && !cycle.Reliefs.Any(r => xy.Distance(r.Center)+diameter/2 < r.Diameter/2-tol &&
                    hole.EndZ-target < r.Depth-tol)) return [$"{error} · blocked exit."];
            }
            if (op.Kind is "Profile" or "Chamfer")
            {
                if (setup.PlateCycle?.Profile?.Support is not { } pad)
                    return [$"{error} · missing bonded support."];
                var arcs = stage.Chains[0].Where(m => m.Center.HasValue).ToArray();
                if (arcs.Length!=4) return [$"{error} · expected four outside corners."];
                var corners = arcs.Select(m=>m.Center!.Value).ToArray();
                // Arc centers bound the straight core. Replay the retained corner radius independently.
                double corner = op.Kind=="Chamfer" ? 0 : arcs.Min(m=>m.Start.Distance(m.Center!.Value))-tool.Cutter.Diameter/2;
                if (corner < -tol) return [$"{error} · outside arc smaller than cutter."];
                if (corner < tol) corner=0;
                var footprint = new PerimeterPlanning.Box(corners.Min(c=>c.X)-corner,corners.Min(c=>c.Y)-corner,
                    corners.Max(c=>c.X)+corner,corners.Max(c=>c.Y)+corner) { Corner=corner };
                if (!footprint.Contains(pad,tol))
                    return [$"{error} · pad extends into the outside cut."];
                var highest = coverage.Operations.SingleOrDefault(o => o.Id == "face/top")?.EndZ ?? blank.Top-setup.Origin[2];
                var entry = setup.Paths[op.PathIndex!.Value].Top;
                if (entry-stage.Depths[^1] > tool.Cutter.FluteLength+tol ||
                    stage.Depths[^1]+tool.Stickout <= highest+tol || stage.Depths[^1] <= blank.Bottom-setup.Origin[2]-pad.Height+tol)
                    return [$"{error} · check cutter reach, holder and pad height."];
                int n = first;
                foreach (var z in stage.Depths)
                foreach (var move in stage.Chains[0])
                {
                    while (n < last && events[n].Kind is not ("Line" or "Arc")) n++;
                    if (n == last || !Same(events[n].From,new(move.Start,z)) || !Same(events[n].To,new(move.End,z)) ||
                        events[n].Center != move.Center || !Near(events[n].Sweep,move.Sweep))
                        return [$"{error} · incorrect perimeter offset, depth or corner."];
                    n++;
                }
            }
            if (op.Kind == "Facing")
            {
                // Every full-width pass covers a Y interval. Their union must span the stock at final Z.
                var left = -blank.Width/2-setup.Origin[0];
                var right = left+blank.Width;
                double edge = -blank.Depth/2-setup.Origin[1], limit = edge+blank.Depth;
                for (int k = first; k < last; k++)
                {
                    var m = events[k];
                    if (m.To.Z < op.EndZ-tol) return [$"{error} · cut below the faced surface."];
                    if (m.Kind != "Line" || !Near(m.To.Z,op.EndZ!.Value) || !Near(m.From.Z,m.To.Z) ||
                        !Near(m.From.XY.Y,m.To.XY.Y) || Math.Min(m.From.XY.X,m.To.XY.X) > left ||
                        Math.Max(m.From.XY.X,m.To.XY.X) < right) continue;
                    if (m.To.XY.Y-tool.Cutter.Diameter/2 > edge+tol) break;
                    edge = Math.Max(edge,m.To.XY.Y+tool.Cutter.Diameter/2);
                }
                if (edge < limit-tol) return [$"{error} · facing leaves a gap at final depth."];
            }
            if (!Near(length,stage.TravelLength) ||
                last-first != stage.Links.Length + stage.Depths.Length * stage.Chains.Sum(c => c.Length))
                return [$"{error} · motion count or travel differs from the planned pass."];

            bool Tagged(MotionEvent m) => m.Operation == op.Id && m.Feature == op.Feature && m.Tool == stage.Tool && m.Stage == stage.Kind;
            bool State(string kind)
            {
                if (i >= events.Count || events[i] is not { Mode:"State" } m || m.Kind != kind ||
                    m.Slot != (kind == "ToolChange" ? tool.Slot : (int?)null) ||
                    m.Cutting != (kind == "Begin" ? tool.CuttingData : null) || m.FeedMmPerMin != null ||
                    !Tagged(m) || !Near(cursor.Z,setup.ClearanceZ) || !Same(cursor,m.From) || !Same(cursor,m.To)) return false;
                i++;
                return true;
            }
        }
        return i == events.Count ? [] : ["Unexpected trailing motion."];
    }
}
