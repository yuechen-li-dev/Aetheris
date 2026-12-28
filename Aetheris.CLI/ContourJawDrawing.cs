using System.Globalization;
using System.Text;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI;

internal static class ContourJawDrawing
{
    internal static string Render(GripSection part,ContourJawPair pair)
    {
        string F(double x)=>x.ToString("0.######",CultureInfo.InvariantCulture);
        string P(MillPoint p)=>F(p.X)+" "+F(-p.Y);
        string Path(IEnumerable<MillMove> spans)
        {
            var path=new StringBuilder();
            foreach(var m in spans)
            {
                if(path.Length==0)path.Append("M"+P(m.Start));
                if(m.Center is not { } c){path.Append(" L"+P(m.End));continue;}
                string r=F(double.Hypot(c.X-m.Start.X,c.Y-m.Start.Y));
                string arc=$" A{r} {r} 0 ";
                string dir=m.Sweep>0?"0 ":"1 ";
                bool circle=Math.Abs(m.Sweep)>=Math.Tau-1e-8;
                if(circle)path.Append(arc+"0 "+dir+P(new(2*c.X-m.Start.X,2*c.Y-m.Start.Y)));
                path.Append(arc+(!circle && Math.Abs(m.Sweep)>Math.PI?"1 ":"0 ")+dir+P(m.End));
            }
            return path.ToString();
        }
        var center=new MillPoint(pair.Fixed.Installation.X,(pair.Fixed.Installation.Y+pair.Moving.Installation.Y)/2);
        var span=pair.Fixed.Boundary.Max(m=>m.Start.X)*2;
        var scale=Math.Min(920/span,620/pair.Opening);
        var svg=new StringBuilder();
        svg.AppendLine("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1000 800" font-family="Segoe UI, sans-serif" fill="#192d40">
            <rect width="100%" height="100%" fill="#f8f9fa"/>
            <text x="38" y="40" font-size="23" font-weight="bold">Grip section · top view</text>
            """);
        svg.AppendLine($"<text x='962' y='40' font-size='18' text-anchor='end'>{F(pair.Opening)} mm opening · {F(pair.Grip)} mm grip</text>");
        svg.AppendLine($"<g transform='translate(500 380) scale({F(scale)}) translate({F(-center.X)} {F(center.Y)})' stroke='#192d40' stroke-width='{F(1.2/scale)}'>");
        var overlay=new StringBuilder();
        foreach(var jaw in new[]{pair.Fixed,pair.Moving})
        {
            var p=jaw.Installation;
            string transform=$"translate({F(p.X)} {F(-p.Y)}) rotate({p.RotationDegrees})";
            double depth=jaw.Seat+jaw.Wall;
            svg.AppendLine($"<g transform='{transform}'><rect x='{F(-span/2)}' y='{F(-depth/2)}' width='{F(span)}' height='{F(depth)}' fill='#d6e2e9'/><path d='{Path(jaw.Boundary)} Z' fill='#7695aa'/></g>");
            var contacts=jaw.Boundary.SkipWhile(m=>m.Center==null).TakeWhile(m=>m.Center!=null || Math.Abs(m.Start.Y-m.End.Y)<1e-8);
            overlay.AppendLine($"<path transform='{transform}' d='{Path(contacts)}' stroke='#ffac24' stroke-width='{F(5/scale)}' fill='none'/>");
        }
        var profile=Path(part.Outline.Select(s=>s.Curve))+" Z"+string.Concat(part.Holes.Select(h=>Path(h)+" Z"));
        svg.AppendLine($"<path d='{profile}' fill='#174f54' fill-rule='evenodd'/>");
        if(pair.Stop is { } stop)
            svg.AppendLine($"<circle cx='{F(stop.Center.X)}' cy='{F(-stop.Center.Y)}' r='{F(stop.Diameter/2)}' fill='#dd6549'/>");
        svg.Append(overlay).AppendLine("</g>");
        var label=pair.Stop!=null?$"Red · Ø{F(pair.Stop.Diameter)} mm stop required. Mount separately.":
            pair.ConstrainedXYTheta?"Planar motion constrained by both jaws.":"Underconstrained · add a locator.";
        svg.AppendLine($"<text x='38' y='738' font-size='19' font-weight='bold'>Gold · nominal contact</text><text x='962' y='738' font-size='19' text-anchor='end'>{label}</text>");
        svg.AppendLine("<text x='38' y='772' font-size='16'>Fixed jaw above · moving jaw below · verify clamping, hardware and tolerances independently</text></svg>");
        return svg.ToString();
    }
}
