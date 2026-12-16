using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record BoreCapability(string Name, string Operation, string Setup, string Machine, string Material,
    string Tool, string Source, string Revision, double MinDiameter, double MaxDiameter, double MinDepth,
    double MaxDepth, double MinAdjustment, double MaxAdjustment, double LowerDeviation, double UpperDeviation);

internal sealed partial class CncBinding
{
    // Structural contract, like MillPass. A shop chooses the name and source of its evidence.
    private static readonly Dictionary<string, string> BoreMembers = new(StringComparer.Ordinal)
    {
        ["operation"] = "String", ["setup"] = "MillingSetup", ["machine"] = "MachineLimits",
        ["material"] = "String", ["tool"] = "ToolAssembly", ["source"] = "String", ["revision"] = "String",
        ["minDiameter"] = "Length", ["maxDiameter"] = "Length", ["minDepth"] = "Length", ["maxDepth"] = "Length",
        ["minAdjustment"] = "Length", ["maxAdjustment"] = "Length",
        ["lowerDeviation"] = "Length", ["upperDeviation"] = "Length"
    };

    private BoreCapability BindCapability(Entry e, FirmamentConcepts concepts)
    {
        if (!concepts.HasContract(e.Kind)) throw e.Error(null, "Declare a structural bore capability Concept.");
        if (!concepts.CheckMembers(e.Kind, BoreMembers, e.Name, e.Span, exact: true))
            throw Diagnostic(concepts.Diagnostics.Last());
        var setup = e.Link("setup", entries);
        if (setup.Kind != "MillingSetup") throw e.Error("setup", "Select a MillingSetup.");
        var tool = e.Link("tool", assemblies);
        if (tool.Cutter.Kind != "BoringTool") throw e.Error("tool", "Select a boring assembly with its effective cutting diameter.");
        var capability = new BoreCapability(e.Name, Text(e, "operation"), setup.Name, e.Link("machine", machines).Name,
            Text(e, "material"), tool.Name, Text(e, "source"), Text(e, "revision"),
            Length(e, "minDiameter"), Length(e, "maxDiameter"), Mm(e, "minDepth"), Length(e, "maxDepth"),
            Mm(e, "minAdjustment"), Mm(e, "maxAdjustment"), Mm(e, "lowerDeviation"), Mm(e, "upperDeviation"));
        if (capability.MinDepth < 0 || capability.MinDepth > capability.MaxDepth ||
            capability.MinDiameter > capability.MaxDiameter || capability.MinAdjustment > capability.MaxAdjustment ||
            capability.LowerDeviation > capability.UpperDeviation)
            throw e.Error(null, "Use ordered diameter, depth, adjustment and signed deviation bounds with nonnegative depth.");
        return capability;
    }
}
