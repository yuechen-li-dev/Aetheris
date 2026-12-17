namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record MachineLimits(string Name, int MinRpm, int MaxRpm, double MaxFeedMmPerMin, int MaxSlot, string Coolant);
public sealed record CuttingData(string Name, string Material, double CutterDiameter, int Rpm, double FeedMmPerMin,
    double EntryMmPerMin, string Coolant)
{
    // Axial drilling and boring use the cutter's working feed once the approach ends.
    internal double? FeedFor(string mode, string kind) => mode != "Feed" ? null :
        kind is "Approach" or "Outside" or "OpenCore" or "Ramp" or "SideFeed" or "Lead" ? EntryMmPerMin : FeedMmPerMin;
}

public sealed record ProcessFinding(string Code, string Message, string? Tool = null);
public sealed record ProcessPass(string Operation, int OrderGroup, string Stage, string Tool, int Slot,
    string? Recipe, string Strategy, bool Eligible, string[] BlockedBy)
{
    public bool Ready => Eligible && BlockedBy.Length == 0;
}

/// <summary>Evaluate the shop's explicit choices against the ordered paths. No fallback
/// substitutions. Coverage and geometric stock verification remain separate evidence.</summary>
public sealed record ProcessPlan(string Setup, ProcessPass[] Passes, ProcessFinding[] Findings, int ToolChanges)
{
    public FeedEstimate? Timing { get; init; }
    public bool Ready => Passes.Length > 0 && Findings.Length == 0 && Passes.All(p => p.Ready);

    internal static ProcessPlan Assess(MillingSetup setup, SetupCoverage coverage, string material)
    {
        var passes = new List<ProcessPass>();
        var findings = new List<ProcessFinding>();
        var machine = setup.Machine;
        if (machine == null)
            findings.Add(new("cnc-machine", $"Select a MachineLimits record in {setup.Name}.machine."));
        if (!coverage.Complete)
            findings.Add(new("cnc-coverage","Resolve the missing or blocked operations in coverage before using this sequence."));
        if (setup.Program is not { Ready: true } && coverage.Complete)
            findings.Add(new("cnc-program","Resolve the motion replay errors before using this sequence."));
        var tools = setup.Tools.ToDictionary(t => t.Name,StringComparer.Ordinal);
        var eligibility = new Dictionary<string,bool>(StringComparer.Ordinal);
        var completed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var op in coverage.Operations)
        {
            if (op.PathIndex is not int index) continue;
            var waiting = op.Requires.Where(r => !completed.Contains(r.Id)).Select(r => r.Id).ToArray();
            bool available = op.Status == "Planned" && waiting.Length == 0;
            foreach (var stage in setup.Paths[index].Stages)
            {
                if (!tools.TryGetValue(stage.Tool,out var tool))
                {
                    findings.Add(new("cnc-tool",$"{op.Id} · Mount {stage.Tool} in {setup.Name}.",stage.Tool));
                    available = false;
                    waiting = [$"{op.Id}/{stage.Kind}"];
                    continue;
                }
                if (!eligibility.TryGetValue(stage.Tool,out var eligible))
                {
                    var before = findings.Count;
                    CheckSettings(tool);
                    eligibility[stage.Tool] = eligible = machine != null && findings.Count == before;
                }
                var problem = CheckTool(setup,op.Kind,stage,tool);
                if (problem != null) findings.Add(new("cnc-tool",$"{op.Id} · {problem}",stage.Tool));
                var strategy = stage.Engagement?.Strategy ?? stage.Kind switch
                {
                    "Wall" => "Contour",
                    "BulkFloor" => "FloorWithWallStock",
                    "Floor" => stage.RestOnly ? "RestContour" : "RasterAndContour",
                    "Face" => "FacingRaster",
                    "Profile" or "Chamfer" => "Perimeter",
                    _ => "Axial"
                };
                passes.Add(new(op.Id,op.OrderGroup,stage.Kind,tool.Name,tool.Slot,tool.CuttingData?.Name,
                    strategy, op.Status == "Planned" && eligible && problem == null, waiting));
                if (available && !passes[^1].Ready)
                {
                    available = false;
                    waiting = [$"{op.Id}/{stage.Kind}"];
                }
            }
            if (available) completed.Add(op.Id);
        }
        // Eligibility propagates over the canonical dependency graph. Report passes
        // in execution order so each record matches the corresponding replay span.
        var ordered = setup.ScheduledPasses is { } order ? order.Select(i => passes[i]).ToArray() : passes.ToArray();
        return new(setup.Name,ordered,findings.ToArray(),setup.Program?.Events.Count(m => m.Kind == "ToolChange") ?? 0)
        {
            Timing = setup.Program is { Ready: true } program ? FeedEstimate.Measure(program.Events) : null
        };

