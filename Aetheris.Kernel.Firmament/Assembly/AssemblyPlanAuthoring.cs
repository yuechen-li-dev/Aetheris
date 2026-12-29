using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Reader = Aetheris.Kernel.Firmament.Assembly.AssemblyMotionAuthoring.Reader;

namespace Aetheris.Kernel.Firmament.Assembly;

internal static class AssemblyPlanAuthoring
{
    internal static AssemblyPlanRequest? Bind(AssemblySource source, AssemblyIr ir, List<AssemblyDiagnostic> diagnostics)
    {
        AssemblyPlanRequest? result = null;
        var inventories = AssemblyToolInventoryAuthoring.Bind(source, diagnostics);
        var parts = ir.Instances.Where(i => i.Kind == AssemblyInstanceKind.Part)
            .Select(i => i.Path.ToString()).ToHashSet(StringComparer.Ordinal);
        foreach (var d in source.MotionSyntax.Where(s => s.Type.Name.Text == "AssemblyPlan"))
        {
            bool required = d.Modifiers.Count == 1 && d.Modifiers.Single().Name.Text == "Assert";
            var owner = new Reader(required ? d with { Modifiers = [] } : d, source.SourceIdentity, diagnostics, "Remove");
            if (result != null) owner.Error("plan-duplicate", "Use one AssemblyPlan per root assembly.");
            string Part(Reader reader, string field)
            {
                string path = reader.Fields.Reference(field) ?? "";
                if (!path.StartsWith(ir.Name + ".", StringComparison.Ordinal)) path = ir.Name + "." + path;
                if (!parts.Contains(path)) reader.Error("plan-part", $"{field} must name a part occurrence in {ir.Name}. Check '{path}'.");
                return path;
            }
            var anchor = Part(owner, "Base");
            var order = owner.Fields.Reference("Order", "Fixed");
            if (order is not ("Fixed" or "Flexible"))
                owner.Error("plan-order", "Use Fixed for the written order or Flexible to allow reordering the listed removals.");
            var seen = new HashSet<string>(StringComparer.Ordinal) { anchor };
            var labels = new HashSet<string>(StringComparer.Ordinal);
            var prefix = new List<AssemblyPull>();
            foreach (var child in d.Body?.Statements.OfType<DeclarationSyntax>().Where(s => s.Type.Name.Text == "Remove") ?? [])
            {
                var item = new Reader(child, source.SourceIdentity, diagnostics);
                var path = Part(item, "Part");
                string direction = item.Fields.Reference("Direction") ?? "";
                if (!seen.Add(path) || !labels.Add(child.Name?.Text ?? ""))
                    item.Error("plan-duplicate", "Give each Remove a unique name, pull each part once and leave the base in place.");
                if (!AssemblyRemoval.Directions.Contains(direction))
                    item.Error("plan-direction", "Use a signed world direction: +X, -X, +Y, -Y, +Z or -Z.");
                var pull = new AssemblyPull(path, direction);
                prefix.Add(item.Fields.Reference("Inventory") is { } name
                    ? pull with { Inventory = AssemblyToolInventoryAuthoring.Resolve(item, inventories, name) }
                    : pull with { Tool = ReadTool(item) });
                item.Complete();
            }
            owner.Complete();
            result = new(d.Name?.Text ?? "", anchor, required, prefix, owner.Span) { FlexibleOrder = order == "Flexible" };
        }
        return result;
    }

    private static AssemblyDriveTool? ReadTool(Reader item)
    {
        if (item.Fields.Reference("Tool") is not { } kind) return null;
        var wrench = kind == "BoxWrench";
        var tool = new AssemblyDriveTool(kind, item.Fields.Number("AcrossFlats", "mm"),
            item.Fields.Number("OuterDiameter", "mm"), item.Fields.Number("Engagement", "mm"),
            item.Fields.Number("Clearance", "mm"),
            wrench ? item.Fields.Number("HandleLength", "mm") : 0,
            wrench ? item.Fields.Number("HandleWidth", "mm") : 0,
            wrench ? item.Fields.Number("Thickness", "mm") : 0,
            wrench ? item.Fields.Number("Start", "deg") : 0,
            wrench ? item.Fields.Number("Swing", "deg") : 0);
        if (tool.InvalidReason is { } reason) item.Error("plan-tool", reason);
        return tool;
    }

    internal static AssemblyM1CompilationResult Check(AssemblyM1CompilationResult result, List<AssemblyDiagnostic> diagnostics)
    {
        if (!result.IsSuccess || result.Ir?.PlanRequest is not { } request) return result;
        AssemblyRemovalResult plan;
        try
        {
            plan = AssemblyRemoval.Plan(AssemblyDisplayMeshExporter.Export(result), request);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            plan = new("Unresolved", request.Base, "Cannot prepare assembly meshes: " + ex.Message, [], []);
        }
        if (plan.Status != "Complete")
            diagnostics.Add(new((plan.ToolChecks?.LastOrDefault()?.Status is "Blocked" or "Unresolved"
                ? "assembly-tool-" : "assembly-plan-") + plan.Status.ToLowerInvariant(), $"{request.Name}: {plan.Message}",
                request.Required ? AssemblyDiagnosticSeverity.Error : AssemblyDiagnosticSeverity.Warning) { SourceSpan = request.SourceSpan });
        return result with { Ir = result.Ir with { RemovalPlan = plan } };
    }
}
