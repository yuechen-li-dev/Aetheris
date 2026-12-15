namespace Aetheris.Kernel.Firmament.Cnc;

internal sealed partial class CncBinding
{
    private InspectionPlan BindInspection(Entry job, InspectionItem[] items)
    {
        var steps = Of("InspectionStep");
        var selected = job.Has("inspection") ? job.Names("inspection") : [];
        var assignments = new Dictionary<string, InspectionAssignment>(StringComparer.Ordinal);
        foreach (var name in selected)
        {
            if (!entries.TryGetValue(name, out var step) || step.Kind != "InspectionStep")
                throw job.Error("inspection", $"Select a declared InspectionStep instead of '{name}'.");
            var method = Text(step, "method");
            if (method is not ("CMM" or "DepthGauge" or "BoreGauge" or "Optical" or "ManualReview"))
                throw step.Error("method", "Choose CMM, DepthGauge, BoreGauge, Optical or ManualReview.");
            var frequency = Text(step, "frequency");
            if (frequency is not ("FirstArticle" or "EveryPart"))
                throw step.Error("frequency", "Choose FirstArticle or EveryPart.");
            foreach (var record in step.Names("records"))
            {
                var rows = items.Where(i => i.Record == record).ToArray();
                if (rows.Length == 0)
                    throw step.Error("records", $"Unknown PMI record '{record}'. Use an authored record name on the target part.");
                foreach (var row in rows)
                {
                    if (row.Kind == "Unresolved") continue;
                    if (method != row.SuggestedMethod && (method != "CMM" || row.Note != null))
                        throw step.Error("method", $"Use {(row.Note != null ? "ManualReview" : "CMM")} for {row.Name} ({row.Kind}). Check every component of a compound callout.");
                }
                if (!assignments.TryAdd(record, new(name, method, frequency)))
                    throw step.Error("records", $"'{record}' already belongs to {assignments[record].Step}. Assign it once.");
            }
        }
        if (steps.FirstOrDefault(s => !selected.Contains(s.Name)) is { } unused)
            throw job.Error("inspection", $"Include {unused.Name} in the job's inspection list or remove the unused step.");
        return new(items.Select(i => i with { Assignment = assignments.GetValueOrDefault(i.Record) }).ToArray());
    }
}
