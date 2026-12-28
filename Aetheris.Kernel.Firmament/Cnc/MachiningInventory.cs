using Aetheris.Kernel.Firmament.Materializer;
using static Aetheris.Kernel.Firmament.Materializer.PrismaticSectionStackCompiler;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Zero-based indices into the normalized removal report. Shares of a region sum to its volume.</summary>
public sealed record RegionShare(int Band, int Region, double Volume);
public sealed record OperationDependency(string Id, string Reason);
public sealed record MachiningOperation(string Id, string Kind, string? Feature, double? EntryZ, double? EndZ,
    RegionShare[] Shares, OperationDependency[] Requires, int OrderGroup, string Status,
    int? PathIndex, string[] BlockedBy, string Reason, string Remedy)
{
    public double? FinishVolume { get; init; }
    public double? Volume => Shares.Length == 0 ? FinishVolume : Shares.Sum(s => s.Volume);
}

public sealed record SetupCoverage(string Setup, MachiningOperation[] Operations, double RequiredVolume,
    double PostStackDifference)
{
    public int Planned => Operations.Count(o => o.Status == "Planned");
    public int Missing => Operations.Count(o => o.Status == "Missing");
    public int Blocked => Operations.Count(o => o.Status == "Blocked");
    public bool Complete => Planned == Operations.Length;
    public double PathVolume => Operations.Where(o => o.PathIndex.HasValue).Sum(o => o.Volume ?? 0);
}

/// <summary>Build the manufacturing inventory before tool selection. Evaluate the same graph
/// independently for each alternative setup. No implicit transfer of stock between setups.</summary>
internal sealed class MachiningInventory(RemovalReport report)
{
    private sealed class Work(string id, string kind, string? feature, double? top, double? bottom)
    {
        internal readonly string Id = id;
        internal readonly string Kind = kind;
        internal readonly string? Feature = feature;
        internal readonly double? Top = top;
        internal readonly double? Bottom = bottom;
        internal readonly List<RegionShare> Shares = [];
        internal readonly Dictionary<string,string> Parents = new(StringComparer.Ordinal);
        internal string? Problem;
        internal string? Target;
    }

    private readonly Dictionary<string,Work> work = new(StringComparer.Ordinal);

    internal static MachiningInventory Derive(RemovalReport report)
    {
        var inventory = new MachiningInventory(report);
        inventory.Collect();
        inventory.Dependencies();
        return inventory;
    }

    private Work Add(string id, string kind, string? owner, double? top, double? bottom)
    {
        if (!work.TryGetValue(id, out var item))
            work.Add(id, item = new(id,kind,owner,top,bottom));
        return item;
    }