        void CheckSettings(CncAssembly tool)
        {
            void Reject(string code,string reason) => findings.Add(new(code,$"{tool.Name} · {reason}",tool.Name));
            if (machine != null && tool.Slot > machine.MaxSlot)
                Reject("cnc-slot",$"Assigned to T{tool.Slot}. {machine.Name} has {machine.MaxSlot} slots. Choose a compatible machine or revise the tool assignments.");
            if (tool.CuttingData is not { } data)
            {
                Reject("cnc-cutting-data",$"Set cuttingData to a CuttingData record for {tool.Cutter.Name} in {material}.");
                return;
            }
            if (data.Material != material)
                Reject("cnc-material",$"{data.Name} specifies {data.Material}. Select cutting data for {material}.");
            if (Math.Abs(data.CutterDiameter-tool.Cutter.Diameter) > 1e-7)
                Reject("cnc-diameter",$"{data.Name} specifies Ø{data.CutterDiameter} mm. Select data for Ø{tool.Cutter.Diameter} mm.");
            if (data.EntryMmPerMin > data.FeedMmPerMin)
                Reject("cnc-entry",$"Reduce {data.Name}.entryMmPerMin to at most the working feed of {data.FeedMmPerMin} mm/min.");
            if (machine == null) return;
            if (data.Rpm < machine.MinRpm || data.Rpm > machine.MaxRpm)
                Reject("cnc-spindle",$"{data.Name} requests {data.Rpm} rpm. Choose a value within {machine.MinRpm}–{machine.MaxRpm} on {machine.Name}.");
            if (Math.Max(data.FeedMmPerMin,data.EntryMmPerMin) > machine.MaxFeedMmPerMin)
                Reject("cnc-feed",$"Limit {data.Name} working and entry feeds to {machine.MaxFeedMmPerMin} mm/min on {machine.Name}.");
            if (data.Coolant != "Off" && machine.Coolant != data.Coolant)
                Reject("cnc-coolant",$"Select compatible cutting data or a machine supporting {data.Coolant} coolant.");
        }
    }

    internal static string? CheckTool(MillingSetup setup, string operationKind, MillStage stage, CncAssembly tool)
    {
        var cycle = setup.PlateCycle;
        (string? name,string kind) = stage.Kind switch
        {
            "Face" => (cycle?.Facing.Tool,"FlatEndMill"),
            "Rough" when operationKind == "Island" => (setup.IslandRoughing?.Tool ?? setup.Roughing.Tool,"FlatEndMill"),
            "BulkFloor" when operationKind == "Island" => (setup.IslandFloor?.Tool,"FlatEndMill"),
            "Rough" => (setup.Roughing.Tool,"FlatEndMill"),
            "Wall" or "Floor" => (setup.Finishing.Tool,"FlatEndMill"),
            "Profile" => (cycle?.Profile?.Perimeter.Tool,"FlatEndMill"),
            "Chamfer" or "Countersink" => (cycle?.Profile?.Chamfer,"ChamferMill"),
            "Drill" or "Counterbore" => (PlatePlanning.Match(setup,stage.Kind,stage.Diameter),stage.Kind),
            "BoreRough" => (cycle?.Profile?.BoreDrill,"Drill"),
            "BoreFinish" => (cycle?.Profile?.BoreFinish,"BoringTool"),
            _ => (null,"supported tool")
        };
        return name == tool.Name && tool.Cutter.Kind == kind && Math.Abs(stage.Diameter-tool.Cutter.Diameter) <= 1e-7
            ? null : $"Rebuild {stage.Kind} with the selected {kind} assembly {name} and its actual diameter.";
    }

    // Confirm the coverage scheduler's deterministic breadth-first order on replay,
    // even if a consumer has rearranged the supplied paths and events together.
    internal static string? CheckOrder(MillingSetup setup, SetupCoverage coverage)
    {
        var groups = new Dictionary<string,int>(StringComparer.Ordinal);
        var paths = new HashSet<int>();
        int group = 0;
        string? previous = null;
        foreach (var op in coverage.Operations)
        {
            int expected = 1;
            foreach (var parent in op.Requires)
            {
                if (!groups.TryGetValue(parent.Id,out var rank)) return $"Plan {parent.Id} before {op.Id}.";
                expected = Math.Max(expected,rank+1);
            }
            if (op.OrderGroup != expected || expected < group ||
                expected == group && string.CompareOrdinal(previous,op.Id) >= 0 || !groups.TryAdd(op.Id,expected))
                return $"Restore dependency order and ordinal operation IDs at {op.Id}.";
            if (op.PathIndex is not int index || (uint)index >= setup.Paths.Length || !paths.Add(index) ||
                setup.Paths[index].Feature != (op.Feature ?? op.Id) || setup.Paths[index].Kind != op.Kind ||
                setup.Paths[index].Stages.Length == 0)
                return $"Provide one matching path for {op.Id}.";
            previous = op.Id;
            group = expected;
        }
        return paths.Count == setup.Paths.Length ? null : "Remove orphaned paths or restore the missing operation.";
    }
}
