using Aetheris.Kernel.Core.Judgment;
using static Aetheris.Kernel.Firmament.Assembly.AssemblyPullSweep;

namespace Aetheris.Kernel.Firmament.Assembly;

public sealed record AssemblyToolEntry(string Name, string Kind, double AcrossFlats, double OuterDiameter,
    double HandleLength, double HandleWidth, double Thickness, IReadOnlyList<double> Starts)
{
    internal string? InvalidReason
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Name)) return "Give each tool a name.";
            if (Starts.Count is < 1 or > 24 || Starts.Any(a => !double.IsFinite(a) || Math.Abs(a) > 360) ||
                Starts.Select(a => (a + 360) % 360).Distinct().Count() != Starts.Count ||
                Kind == "Socket" && (Starts.Count != 1 || Starts[0] != 0))
                return "Use unique wrench starts within ±360deg. A socket needs no angle.";
            return AssemblyDriveTool.ShapeError(Kind, AcrossFlats, OuterDiameter, HandleLength, HandleWidth, Thickness);
        }
    }
}

public sealed record AssemblyToolInventory(string Name, IReadOnlyList<AssemblyToolEntry> Entries)
{
    internal string? InvalidReason => string.IsNullOrWhiteSpace(Name) || Entries.Count is < 1 or > 64 ||
        Entries.Sum(e => e.Starts.Count) > 64 || Entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() != Entries.Count
        ? "Name the ToolInventory and supply uniquely named tools with 1–64 total tool positions." : null;
}

public sealed record AssemblyToolAlternative(string Name, string Kind, double? StartDeg, string Status,
    string Phase, string? Obstacle, double? RadialGapMm, string Reason);
public sealed record AssemblyToolDecision(string Inventory, int? SelectedIndex, IReadOnlyList<AssemblyToolAlternative> Alternatives);

/// <summary>The shop supplies available tools and indexed poses. The operation
/// owns the required stroke, seat depth and margin, even during replanning.</summary>
public sealed record AssemblyToolSearch(AssemblyToolInventory Inventory, double Engagement, double Clearance, double Swing = 0)
{
    internal string? InvalidReason => Inventory.InvalidReason ??
        (!double.IsFinite(Engagement) || Engagement <= 0 || !double.IsFinite(Clearance) || Clearance < 0
            ? "Supply positive engagement and nonnegative clearance in mm."
            : !double.IsFinite(Swing) || Math.Abs(Swing) > 180 || Swing == 0 && Inventory.Entries.Any(t => t.Kind == "BoxWrench")
                ? "For a wrench inventory specify the required signed swing, up to 180deg." : null);

    internal AssemblyToolCheck Choose(Part part, int direction, List<Part> remaining, Budget budget)
    {
        if ((InvalidReason ?? Inventory.Entries.Select(e => e.InvalidReason).FirstOrDefault(r => r != null)) is { } error)
            throw new Unresolved(error);
        var checks = new List<AssemblyToolCheck>();
        var evidence = new List<AssemblyToolAlternative>();
        var options = new List<JudgmentCandidate<int>>();
        for (int i = 0; i < Inventory.Entries.Count; i++)
        {
            var entry = Inventory.Entries[i];
            foreach (double start in entry.Starts)
            {
                var wrench = entry.Kind == "BoxWrench";
                var dimensions = new AssemblyDriveTool(entry.Kind, entry.AcrossFlats, entry.OuterDiameter, Engagement,
                    Clearance, entry.HandleLength, entry.HandleWidth, entry.Thickness, start, wrench ? Swing : 0);
                var check = AssemblyToolAccess.Check(dimensions, part, direction, remaining, budget);
                checks.Add(check);
                evidence.Add(new(entry.Name, entry.Kind, wrench ? start : null, check.Status,
                    check.Phase, check.Obstacle, check.RadialGapMm, check.Message));
                // A full point per inventory rank keeps shop preference ahead of
                // gap. Within a tool choose the most room, then the first listed pose.
                var gap = check.RadialGapMm;
                var score = Inventory.Entries.Count - i + (gap.HasValue ? Math.Atan(gap.Value)/Math.PI : 0.5);
                var label = Inventory.Name + "." + entry.Name + (wrench ? FormattableString.Invariant($" at {start:G}°") : "");
                options.Add(new(label, _ => check.Status == "Clear", _ => score, _ => check.Message));
            }
        }
        var selection = new JudgmentEngine<int>().Evaluate(direction, options).Selection;
        int? selected = selection is { } winner ? options.IndexOf(winner.Candidate) : null;
        // If no choice fits, show a real collision ahead of a seat mismatch.
        int index = selected ?? Math.Max(0, checks.FindIndex(c => c.Status == "Blocked"));
        var result = checks[index];
        var message = selected.HasValue ? $"Use {options[index].Name}. " :
            $"No clear tool in {Inventory.Name}. {options[index].Name}: ";
        return result with { Decision = new(Inventory.Name, selected, evidence), Message = message + result.Message };
    }
}
