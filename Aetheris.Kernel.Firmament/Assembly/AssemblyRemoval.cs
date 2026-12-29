using Aetheris.Kernel.Core.Judgment;
using Aetheris.Semantics;
using static Aetheris.Kernel.Firmament.Assembly.AssemblyPullSweep;

namespace Aetheris.Kernel.Firmament.Assembly;

public sealed record AssemblyPull(string Path, string Direction)
{
    public AssemblyDriveTool? Tool { get; init; }
    public AssemblyToolSearch? Inventory { get; init; }
}
public sealed record AssemblyPlanRequest(string Name, string Base, bool Required, IReadOnlyList<AssemblyPull> Prefix,
    SemanticSourceSpan? SourceSpan = null)
{
    public bool FlexibleOrder { get; init; }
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
}

/// <summary>Only rigid, independent parts and straight principal-axis translations.
/// A part that leaves removes constraints, so choosing a feasible move cannot close
/// another part's exit. Assembly is the exact time reversal of the removal sequence.</summary>
public static class AssemblyRemoval
{
    internal static readonly string[] Directions = ["+X","-X","+Y","-Y","+Z","-Z"];
    private sealed record Move(Part Part, int Direction);
    private sealed record Choice(Move Move, Part? Obstacle, double Score, AssemblyToolCheck? Check = null)
    {
        internal bool Feasible => Obstacle == null && (Check == null || Check.Status == "Clear");
        internal string? Blocker => Obstacle?.Item.Path ?? Check?.Obstacle;
        internal string Reason => Check?.Message ?? $"Blocked by {Blocker}.";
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
        AssemblyRemovalResult Stop(string message, string status = "Unresolved") => new(status, anchor, message, [], blocks)
            { ToolChecks = checks.Count == 0 ? null : checks };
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
                    if (obstacle == null)
                    {
                        check = pull.Inventory?.Choose(part, d, remaining, budget) ??
                            (pull.Tool is { } tool ? AssemblyToolAccess.Check(tool, part, d, remaining, budget) : null);
                        if (check?.Witness is { } witness)
                            check = check with { Witness = witness with { RemovedIds = moves.Select(m => m.Part.Item.Id).ToArray() } };
                    }
                    bool unlocks = candidates.FirstOrDefault()?.Blocker == pull.Path;
                    var choice = new Choice(new(part,d), obstacle, pending.Count - candidates.Count +
                        (unlocks ? pending.Count : 0), check);
                    candidates.Add(choice);
                    // A seat mismatch cannot be repaired by moving another part.
                    if (request?.FlexibleOrder != true || (candidates.Count == 1 && check?.Status == "Unresolved") ||
                        (choice.Feasible && (candidates.Count == 1 || unlocks))) break;
                }
                return candidates;
            }

            List<Choice> AutomaticChoices()
            {
                var candidates = new List<Choice>();
                foreach (var part in remaining)
                {
                    if (part.Item.Path == anchor) continue;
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
                        candidates.Add(new(new(part,d), obstacle, score));
                    }
                }
                return candidates;
            }

            while (remaining.Count > 1)
            {
                var forced = pending.FirstOrDefault();
                var candidates = forced == null ? AutomaticChoices() : ListedChoices();
                if (candidates.Count == 0) return Stop("Name a remaining non-base part and use +X, -X, +Y, -Y, +Z or -Z.");
                var options = candidates.Select((c,i) => new JudgmentCandidate<int>(
                    c.Move.Part.Item.Path + " " + Directions[c.Move.Direction], _ => c.Feasible,
                    _ => c.Score, _ => c.Reason, i)).ToArray();
                var decision = new JudgmentEngine<int>().Evaluate(moves.Count, options);
                if (decision.Selection is not { } selection)
                {
                    var first = candidates[0];
                    if (first.Check is { } failed)
                    {
                        var blocker = candidates.FirstOrDefault(c => c.Move.Part.Item.Path == failed.Obstacle);
                        var hint = blocker != null ? $" {failed.Obstacle} cannot go first. {blocker.Reason}" :
                            failed.Obstacle != null && pending.Any(p => p.Path == failed.Obstacle)
                                ? $" Move {failed.Obstacle} earlier or allow order: Flexible." : "";
                        checks.Add(failed with { Message = failed.Message + hint });
                        return Stop(checks[^1].Message, failed.Status);
                    }
                    if (forced == null)
                        blocks = candidates.Select(c => new AssemblyBlock(c.Move.Part.Item.Path,
                            Directions[c.Move.Direction], c.Obstacle!.Item.Path)).ToList();
                    int other = -1;
                    for (int d = 0; d < Directions.Length; d++)
                    {
                        var obstacle = remaining.FirstOrDefault(o => o != first.Move.Part && Stops(first.Move.Part,o,d));
                        if (obstacle == null && other < 0) other = d;
                        if (forced != null && obstacle != null)
                            blocks.Add(new(first.Move.Part.Item.Path, Directions[d], obstacle.Item.Path));
                    }
                    string fix = other >= 0 ? $"Try {Directions[other]}." : forced != null ?
                        "Remove the obstruction first or change the base." :
                        "No remaining single part has a straight principal-axis exit. Check the base, rotating moves or subassemblies.";
                    return Stop($"{first.Move.Part.Item.Path} cannot leave along {Directions[first.Move.Direction]}: " +
                        $"{first.Obstacle!.Item.Path} blocks it. {fix}", "Blocked");
                }
                var chosen = candidates[Array.IndexOf(options, selection.Candidate)];
                var move = chosen.Move;
                if (forced != null)
                {
                    pending.RemoveAll(p => p.Path == move.Part.Item.Path);
                    if (move.Part.Item.Path != forced.Path)
                        changes.Add(new(move.Part.Item.Path, forced.Path, candidates[0].Reason, candidates[0].Check));
                }
                if (chosen.Check is { } accepted) checks.Add(accepted);
                moves.Add(move);
                remaining.Remove(move.Part);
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
                { ToolChecks = checks.Count == 0 ? null : checks, OrderChanges = changes.Count == 0 ? null : changes };
        }
        catch (Unresolved ex) { return Stop(ex.Message); }
    }
}
