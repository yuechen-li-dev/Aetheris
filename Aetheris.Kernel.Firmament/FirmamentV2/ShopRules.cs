using System.Collections.Generic;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>A shop's limits for one process, read from the same typed policy a <c>Model</c> is held to.</summary>
public sealed record ShopRules(string Name, string Process, IReadOnlyDictionary<string, double> Limits, IReadOnlyList<string> Unread)
{
    /// <summary>Every policy of <paramref name="process"/> in the source (<c>CNC</c>, <c>SheetMetal</c>, <c>Molding</c>, <c>Additive</c>,
    /// <c>FDM</c>): lengths in millimetres, angles in degrees, plain numbers as they are.</summary>
    public static IReadOnlyList<ShopRules> Read(string source, string process)
    {
        var contract = process switch { "CNC" => "CncManufacturingPolicy", "FDM" => "FdmManufacturingPolicy", _ => process + "ManufacturingPolicy" };
        return ConceptIrResolver.TopLevelDataInstances(source).Where(i => i.Contract == contract).Select(instance =>
        {
            var limits = new Dictionary<string, double>(StringComparer.Ordinal); var unread = new List<string>();
            foreach (var (name, value) in instance.Members)
            {
                double? number = value switch
                {
                    ConceptIrLengthValue l => l.Unit switch { "mm" => l.Value, "in" => l.Value * 25.4, "cm" => l.Value * 10, "m" => l.Value * 1000, "um" => l.Value / 1000, _ => null },
                    ConceptIrAngleValue a => a.Unit switch { "deg" => a.Value, "rad" => a.Value * 180 / Math.PI, _ => null },
                    ConceptIrFloatValue f => f.Value, ConceptIrIntValue i => i.Value, _ => null
                };
                if (number is { } n && double.IsFinite(n)) limits[name] = n; else unread.Add(name);
            }
            return new ShopRules(instance.Name, process, limits, unread);
        }).ToArray();
    }
}