    private void Collect()
    {
        var owners = report.Features.SelectMany(f => f.Operations.Select(op => (op,f)))
            .ToDictionary(pair => pair.op, pair => pair.f, StringComparer.Ordinal);
        for (int b = 0; b < report.Bands.Length; b++)
        {
            var band = report.Bands[b];
            for (int r = 0; r < band.Regions.Length; r++)
            {
                var region = band.Regions[r];
                double depth = band.To - band.From, volume = region.Area * depth;
                var features = region.Boundaries.Select(x => owners.GetValueOrDefault(x.Operation)).Distinct().ToArray();
                if (region.Kind == "Layer" && (b == 0 || b == report.Bands.Length-1) &&
                    Close(region.Area, report.Blank.Width * report.Blank.Depth))
                {
                    var face = Add(b == 0 ? "face/top" : "face/bottom", "Facing", null, band.To, band.From);
                    face.Shares.Add(new(b,r,volume));
                    if (b != 0) face.Problem = "The bottom allowance is underneath the retained part.";
                }
                else if (features is [Obligation f] && region.Boundaries.Length == 1)
                {
                    string kind = (region.Kind, f.Kind) switch
                    {
                        ("Exterior","Base") => "Profile",
                        ("Exterior","Boss") => "Island",
                        ("Pocket","Pocket") => "Pocket",
                        ("Hole","Shaft" or "Counterbore" or "Countersink") => "Shaft",
                        _ => "Unresolved"
                    };
                    var item = Add($"{kind}/{f.Name}",kind,f.Name,f.To,f.From);
                    if (kind == "Shaft" && f.SinkAngle != null)
                    {
                        if (region.ConicalVolume > 0)
                        {
                            var seat = Add($"Seat/{f.Name}", "Seat", f.Name, f.To, f.To - f.SeatDepth);
                            seat.Shares.Add(new(b,r,region.ConicalVolume));
                            seat.Parents[item.Id] = "Drill the core before cutting the cone";
                        }
                    }
                    else if (kind == "Shaft" && f.SeatDepth is double seatDepth && f.Diameter is double diameter &&
                        // Slabs are split at the exact seat plane. Another feature can end
                        // one ULP below it, where the material still contains only the core.
                        band.From >= f.To - seatDepth)
                    {
                        // The upper disk contains both the through core and the annular seat.
                        // Assign the core once along the full shaft, irrespective of other slab breaks.
                        var core = Math.PI * diameter * diameter / 4 * depth;
                        if (core > volume || !Close(region.Area, Math.PI * Math.Pow(f.SeatDiameter!.Value / 2,2)))
                            item.Problem = "The seat does not match an isolated cylindrical section.";
                        else
                        {
                            var seat = Add($"Seat/{f.Name}", "Seat", f.Name, f.To, f.To - seatDepth);
                            seat.Shares.Add(new(b,r,volume-core));
                            seat.Parents[item.Id] = "Core first under the shaft-first policy";
                            volume = core;
                        }
                    }
                    item.Shares.Add(new(b,r,volume));
                }
                else
                {
                    var item = Add($"region/{b}/{r}", "Unresolved", null, band.To, band.From);
                    item.Shares.Add(new(b,r,volume));
                    item.Problem = "This removal region has shared or unrecognized boundaries.";
                }
            }
        }

        // A disappearing boundary must not make an authored cut look fulfilled. A base
        // that already matches the blank legitimately needs no outside profile.
        foreach (var feature in report.Features.Where(f => f.Kind != "Base"))
        {
            if (!work.Values.Any(w => w.Feature == feature.Name))
                Add($"unmapped/{feature.Name}", "Unresolved", feature.Name, feature.To, feature.From)
                    .Problem = "No isolated removal region for this feature.";
            if (feature.SeatDepth != null && !work.ContainsKey($"Seat/{feature.Name}"))
                Add($"Seat/{feature.Name}", "Seat", feature.Name, feature.To, feature.To - feature.SeatDepth)
                    .Problem = "No separate seat region was recovered.";
        }
        foreach (var finish in report.OutsideStack)
        {
            var item = Add($"finish/{finish.Name}",finish.Kind,finish.Name,null,null);
            item.Target = finish.Target;
        }
        // A scalar delta is evidence of unresolved work, never proof of a specific shape.
        if (report.OutsideStack.Length == 0 &&
            Math.Abs(report.ResidualVolume) > Math.Max(report.StepErrorBound ?? 0,1e-6))
            Add("unmapped/step-difference","Unresolved",null,null,null).Problem = "Compose and final STEP volumes disagree.";
        if (!Close(work.Values.Sum(w => w.Shares.Sum(s => s.Volume)), report.RemovalVolume))
            Add("unmapped/balance","Unresolved",null,null,null).Problem = "Region shares do not balance the Compose removal.";
    }

    private static bool Close(double a, double b) => Math.Abs(a-b) <= 1e-8 + 1e-10*Math.Abs(b);

