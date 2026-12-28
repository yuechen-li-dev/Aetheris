using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>180 degrees around part X, followed by a work offset. Both setups
/// use local +Z access. The original part coordinates remain authoritative.</summary>
public sealed record FlipRegistration(string From, string To, string DatumHole, MillPoint DatumXY,
    double FinishedBottom, double FinishedTop)
{
    public string Rotation => "X180";
    internal const string Requirements = "Use a rectangular plate with an off-center recessed through hole distinguishable after the flip. Face both sides and drill plain shafts from the back.";

    internal static Obligation? Datum(Obligation[] holes) => holes.FirstOrDefault(h => h.SeatDiameter != null &&
        Math.Abs(h.Y!.Value) > 1e-6 && !holes.Any(q => q.SeatDiameter != null &&
            Math.Abs(q.X!.Value+h.X!.Value)<1e-6 && Math.Abs(q.Y!.Value+h.Y.Value)<1e-6 &&
            Math.Abs(q.Diameter!.Value-h.Diameter!.Value)<1e-6));

    internal Blank Back(Blank stock) => stock with { Bottom = -FinishedTop, Top = -stock.Bottom };
}

internal sealed partial class CncBinding
{
    private FlipRegistration? BindFlip(Entry root,string[] names,RemovalReport report)
    {
        if (!names.Any(n => entries[n].Has("flipFrom"))) return null;
        if (names.Length != 2 || !entries[names[1]].Has("flipFrom") || entries[names[0]].Has("flipFrom"))
            throw root.Error("setups","List the original setup first, followed by one flipped setup.");
        var back = entries[names[1]];
        if (back.Identifier("flipFrom") != names[0])
            throw back.Error("flipFrom","Register against the preceding setup "+names[0]+".");
        if (back.Field("flipAxis") is not UnarySyntax { Operator: UnaryOperator.Positive, Operand: ReferenceSyntax { Name.Text: "X" } })
            throw back.Error("flipAxis","Turn 180 degrees about +X. Keep X and reverse Y and Z.");
        var holes = report.Features.Where(h => h.Diameter.HasValue).ToArray();
        if (report.Features.Where(h=>h.Kind=="Base").ToArray() is not [var plate] ||
            report.OutsideStack.Length != 0 || report.Features.Length != holes.Length+1 ||
            holes.Any(h => h.From != plate.From || h.To != plate.To || h.Kind is not ("Shaft" or "Countersink" or "Counterbore")) ||
            report.Bands.Length < 3 || report.Bands[0].Regions is not [{Kind:"Layer"}] ||
            report.Bands[^1].Regions is not [{Kind:"Layer"}] || report.Bands.Skip(1).SkipLast(1)
                .Any(b => b.ShadowArea > 1e-7 || b.Regions.Any(r => r.Kind!="Hole")))
            throw root.Error("stock",FlipRegistration.Requirements+" Use finished XY dimensions and leave a facing allowance on each side.");
        var name = Text(back,"datumHole");
        var point = back.List("datumXY");
        var datum = FlipRegistration.Datum(holes.OrderByDescending(h=>h.Name==name).ToArray());
        if (datum == null || datum.Name != name)
            throw back.Error("datumHole",FlipRegistration.Requirements);
        if (point.Length!=2) throw back.Error("datumXY","Give the expected shaft center in the flipped work frame.");
        var xy = new MillPoint(Number(point[0],"mm"), Number(point[1],"mm"));
        if (xy.Distance(new(datum.X!.Value,-datum.Y!.Value)) > 1e-6)
            throw back.Error("datumXY",$"Check registration of {name}. After the X flip expect [{datum.X}mm, {-datum.Y}mm]. Re-zero at the center of the raw back face.");
        return new(names[0],names[1],name,xy,plate.From,plate.To);
    }
}
