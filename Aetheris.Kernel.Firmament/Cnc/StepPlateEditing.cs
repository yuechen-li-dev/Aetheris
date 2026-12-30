using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Cnc;

internal static partial class StepPlateRecovery
{
    // Reuse the machining recognizer's complete-rim proof. Dimension handles
    // additionally require a unique profile family, not just an extrusion.
    internal static IReadOnlyList<StepPrism> EditableSections(BrepBody body)
    {
        var found = new List<StepPrism>();
        try
        {
            var bottom = body.Topology.Vertices.Min(v => body.TryGetVertexPoint(v.Id, out var p) ? p.Z : throw Refuse("Missing vertex."));
            foreach (var s in Sections(body, bottom, local: true))
            {
                var proof = s.Proof;
                if (proof.Kind is not ("Pocket" or "Slot" or "Boss") ||
                    body.Bindings.GetFaceBinding(new(proof.CapFace)).SourceStepEntityId is not { } entity ||
                    Dimensions(s.Curves) is not { } shape) continue;
                var boss = proof.Kind == "Boss";
                var cap = body.Topology.GetFace(new(proof.CapFace));
                if (!boss && cap.LoopIds.Count != 1) continue;
                found.Add(new(entity, proof.CapFace, proof.WallFaces, s.Deck.Value, boss,
                    boss ? proof.From : proof.To, bottom, proof.To - proof.From, shape, cap.LoopIds.Count - 1));
            }
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
        { return []; }
        return found;
    }

    private static StepFootprint? Dimensions(LineArcProfileCurve2D[] curves)
    {
        if (curves is [LineArcFullCircle2D circle])
            return new("Circle", circle.Center.X, circle.Center.Y, 2 * circle.Radius, 2 * circle.Radius, circle.Radius);
        var lines = curves.OfType<LineArcLineSegment2D>().ToArray();
        var arcs = curves.OfType<LineArcCircularArc2D>().ToArray();
        if (lines.Length + arcs.Length != curves.Length || lines.Length is not (2 or 4) ||
            lines.Any(l => Near(l.Start.X,l.End.X) == Near(l.Start.Y,l.End.Y))) return null;
        var points = lines.SelectMany(l => new[] { l.Start, l.End }).ToArray();
        var x0 = points.Min(p=>p.X); var x1 = points.Max(p=>p.X);
        var y0 = points.Min(p=>p.Y); var y1 = points.Max(p=>p.Y);
        var r = arcs.FirstOrDefault()?.Radius ?? 0;
        bool slot = lines.Length == 2;
        if (slot)
        {
            if (arcs.Length != 2) return null;
            if (Near(lines[0].Start.Y, lines[0].End.Y)) { x0 -= r; x1 += r; }
            else { y0 -= r; y1 += r; }
            if (!Near(Math.Min(x1-x0,y1-y0),2*r)) return null;
        }
        else if (arcs.Length is not (0 or 4)) return null;
        // Verify every rail spans the exact tangent points of the candidate.
        bool Span(double a,double b,double lo,double hi) => Near(Math.Min(a,b),lo+r) && Near(Math.Max(a,b),hi-r);
        foreach (var line in lines)
        {
            var a = line.Start; var b = line.End;
            if (Near(a.X,b.X) ? !(Near(a.X,x0) || Near(a.X,x1)) || !Span(a.Y,b.Y,y0,y1)
                : !(Near(a.Y,y0) || Near(a.Y,y1)) || !Span(a.X,b.X,x0,x1)) return null;
        }
        foreach (var arc in arcs)
        {
            if (!Near(arc.Radius,r) || !Near(Math.Abs(arc.SweepAngleRadians), slot ? Math.PI : Math.PI/2) ||
                !(Near(arc.Center.X,x0+r) || Near(arc.Center.X,x1-r)) ||
                !(Near(arc.Center.Y,y0+r) || Near(arc.Center.Y,y1-r))) return null;
            var mid = arc.StartAngleRadians + arc.SweepAngleRadians/2;
            if ((arc.Center.X-(x0+x1)/2)*Math.Cos(mid) + (arc.Center.Y-(y0+y1)/2)*Math.Sin(mid) <= 0) return null;
        }
        return new(slot ? "Slot" : r > 0 ? "RoundedRect" : "Rect", (x0+x1)/2,(y0+y1)/2,x1-x0,y1-y0,r);
    }
}