    private void Dependencies()
    {
        var byRegion = work.Values.SelectMany(w => w.Shares.Select(s => (s.Band,s.Region,Owner:w)))
            .ToLookup(t => (t.Band,t.Region), t => t.Owner);
        foreach (var w in work.Values)
        {
            if (w.Kind == "Facing") continue; // The underside requires a different setup regardless of top-side cuts.
            if (w.Kind == "Seat") continue; // The core already requires its entry surface.
            if (w.Id.StartsWith("finish/", StringComparison.Ordinal))
            {
                var parents = report.Features.Where(f => f.Profile != null &&
                    (w.Target == f.Profile || w.Target?.StartsWith(f.Profile + ".",StringComparison.Ordinal) == true));
                foreach (var feature in parents)
                foreach (var owner in work.Values.Where(o => o.Feature == feature.Name && o.Shares.Count > 0))
                    w.Parents[owner.Id] = "Establish the target boundary before finishing";
                continue;
            }
            foreach (var share in w.Shares)
            {
                var band = report.Bands[share.Band];
                if (share.Band == 0 || band.To != w.Top) continue;
                var current = band.Regions[share.Region];
                var above = report.Bands[share.Band-1];
                double exposed = 0;
                for (int i = 0; i < above.Regions.Length; i++)
                {
                    var upper = above.Regions[i];
                    var overlap = ProfileArrangementBuilder.Intersection("XY", [[current.Region],[upper.Region]], "cam-entry");
                    if (overlap.Arrangement.Diagnostics.Count != 0)
                    {
                        w.Problem = "The entry overlap could not be resolved.";
                        continue;
                    }
                    var area = overlap.MaterialRegions.Sum(Area);
                    if (area <= 1e-10) continue;
                    exposed += area;
                    foreach (var parent in byRegion[(share.Band-1,i)])
                        if (parent != w) w.Parents[parent.Id] = "Expose the entry from +Z";
                }
                if (!Close(exposed,current.Area))
                    w.Problem = "Retained material or an unresolved boundary obstructs the entry from +Z.";
            }
        }
    }

    // The cores drilled before the flip take their share of the bottom
    // allowance. Facing that same material again would double-count it.
    private double ExtraCore(Obligation hole) =>
        (hole.From-report.Blank.Bottom)*Math.PI*Math.Pow(hole.Diameter!.Value/2,2);

    private double BackFace => report.Bands[^1].Volume -
        report.Features.Where(f=>f.SeatDiameter.HasValue).Sum(ExtraCore);

    internal WorkBand[] SplitBands(FlipRegistration turn,bool back,double origin)
    {
        var bands = new List<WorkBand>();
        if (back) bands.Add(new(-report.Blank.Bottom-origin,-turn.FinishedBottom-origin,BackFace));
        else bands.Add(new(turn.FinishedTop-origin,report.Blank.Top-origin,report.Bands[0].Volume));
        var holes = report.Features.Where(h => h.Diameter.HasValue && back == (h.SeatDiameter == null)).ToArray();
        foreach (var band in report.Bands.Skip(1).SkipLast(1))
        {
            var volume = band.Regions.Where(r => r.Boundaries.Any(b => holes.Any(h => h.Operations.Contains(b.Operation))))
                .Sum(r => r.Area*(band.To-band.From)+r.ConicalVolume);
            bands.Add(back ? new(-band.To-origin,-band.From-origin,volume) : new(band.From-origin,band.To-origin,volume));
        }
        if (!back) bands.Add(new(report.Blank.Bottom-origin,turn.FinishedBottom-origin,holes.Sum(ExtraCore)));
        return bands.OrderByDescending(b=>b.To).ToArray();
    }

