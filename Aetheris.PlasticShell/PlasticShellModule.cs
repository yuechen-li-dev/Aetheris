using Aetheris.Modules;

namespace Aetheris.PlasticShell;

public static class PlasticShellModule
{
    public static readonly AetherisModuleId Id = new("Aetheris.PlasticShell");
    public static readonly ModuleVersion Version = new(0, 2, 0);
    public static AetherisModule Definition { get; } = new(Id, "Mold", Version,
        [
            Capability("Mold.Intent", "Tooling intent over a built Firmament part."),
            Capability("Mold.Tooling", "Draft, release, parting, wall thickness, gates, ejectors and protected faces."),
            Capability("Mold.Flow", "Sampled voxel flow and knit line evidence."),
            Capability("Mold.AutoRib", "Qualified Firmament source edits for rib networks."),
            Capability("Mold.Inserts", "Core, cavity and slide insert construction for supported parting layouts."),
            Capability("Mold.StepPmi", "AP242 tooling and feature notes for Compose parts with exported face correspondence.")
        ],
        ["Mold", "Gate", "Ejector", "Protect", "AutoRib"],
        ["Mold"],
        ["Firmament geometry -> Mold intent and evidence -> AP242 tooling notes and optional inserts"],
        typeof(MoldDiagnosticCodes).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToArray(),
        [new(CoreModule.Id, new(1, 0, 0))],
        new("docs/public/firmament/mold.md"));

    private static ModuleCapability Capability(string id, string description) => new(id, Id, Version, description);
}
