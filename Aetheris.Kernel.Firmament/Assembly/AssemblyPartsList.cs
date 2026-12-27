using System.Text.Json;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.StandardLibrary.Materials;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>Parts that are alike: one definition of one material.</summary>
/// <param name="VolumeMm3">Of one part. Null when its boundary does not close.</param>
/// <param name="Exact">Whether the volume is integrated over the surfaces, not over a mesh.</param>
/// <param name="MassKg">Of one part. Null when it has no Material whose Identity is in the material library.</param>
public sealed record AssemblyPartsListEntry(string Definition, string? Material, int Quantity, double? VolumeMm3, bool Exact, double? MassKg, IReadOnlyList<string> Parts);

/// <summary>Every part of an assembly, how many there are, and what they weigh.</summary>
/// <param name="MassKg">Null as soon as one part has none.</param>
/// <param name="CentreMm">Of the mass, in the assembly's own coordinates.</param>
/// <param name="Sharing">Contacts that fuse whole parts. What two such parts have in common is counted for both.</param>
public sealed record AssemblyPartsList(string Assembly, IReadOnlyList<AssemblyPartsListEntry> Parts, double? MassKg, IReadOnlyList<double>? CentreMm, IReadOnlyList<string> Sharing)
{
    public static AssemblyPartsList Of(AssemblyIr ir, AssemblyExecutedGeometry geometry)
    {
        var resolver = new MaterialResolver(); var volumes = new Dictionary<string, BrepMassPropertiesResult>(StringComparer.Ordinal);
        var moment = new Vector3D(0, 0, 0); double? total = 0; var centred = true;
        var entries = ir.Instances.Where(i => geometry.InstanceBodies.ContainsKey(i.StableId)).GroupBy(i => (i.DefinitionIdentity, Identity: i.Appearance?.PhysicalIdentity, Material: i.Appearance?.PhysicalIdentity ?? i.MaterialSelection?.Material))
            .OrderBy(g => ir.DefinitionName(g.Key.DefinitionIdentity), StringComparer.Ordinal).ThenBy(g => g.Key.Material, StringComparer.Ordinal).Select(g =>
        {
            // The body of an occurrence stands where it is placed, which changes no volume.
            var measured = g.Select(i => (Instance: i, Body: geometry.InstanceBodies[i.StableId])).ToArray();
            if (!volumes.TryGetValue(g.Key.DefinitionIdentity, out var one)) volumes[g.Key.DefinitionIdentity] = one = Measure(measured[0].Body);
            double? volume = one.Status == BrepMassPropertiesStatus.Unavailable ? null : one.AbsoluteVolume;
            double? density = g.Key.Identity is { } identity && resolver.Resolve(identity) is { IsSuccess: true, Material: { Structural.Density.SiValue: var value } } ? value : null;
            var mass = volume * 1e-9 * density; total += g.Count() * mass;
            if (mass is { } each && one.Centroid is { } centroid && measured[0].Instance.ResolvedTransform is { } first)
            {
                var local = Transform3D.FromRowMajor(first.Matrix).Inverse().Apply(centroid);
                foreach (var (instance, _) in measured) if (instance.ResolvedTransform is { } at) moment += (Transform3D.FromRowMajor(at.Matrix).Apply(local) - Point3D.Origin) * each; else centred = false;
            }
            else centred = false;
            return new AssemblyPartsListEntry(ir.DefinitionName(g.Key.DefinitionIdentity), g.Key.Material, g.Count(), volume is { } v ? Round(v) : null, one.IsAuthoritativeForVolumeAssertion, mass is { } m ? Round(m) : null,
                g.Select(i => i.Path.ToString()).Order(StringComparer.Ordinal).ToArray());
        }).ToArray();
        return new(ir.Name, entries, entries.Length > 0 && total is { } sum ? Round(sum) : null, centred && total is > 0 and { } all ? [Round(moment.X / all), Round(moment.Y / all), Round(moment.Z / all)] : null,
            ir.ContactSources.Where(c => c is { WholeParts: true }).Select(c => c.Name).ToArray());
    }

    // Some exact volumes come without the centre, which is then integrated on its own.
    private static BrepMassPropertiesResult Measure(Kernel.Core.Brep.BrepBody body)
    {
        var one = BrepMassProperties.EvaluatePreferredVolume(body);
        return one.Status == BrepMassPropertiesStatus.Unavailable || one.Centroid is not null ? one
            : one with { Centroid = BrepBoundaryVolume.TryEvaluate(body, body.Topology.Faces.Select(f => f.Id), out var whole, out _) ? whole.Centroid : BrepMassProperties.Evaluate(body).Centroid };
    }

    public string ToJson() => JsonSerializer.Serialize(new { schema = "aetheris:assembly-parts-list:1", units = new { length = "mm", volume = "mm3", mass = "kg" }, assembly = Assembly, parts = Parts, massKg = MassKg, centreMm = CentreMm, sharing = Sharing },
        new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });

    private static double Round(double value) => Math.Round(value, 6) + 0.0;
}
