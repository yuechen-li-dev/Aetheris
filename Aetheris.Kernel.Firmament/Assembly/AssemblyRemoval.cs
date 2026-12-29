using Aetheris.Kernel.Core.Judgment;
using Aetheris.Semantics;
using static Aetheris.Kernel.Firmament.Assembly.AssemblyPullSweep;

namespace Aetheris.Kernel.Firmament.Assembly;

public sealed record AssemblyPull(string Path, string Direction)
{
    public AssemblyDriveTool? Tool { get; init; }
    public AssemblyToolSearch? Inventory { get; init; }
    public IReadOnlyList<string> Requires { get; init; } = [];
}
public sealed record AssemblyPlanRequest(string Name, string Base, bool Required, IReadOnlyList<AssemblyPull> Prefix,
    SemanticSourceSpan? SourceSpan = null)
{
    public bool FlexibleOrder { get; init; }
    public string? Gravity { get; init; }
}
public sealed record AssemblyOrderChange(string MovedFirst, string Deferred, string Reason, AssemblyToolCheck? PreviousCheck);
public sealed record AssemblyBlock(string Part, string Direction, string Obstacle);
public sealed record AssemblyRemovalStep(string Id, string Path, string Direction, double[] OffsetMm);
public sealed record AssemblyRemovalResult(string Status, string Base, string Message,
    IReadOnlyList<AssemblyRemovalStep> Steps, IReadOnlyList<AssemblyBlock> Blocks)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<AssemblyToolCheck>? ToolChecks { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<AssemblyOrderChange>? OrderChanges { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AssemblySupportReport? Support { get; init; }
}

/// <summary>Rigid parts and straight principal-axis translations. Removing a
/// support can invalidate a later step, so support-aware plans can revisit choices.
/// Assembly is the exact time reversal of the removal sequence.</summary>
public static class AssemblyRemoval
{
    internal static readonly string[] Directions = ["+X","-X","+Y","-Y","+Z","-Z"];
    private sealed record Move(Part Part, int Direction);
    private sealed record Failure(string Status, string Message, AssemblyToolCheck? Tool = null,
        AssemblySupportCheck? Support = null, AssemblyBlock[]? Blocks = null);
    private sealed record Choice(Move Move, Part? Obstacle, double Score, AssemblyToolCheck? Check = null,
        AssemblySupportCheck? Support = null)
    {
        internal bool Feasible => Obstacle == null && (Check == null || Check.Status == "Clear") &&
            (Support == null || Support.Status == "Clear");
        internal string? Blocker => Obstacle?.Item.Path ?? (Support is { Status: not "Clear" } ? Support.Part : Check?.Obstacle);
        internal string Reason => Support is { Status: not "Clear" } ? Support.Message : Check?.Message ?? $"Blocked by {Blocker}.";
    }

    /// <summary>Bound opportunistic planning to small, unposed viewer builds. Authored
    /// plans are always evaluated by the compiler, including on larger assemblies.</summary>
    public static AssemblyDisplayMeshDocument PrepareViewer(AssemblyDisplayMeshDocument mesh)
    {
        if (mesh.RemovalPlan != null || mesh.Occurrences.Count(o => o.DefinitionId != null) is < 2 or > 16 ||
            mesh.Definitions.Any(d => d.Prism != null) || mesh.Definitions.Sum(d => (long)d.Indices.Length) > 150_000)
            return mesh;
        return mesh with { RemovalPlan = Plan(mesh) };
    }

    public static AssemblyRemovalResult Plan(AssemblyDisplayMeshDocument document, AssemblyPlanRequest? request = null)
    {
        string anchor = request?.Base ?? "";
        var blocks = new List<AssemblyBlock>();
        var checks = new List<AssemblyToolCheck>();
        bool mechanical = request?.Gravity != null || request?.Prefix.Any(p => p.Requires.Count > 0) == true;
        var states = new List<AssemblySupportCheck>();
        AssemblySupportCheck? failure = null;
        AssemblySupportReport? Report() => mechanical ? new(request?.Gravity,states,failure) : null;
        AssemblyRemovalResult Stop(string message, string status = "Unresolved") => new(status, anchor, message, [], blocks)
            { ToolChecks = checks.Count == 0 ? null : checks, Support = Report() };
        var items = document.Occurrences.Where(o => o.DefinitionId != null).OrderBy(o => o.Path, StringComparer.Ordinal).ToArray();
        if (items.Length is < 2 or > 48) return Stop("Check a rigid assembly with 2 to 48 separate part occurrences.");
        if (request != null && (!items.Any(i => i.Path == anchor) || request.Prefix.Count >= items.Length))
            return Stop("Choose a valid fixed base and leave it in place.");
        var definitions = document.Definitions.ToDictionary(d => d.Id);
        if (items.Any(o => !definitions.ContainsKey(o.DefinitionId!)) ||
            items.Sum(o => (long)definitions[o.DefinitionId!].Indices.Length) > 3 * 180_000)
            return Stop("Check a smaller assembly with complete geometry and at most 180,000 triangles.");
        try
        {
            var parts = items.Select(o => new Part(o, definitions[o.DefinitionId!])).ToArray();
            var remaining = parts.ToList();
            var pending = request?.Prefix.ToList() ?? [];
            if (pending.Any(p => p.Path == anchor || !parts.Any(o => o.Item.Path == p.Path) ||
                    !Directions.Contains(p.Direction) || p.Tool != null && p.Inventory != null) ||
                pending.Select(p => p.Path).Distinct().Count() != pending.Count)
                return Stop("Specify each non-base part once with a signed axis and at most one tool or inventory.");
            var changes = new List<AssemblyOrderChange>();
            var budget = new Budget();
            if (pending.Any(p => p.Requires.Distinct().Count() != p.Requires.Count ||
                p.Requires.Any(r => r == p.Path || !parts.Any(o => o.Item.Path == r))))
                return Stop("List distinct required parts in this assembly, excluding the part being removed.");
            AssemblySupport? support = null;
            if (request?.Gravity is { } gravity)
            {
                int down = Array.IndexOf(Directions,gravity);
                if (down < 0) return Stop("Gravity must be a signed world axis.");
                support = new(parts,anchor,down,budget);
                if (support.Check(remaining,null) is { } initial)
                {
                    if (initial.Status != "Clear")
                    {
                        failure = initial;
                        return Stop(initial.Message,initial.Status);
                    }
                    states.Add(initial);
                }
            }
            AssemblySupportCheck? After(Part removed)
            {
                var path = removed.Item.Path;
                var dependent = pending.FirstOrDefault(p => p.Requires.Contains(path));
                return dependent == null ? support?.Check(remaining,removed) :
                    new(path,"Blocked",dependent.Path,[path],null,
                        $"{dependent.Path} requires {path} to stay installed. Check the removal order and access to {dependent.Path}.");
            }
            var moves = new List<Move>();
            var masks = new Dictionary<(Part,Part,int),int>();
            var extent = Enumerable.Range(0,3).Select(k => parts.Max(p => p.High[k]) - parts.Min(p => p.Low[k])).ToArray();
            double scale = extent.Max();
            if (scale < 1e-5 || !double.IsFinite(scale)) return Stop("Assembly extent is outside the supported range.");

            bool Stops(Part a, Part b, int d)
            {
                int axis = d/2;
                if (!masks.TryGetValue((a,b,axis), out int mask))
                {
                    mask = Blocked(a,b,axis,budget);
                    masks[(a,b,axis)] = mask;
                    masks[(b,a,axis)] = (mask >> 1) | ((mask & 1) << 1);
                }
                return (mask & (1 << (d%2))) != 0;
            }

            List<Choice> ListedChoices()
            {
                var candidates = new List<Choice>();
                // Only the explicitly listed steps can trade places. A clear first
                // choice dominates every repair, so don't spend its budget on later pulls.
                foreach (var pull in pending)
                {
                    var part = remaining.Single(o => o.Item.Path == pull.Path);
                    int d = Array.IndexOf(Directions, pull.Direction);
                    var obstacle = remaining.FirstOrDefault(o => o != part && Stops(part,o,d));
                    AssemblyToolCheck? check = null;
                    var bearing = obstacle == null ? After(part) : null;
                    if (obstacle == null && (bearing == null || bearing.Status == "Clear"))
                    {
                        check = pull.Inventory?.Choose(part, d, remaining, budget) ??
                            (pull.Tool is { } tool ? AssemblyToolAccess.Check(tool, part, d, remaining, budget) : null);
                        if (check?.Witness is { } witness)
                            check = check with { Witness = witness with { RemovedIds = moves.Select(m => m.Part.Item.Id).ToArray() } };
                    }
                    bool unlocks = candidates.FirstOrDefault()?.Blocker == pull.Path;
                    var choice = new Choice(new(part,d), obstacle, pending.Count - candidates.Count +
                        (unlocks ? pending.Count : 0), check, bearing);
                    candidates.Add(choice);
                    // A seat mismatch cannot be repaired by moving another part.
                    if (request?.FlexibleOrder != true || (candidates.Count == 1 && check?.Status == "Unresolved") ||
                        (!mechanical && choice.Feasible && (candidates.Count == 1 || unlocks))) break;
                }
                return candidates;
            }

            List<Choice> AutomaticChoices()
            {
                var candidates = new List<Choice>();
                foreach (var part in remaining)
                {
                    if (part.Item.Path == anchor) continue;
                    var bearing = After(part);
                    for (int d = 0; d < 6; d++)
                    {
                        var obstacle = remaining.FirstOrDefault(o => o != part && Stops(part,o,d));
                        if (obstacle != null && moves.Count == 0)
                            blocks.Add(new(part.Item.Path, Directions[d], obstacle.Item.Path));
                        // Prefer short escapes on the thinnest axis, retain larger members as
                        // supports, and avoid changing approach side when equally accessible.
                        double diameter = Enumerable.Range(0,3).Max(k => part.High[k]-part.Low[k]);
                        double score = 3 - extent[d/2]/scale - diameter/scale
                            + (moves.LastOrDefault()?.Direction == d ? 0.15 : 0) + (d%2 == 0 ? 0.01 : 0);
                        candidates.Add(new(new(part,d), obstacle, score, Support: obstacle == null ? bearing : null));
                    }
                }
                return candidates;
            }

            Failure Explain(List<Choice> candidates, AssemblyPull? forced)
            {
                var first = forced == null ? candidates.FirstOrDefault(c => c.Support != null) ?? candidates[0] : candidates[0];
                if (first.Support is { Status: not "Clear" } lost)
                    return new(lost.Status,lost.Message,Support: lost);
                if (first.Check is { } failed)
                {
                    var blocker = candidates.FirstOrDefault(c => c.Move.Part.Item.Path == failed.Obstacle);
                    var hint = blocker != null ? $" {failed.Obstacle} cannot go first. {blocker.Reason}" :
                        failed.Obstacle != null && pending.Any(p => p.Path == failed.Obstacle)
                            ? $" Move {failed.Obstacle} earlier or allow order: Flexible." : "";
                    var cause = blocker?.Support is { Status: not "Clear" } dependency ? dependency : null;
                    return new(cause?.Status ?? failed.Status,failed.Message + hint,
                        failed with { Message = failed.Message + hint },cause);
                }
                var stops = new List<AssemblyBlock>();
                if (forced == null)
                    stops.AddRange(candidates.Select(c => new AssemblyBlock(c.Move.Part.Item.Path,
                        Directions[c.Move.Direction], c.Obstacle!.Item.Path)));
                int other = -1;
                for (int d = 0; d < Directions.Length; d++)
                {
                    var obstacle = remaining.FirstOrDefault(o => o != first.Move.Part && Stops(first.Move.Part,o,d));
                    if (obstacle == null && other < 0) other = d;
                    if (forced != null && obstacle != null)
                        stops.Add(new(first.Move.Part.Item.Path, Directions[d], obstacle.Item.Path));
                }
                string fix = other >= 0 ? $"Try {Directions[other]}." : forced != null ?
                    "Remove the obstruction first or change the base." :
                    "No remaining single part has a straight principal-axis exit. Check the base, rotating moves or subassemblies.";
                return new("Blocked",$"{first.Move.Part.Item.Path} cannot leave along {Directions[first.Move.Direction]}: " +
                    $"{first.Obstacle!.Item.Path} blocks it. {fix}", Blocks: stops.ToArray());
            }

            // Parked parts leave the workspace. The remaining set determines
            // all future feasibility, even if the order used to reach it differs.
            var bits = parts.Select((part,i) => (part,bit: 1UL << i)).ToDictionary(p => p.part,p => p.bit);
            var dead = new Dictionary<ulong,Failure>();
            int visited = 0;
            Failure? Search(ulong removed)
            {
                if (remaining.Count == 1) return null;
                if (dead.TryGetValue(removed,out var known)) return known;
                if (++visited > 256) throw new Unresolved("Support search reached 256 states. Specify more of the removal order.");
                var forced = pending.FirstOrDefault();
                var candidates = forced == null ? AutomaticChoices() : ListedChoices();
                var tried = new HashSet<Part>();
                Failure? rejected = null;
                while (true)
                {
                    var options = candidates.Select((c,i) => new JudgmentCandidate<int>(
                        c.Move.Part.Item.Path + " " + Directions[c.Move.Direction], _ => c.Feasible && !tried.Contains(c.Move.Part),
                        _ => c.Score, _ => c.Reason, i)).ToArray();
                    var decision = new JudgmentEngine<int>().Evaluate(moves.Count, options);
                    if (decision.Selection is not { } selection)
                    {
                        // An inconclusive split could hide another viable order.
                        // Don't turn it into a definitive refusal at the parent.
                        var uncertain = candidates.FirstOrDefault(c => c.Support?.Status == "Unresolved")?.Support;
                        if (uncertain != null) return dead[removed] = new("Unresolved",uncertain.Message,Support: uncertain);
                        return dead[removed] = rejected ?? Explain(candidates,forced);
                    }
                    var chosen = candidates[Array.IndexOf(options,selection.Candidate)];
                    var move = chosen.Move;
                    int index = remaining.IndexOf(move.Part);
                    int slot = pending.FindIndex(p => p.Path == move.Part.Item.Path);
                    var pull = slot < 0 ? null : pending[slot];
                    if (pull != null) pending.RemoveAt(slot);
                    remaining.RemoveAt(index);
                    moves.Add(move);
                    var problem = Search(removed | bits[move.Part]);
                    if (problem == null)
                    {
                        if (slot > 0)
                        {
                            var reason = candidates[0].Feasible && rejected != null
                                ? $"Removing {forced!.Path} first leads to a dead end. {rejected.Message}"
                                : candidates[0].Reason;
                            changes.Insert(0,new(move.Part.Item.Path,forced!.Path,reason,candidates[0].Check));
                        }
                        if (chosen.Check != null) checks.Insert(0,chosen.Check);
                        if (chosen.Support != null) states.Insert(1,chosen.Support); // initial state remains first
                        return null;
                    }
                    if (!mechanical) return problem;
                    moves.RemoveAt(moves.Count-1);
                    remaining.Insert(index,move.Part);
                    if (pull != null) pending.Insert(slot,pull);
                    tried.Add(move.Part);
                    if (rejected == null || problem.Status == "Unresolved") rejected = problem;
                }
            }

            if (Search(0) is { } problem)
            {
                if (problem.Blocks != null) blocks = problem.Blocks.ToList();
                if (problem.Tool != null) checks.Add(problem.Tool);
                failure = problem.Support;
                return Stop(problem.Message,problem.Status);
            }
            anchor = remaining.Single().Item.Path;
            // Reserve parking positions in reverse. Earlier withdrawals go farther out.
            // Opposite/orthogonal rays stay outside this lane's original transverse bounds.
            var steps = new AssemblyRemovalStep[moves.Count];
            var parked = new List<(Move Move,double Far)>();
            for (int i = moves.Count-1; i >= 0; i--)
            {
                var move = moves[i];
                var part = move.Part;
                int d = move.Direction, axis = d/2, sign = d%2 == 0 ? 1 : -1;
                double Near(Part p) => sign > 0 ? p.Low[axis] : -p.High[axis];
                double Far(Part p) => sign > 0 ? p.High[axis] : -p.Low[axis];
                double stop = parts.Max(Far);
                foreach (var prior in parked.Where(p => p.Move.Direction == d))
                    if (Enumerable.Range(0,3).All(k => k == axis ||
                        part.Low[k] <= prior.Move.Part.High[k] && prior.Move.Part.Low[k] <= part.High[k]))
                        stop = Math.Max(stop, prior.Far);
                double distance = stop + 0.04*scale - Near(part);
                parked.Add((move, Far(part)+distance));
                var offset = new double[3];
                offset[axis] = sign*distance;
                steps[i] = new(part.Item.Id, part.Item.Path, Directions[d], offset);
            }
            string summary = "Straight pulls checked on closed meshes. Nominal sliding contact allowed.";
            if (support != null) summary += $" Static support checked under {request!.Gravity} gravity with common density.";
            if (request?.Prefix.Any(p => p.Requires.Count > 0) == true) summary += " Required parts stay installed at each listed step.";
            if (changes.Count != 0)
            {
                summary += " Install in this order: " + string.Join(" → ", steps.Reverse().Select(s => s.Path)) + ".";
                for (int i = 0; i < checks.Count; i++)
                {
                    var check = checks[i];
                    var later = changes.Where(c => c.Deferred == check.Part).Select(c => c.MovedFirst).Reverse().ToArray();
                    if (later.Length > 0) checks[i] = check with
                        { Message = $"Install {check.Part} before {string.Join(", ", later)}. " + check.Message };
                }
            }
            return new("Complete", anchor, summary, steps, blocks)
                { ToolChecks = checks.Count == 0 ? null : checks, OrderChanges = changes.Count == 0 ? null : changes, Support = Report() };
        }
        catch (Unresolved ex) { return Stop(ex.Message); }
    }
}
