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

/// <summary>Tubes and wires that are bent alike: what to cut, and then each straight, turn of the plane and bend in order.</summary>
/// <param name="CutLengthMm">Along the centreline. What the material stretches in a bend is not in it.</param>
/// <param name="WallMm">Zero for a wire.</param>
public sealed record AssemblyBendListEntry(string Definition, string Section, string? Material, int Quantity, double CutLengthMm, double DiameterMm, double WallMm,
    IReadOnlyList<Materializer.Path3Bend> Bends, double LastStraightMm, double VolumeMm3, double? MassKg, IReadOnlyList<AssemblyCutPiece> Pieces);

/// <summary>Elbows that are alike: what to buy.</summary>
public sealed record AssemblyFittingListEntry(string Definition, string Section, string? Material, int Quantity, double AngleDegrees, double RadiusMm, double VolumeMm3, double? MassKg, IReadOnlyList<string> Parts);

/// <summary>Valves, flanges and whatever else stands on a path: what to buy or make.</summary>
/// <param name="Stations">Where each stands, in the order of the parts.</param>
public sealed record AssemblyInlineListEntry(string Definition, int Quantity, IReadOnlyList<string> Parts, IReadOnlyList<string> Stations);

/// <param name="AroundMm">All round the end that is welded. How much of it is run is the welder's drawing, not known here.</param>
public sealed record AssemblyWeldListEntry(string Name, string A, string B, AssemblyEndCutKind? Cut, AssemblyWeldKind? Kind, double? SizeMm, double? AroundMm, double? LeastWallMm);

/// <summary>The members of an assembly as a saw and a welder need them. Every number is read from the compiled assembly.</summary>
public sealed record AssemblyCutList(string Assembly, IReadOnlyList<AssemblyCutListEntry> Pieces, IReadOnlyList<AssemblyWeldListEntry> Welds, double? MassKg)
{
    public IReadOnlyList<AssemblyBendListEntry> Bent { get; init; } = [];
    public IReadOnlyList<AssemblyFittingListEntry> Fittings { get; init; } = [];
    public IReadOnlyList<AssemblyInlineListEntry> Inline { get; init; } = [];

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>Null for an assembly with no part placed along a line or a path and no weld.</summary>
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
        var bent = ir.Instances.Where(i => i.Bent is not null).GroupBy(i => (i.DefinitionIdentity, Material: i.Appearance?.PhysicalIdentity ?? i.MaterialSelection?.Material)).Select(g =>
        {
            var b = g.First().Bent!; var bore = b.WallMm > 0 ? b.DiameterMm - 2 * b.WallMm : 0; var volume = Math.PI / 4 * (b.DiameterMm * b.DiameterMm - bore * bore) * b.LengthMm;
            return new AssemblyBendListEntry(g.Key.DefinitionIdentity, b.Section, g.Key.Material, g.Count(), b.LengthMm, b.DiameterMm, b.WallMm, b.Bends, b.LastStraightMm, Round(volume),
                Density(g.First().Appearance?.PhysicalIdentity) is { } d ? Round(volume * 1e-9 * d) : null, g.Select(i => new AssemblyCutPiece(i.Path.ToString(), i.Bent!.Path, i.Bent.LengthMm)).OrderBy(p => p.Part, StringComparer.Ordinal).ToArray());
        }).OrderBy(e => e.Section, StringComparer.Ordinal).ThenByDescending(e => e.CutLengthMm).ThenBy(e => e.Definition, StringComparer.Ordinal).ToArray();
        var fittings = ir.Instances.Where(i => i.Fitting is not null).GroupBy(i => (i.DefinitionIdentity, Material: i.Appearance?.PhysicalIdentity ?? i.MaterialSelection?.Material)).Select(g =>
        {
            var f = g.First().Fitting!; var volume = Math.PI * f.WallMm * (f.DiameterMm - f.WallMm) * f.RadiusMm * f.AngleDegrees * Math.PI / 180;
            return new AssemblyFittingListEntry(g.Key.DefinitionIdentity, f.Section, g.Key.Material, g.Count(), Round(f.AngleDegrees), f.RadiusMm, Round(volume), Density(g.First().Appearance?.PhysicalIdentity) is { } d ? Round(volume * 1e-9 * d) : null, g.Select(i => i.Path.ToString()).Order(StringComparer.Ordinal).ToArray());
        }).OrderBy(e => e.Section, StringComparer.Ordinal).ThenByDescending(e => e.AngleDegrees).ThenBy(e => e.Definition, StringComparer.Ordinal).ToArray();
        var inline = ir.Instances.Where(i => i.Station is not null).OrderBy(i => i.Path.ToString(), StringComparer.Ordinal).GroupBy(i => i.DefinitionIdentity, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new AssemblyInlineListEntry(ir.DefinitionName(g.Key), g.Count(), g.Select(i => i.Path.ToString()).ToArray(), g.Select(i => i.Station!).ToArray())).ToArray();
        var masses = pieces.Select(p => p.Quantity * p.MassKg).Concat(bent.Select(b => b.Quantity * b.MassKg)).Concat(fittings.Select(f => f.Quantity * f.MassKg)).ToArray();
        return masses.Length == 0 && welds.Length == 0 && inline.Length == 0 ? null
            : new(ir.Name, pieces, welds, masses.Length > 0 && masses.All(m => m is not null) ? Round(masses.Sum(m => m!.Value)) : null) { Bent = bent, Fittings = fittings, Inline = inline };
    }

    public string ToJson() => JsonSerializer.Serialize(new { schema = "aetheris:assembly-cut-list:1", units = new { length = "mm", mass = "kg" }, assembly = Assembly, pieces = Pieces, bent = Bent, fittings = Fittings, inline = Inline, welds = Welds, massKg = MassKg }, Options);

    private static double Round(double value) => Math.Round(value, 6) + 0.0;
}