    internal SetupCoverage Assess(MillingSetup setup)
    {
        var ordered = new Dictionary<string,MachiningOperation>(StringComparer.Ordinal);
        var pending = work.Values.OrderBy(w => w.Id,StringComparer.Ordinal).ToList();
        if (setup.Transfer != null)
            pending.RemoveAll(w => w.Kind == "Facing" ? (w.Id=="face/bottom") != setup.Flipped :
                w.Kind is "Shaft" or "Seat" && !setup.Holes.Any(h=>h.Name==w.Feature));
        var dependencies = pending.ToDictionary(w => w, w => new Dictionary<string,string>(w.Parents));
        if (setup.Flipped)
            foreach (var shaft in pending.Where(w=>w.Kind=="Shaft"))
            {
                dependencies[shaft].Remove("face/top");
                dependencies[shaft]["face/bottom"]="Expose the back face after turning";
            }
        // Preserve the surrounding stock until all interior machining is complete.
        if (setup.PlateCycle?.Profile != null)
            foreach (var profile in pending.Where(w => w.Kind == "Profile"))
            foreach (var cut in pending.Where(w => w.Kind is "Pocket" or "Shaft" or "Seat"))
                dependencies[profile][cut.Id] = "Finish internal cuts before profiling the bonded part";
        int group = 0;
        while (pending.Count > 0)
        {
            group++;
            var next = pending.Where(w => dependencies[w].Keys.All(ordered.ContainsKey)).ToArray();
            bool cycle = next.Length == 0;
            if (cycle) next = pending.ToArray();
            foreach (var w in next)
            {
                pending.Remove(w);
                var parents = dependencies[w].OrderBy(p => p.Key,StringComparer.Ordinal)
                    .Select(p => new OperationDependency(p.Key,p.Value)).ToArray();
                var blockers = parents.Where(p => !ordered.TryGetValue(p.Id,out var previous) || previous.Status != "Planned")
                    .Select(p => p.Id).ToArray();
                int index = Array.FindIndex(setup.Paths,p => p.Feature == (w.Feature ?? w.Id) && p.Kind == w.Kind);
                var path = index < 0 ? null : setup.Paths[index];
                bool hasPath = path is { Refusal: null, Stages.Length: > 0 };
                var problem = setup.Flipped && w.Id=="face/bottom" ? null : w.Problem;
                var issue = cycle ? "Cyclic or unknown prerequisite." : problem ?? path?.Refusal;
                var status = issue != null ? "Blocked" : !hasPath ? "Missing" : blockers.Length > 0 ? "Blocked" : "Planned";
                var (reason, remedy) = issue != null
                    ? (issue, w.Id == "face/bottom" ? "Plan a second setup for the underside or supply stock with a finished base."
                        : path?.Refusal != null ? "Revise the tool or policy and rebuild." : "Review the region, support and setup direction.")
                    : !hasPath ? Missing(w,setup)
                    : blockers.Length > 0 ? ("The path assumes an exposed entry.", "Resolve the prerequisites before using this path.")
                    : ("Path and prerequisites are present.", "Verify the complete setup before posting.");
                var top = w.Top;
                var bottom = w.Bottom;
                var shares = w.Shares.ToArray();
                if (setup.Flipped)
                {
                    (top,bottom)=(-bottom,-top);
                    if (w.Id=="face/bottom") shares=[shares.Single() with { Volume=BackFace }];
                }
                else if (setup.Transfer != null && w.Kind=="Shaft")
                {
                    bottom=report.Blank.Bottom;
                    shares=[..shares,new(report.Bands.Length-1,0,ExtraCore(report.Features.Single(h=>h.Name==w.Feature)))];
                }
                ordered.Add(w.Id,new(w.Id,w.Kind,w.Feature,top-setup.Origin[2],bottom-setup.Origin[2],
                    shares,parents,group,status,hasPath ? index : null,blockers,reason,remedy)
                    { FinishVolume = path?.FinishVolume });
            }
        }
        return new(setup.Name,ordered.Values.ToArray(),setup.Transfer == null ? report.Blank.Volume-report.StepVolume :
            ordered.Values.Sum(o=>o.Volume ?? 0),report.ResidualVolume);
    }

    private static (string,string) Missing(Work w, MillingSetup setup)
    {
        return w.Kind switch
        {
            "Facing" => ("The blank extends above the part.", "Plan facing or declare the actual pre-faced stock."),
            "Profile" => ("No outside profile path.", "Plan the outline and specify how the part stays supported through release."),
            "Seat" => ("The recessed entry has no path.", "Plan the annular recess after the shaft and check seat depth."),
            "Shaft" when setup.Holes.Any(h => h.Name == w.Feature && h.MatchingDrills.Length > 0) =>
                ("A diameter match supplies no drilling motion.", "Plan drilling and check reach and exit clearance."),
            "Shaft" => ("No matching drill or bore path.", "Choose a suitable hole process and verify size, finish and exit clearance."),
            _ when w.Id.StartsWith("finish/", StringComparison.Ordinal) =>
                ($"No finishing path for {w.Target ?? w.Feature}.", "Plan the edge finish on the established boundary."),
            _ => ("No path for this removal.", "Review the boundary and choose a supported operation.")
        };
    }
}
