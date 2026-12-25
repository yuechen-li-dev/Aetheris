using System.Text.Json;
using System.Text.Json.Serialization;
using Aetheris.Kernel.StandardLibrary.Materials;

namespace Aetheris.Kernel.Firmament.Assembly;

public sealed record AssemblyCutPiece(string Part, string Line, double LineLengthMm);

/// <summary>Members that come off the saw alike: one section, one material, one finished shape.</summary>
/// <param name="StockLengthMm">Between the two longest points: the length to take from the bar.</param>
/// <param name="MassKg">Of one piece. Null when the part has no Material whose Identity is in the material library.</param>
public sealed record AssemblyCutListEntry(string Definition, string Section, string? Material, int Quantity, double StockLengthMm, double FinishedLengthMm,
    AssemblyMemberEnd Start, AssemblyMemberEnd End, double VolumeMm3, double? MassKg, IReadOnlyList<AssemblyCutPiece> Pieces);

/// <param name="AroundMm">All round the end that is welded. How much of it is run is the welder's drawing, not known here.</param>
public sealed record AssemblyWeldListEntry(string Name, string A, string B, AssemblyEndCutKind? Cut, AssemblyWeldKind? Kind, double? SizeMm, double? AroundMm, double? LeastWallMm);

/// <summary>The members of an assembly as a saw and a welder need them. Every number is read from the compiled assembly.</summary>
public sealed record AssemblyCutList(string Assembly, IReadOnlyList<AssemblyCutListEntry> Pieces, IReadOnlyList<AssemblyWeldListEntry> Welds, double? MassKg)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>Null for an assembly with no part placed along a line and no weld.</summary>
    public static AssemblyCutList? Of(AssemblyIr ir)
    {
        var resolver = new MaterialResolver(); var densities = new Dictionary<string, double?>(StringComparer.Ordinal);
        double? Density(string? identity)
        {
            if (identity is null) return null;
            if (!densities.TryGetValue(identity, out var known))
                densities[identity] = known = resolver.Resolve(identity) is { IsSuccess: true, Material: { Structural.Density.SiValue: var value } } ? value : null;
            return known;
        }
        var pieces = ir.Instances.Where(i => i.Member is not null).GroupBy(i => (i.DefinitionIdentity, Material: i.Appearance?.PhysicalIdentity ?? i.MaterialSelection?.Material)).Select(g =>
        {
            var m = g.First().Member!; var density = Density(g.First().Appearance?.PhysicalIdentity);
            return new AssemblyCutListEntry(g.Key.DefinitionIdentity, m.Section, g.Key.Material, g.Count(), Round(m.StockLengthMm), Round(m.FinishedLengthMm), m.Start with { Against = null }, m.End with { Against = null },
                Round(m.VolumeMm3), density is { } d ? Round(m.VolumeMm3 * 1e-9 * d) : null, g.Select(i => new AssemblyCutPiece(i.Path.ToString(), i.Member!.Line, Round(i.Member.RawLengthMm))).OrderBy(p => p.Part, StringComparer.Ordinal).ToArray());
        }).OrderBy(e => e.Section, StringComparer.Ordinal).ThenByDescending(e => e.StockLengthMm).ThenBy(e => e.Definition, StringComparer.Ordinal).ToArray();
        var welds = ir.Contacts.Where(c => c.Weld is not null).Select(c => new AssemblyWeldListEntry(c.Name, c.APort, c.BPort, c.Weld!.Cut, c.Weld.Kind, c.Weld.SizeMm,
            c.Weld.AroundMm is { } around ? Round(around) : null, c.Weld.LeastWallMm is { } wall ? Round(wall) : null)).OrderBy(w => w.Name, StringComparer.Ordinal).ToArray();
        return pieces.Length == 0 && welds.Length == 0 ? null
            : new(ir.Name, pieces, welds, pieces.Length > 0 && pieces.All(p => p.MassKg is not null) ? Round(pieces.Sum(p => p.Quantity * p.MassKg!.Value)) : null);
    }

    public string ToJson() => JsonSerializer.Serialize(new { schema = "aetheris:assembly-cut-list:1", units = new { length = "mm", mass = "kg" }, assembly = Assembly, pieces = Pieces, welds = Welds, massKg = MassKg }, Options);

    private static double Round(double value) => Math.Round(value, 6) + 0.0;
}
