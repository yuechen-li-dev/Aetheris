using System.Globalization;
using System.Security;
using System.Text;
using Aetheris.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Surfacing;

namespace Aetheris.CLI;

internal static class SurfaceReviewSheet
{
    private const int Width = 840, Height = 660;
    private static readonly Vector3D Eye = SurfaceReview.Eye;
    private static readonly Vector3D Right = new Vector3D(-Eye.Y,Eye.X,0) * (1/Math.Sqrt(Eye.X*Eye.X+Eye.Y*Eye.Y));
    private static readonly Vector3D Up = Eye.Cross(Right);
    private static string F(double x) => x.ToString("0.#####",CultureInfo.InvariantCulture);
    private static string Metric(double x) => x.ToString("G4",CultureInfo.InvariantCulture);
    private static string Escape(string label) => SecurityElement.Escape(label)!;

    internal static string Draw(FirmamentEquationSurface law, SurfaceReviewReport report,IReadOnlyList<FirmamentEquationSurface> laws,PanelIr? panel)
    {
        var spline = panel?.RealizedSpline ?? law.Construction.Support.BSplineSurfaceWithKnots!;
        var jets = new CubicSurfaceJets(spline);
        CubicSurfaceJets Parent(string id) => new(laws.Single(s=>s.StableId==id).Construction.Support.BSplineSurfaceWithKnots!);
        var blend = report.Blend;
        var strip = blend == null ? null : new Strip(Parent(blend.Start),jets,Parent(blend.End),blend);
        var svg = new StringBuilder();
        void Text(int x,int y,string label,int size=17,string color="#526478",int weight=400) =>
            svg.AppendLine($"""<text x="{x}" y="{y}" font-size="{size}" font-weight="{weight}" fill="{color}">{Escape(label)}</text>""");
        void Heading(int x,int y,string label) => Text(x,y,label,22,"#122d46",700);
        void Image(int x,byte[] pixels)
        {
            using var png = new MemoryStream();
            BgraPng.Write(png,Width,Height,pixels,Width*4);
            svg.AppendLine($"""<image x="{x}" y="200" width="420" height="330" xlink:href="data:image/png;base64,{Convert.ToBase64String(png.ToArray())}"/>""");
        }
        svg.AppendLine("""<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="1440" height="960" viewBox="0 0 1440 960" font-family="Segoe UI,Arial,sans-serif">""");
        svg.AppendLine("""<rect width="1440" height="960" fill="#f8fafb"/><path d="M50 124H1390M50 589H1390M50 876H1390" stroke="#bfceda"/>""");
        Text(50,46,"AETHERIS     /     SURFACE REVIEW",16,"#09695f",700);
        Text(50,96,law.Name.Length > 42 ? law.Name[..39]+"…" : law.Name,32,"#112c47",700);
        Text(870,53,$"{law.Certificate.ControlCountU} × {law.Certificate.ControlCountV} controls     /     {report.Samples} one-sided samples",19);
        if (panel?.Trim is { } trim)
        {
            var evidence=trim.Evidence;
            Text(870,92,$"{panel.StableId}    /    {evidence.Plane} projection",19);
            Heading(50,171,"01    Trimmed sheet");
            Heading(510,171,"02    Unwrapped stripes");
            Heading(970,171,"03    Normal curvature");
            var (world,uv,curvature,limit)=Raster(law,jets,null,trim);
            Image(50,world);
            Image(510,uv);
            Image(970,curvature);
            var traces=trim.Traces(800).ToArray();
            var trace=traces.SelectMany(x=>x).ToArray();
            var path=string.Join(" M",traces.Select(line=>string.Join(" L",line.Select(p=>F(510+420*p.U)+","+F(530-330*p.V)))));
            svg.AppendLine($"""<path d="M{path}" fill="none" stroke="#d8631e" stroke-width="2.4"/>""");
            Text(50,562,"Zebra reflections    /    Orange marks the projected boundary in parameter space");
            Text(970,562,$"Retained UV   ·   |kV|   ·   0 to {Metric(limit)} /mm");
            Heading(50,639,"04    Depth along the cut");
            var depth=trace.Select(p=>jets.Evaluate(p.U,p.V).Point).Select(p=>evidence.Plane switch
                { "XY"=>p.Z, "XZ"=>p.Y, _=>p.X }).ToArray();
            double low=depth.Min(),high=depth.Max();
            Text(50,674,$"From {F(low)} to {F(high)} mm   /   increasing edge parameter");
            // A clip can leave several separate portions of the outline.
            // Start a new stroke instead of implying a depth jump across a gap.
            var profile=string.Concat(depth.Select((z,i)=>(i==0 ? "" : i%traces[0].Count==0 ? " M" : " L")+
                F(52+685d*i/(trace.Length-1))+","+F(840-125*(z-low)/Math.Max(1e-9,high-low))));
            svg.AppendLine($"""<path d="M{profile}" fill="none" stroke="#00877c" stroke-width="3"/>""");
            Heading(820,639,"05    Boundary checks");
            Text(820,676,evidence.Outline,18,"#09695f",600);
            Text(820,720,$"{evidence.RetainedSide} · {trim.LoopCount} wires   /   {panel.BoundaryEdges.Count} edges   /   {evidence.Spans} spans");
            Text(820,767,$"Peak projection error    {Metric(evidence.MaximumProjectionErrorMm)} mm");
            Text(820,813,$"Peak curve-to-surface gap    {Metric(evidence.MaximumLiftErrorMm)} mm");
            Text(50,921,evidence.RecessMm>0
                ? $"Normal recess {F(evidence.RecessMm)} mm    /    Peak sampled offset error {Metric(evidence.MaximumRecessResidualMm)} mm"
                : evidence.GapMm>0 ? $"Projected panel gap {F(evidence.GapMm)} mm    /    {F(evidence.GapMm/2)} mm per side"
                : "Trim errors are sampled on the realized spline. Check the fit to the design source separately.");
            return svg.AppendLine("</svg>").ToString();
        }
        if (blend != null) Text(870,92,$"Boundary law residual {Metric(report.PositionMm.Value)} mm",19);
        else Text(870,92,$"Peak position {Metric(report.PositionMm.Value*1000)} µm     /     Normal {Metric(report.NormalDegrees.Value)}°",19);
        Heading(50,171,strip == null ? "01    Equation" : "01    Joined surfaces");
        Heading(510,171,strip == null ? "02    Fitted spline" : "02    Unwrapped stripes");
        Heading(970,171,strip == null ? "03    Reflection error" : "03    Normal curvature");
        var (source,fit,heat,peak) = Raster(law,jets,strip);
        Image(50,source);
        Image(510,fit);
        Image(970,heat);
        Text(50,562,strip != null ? "Zebra reflections    /    Green ticks mark the two rails in the unwrapped view" : "Orthographic zebra stripes   /   same camera and light field on both surfaces");
        Text(970,562,strip != null ? $"Blend UV   ·   |kV|   ·   0 to {Metric(peak)} /mm" : $"UV   ·   0 to 0.05°   ·   Peak {Metric(report.ReflectionDegrees.Value)}°");
        Heading(50,639,"04    Section curvature");
        var station = strip == null ? report.CurvatureErrorPerMm.V : .5;
        Text(50,672,strip != null ? "V section at U = 0.5    ·    Supports in teal, transition in orange" : $"U section at normalized V = {F(station)}   ·   Equation in teal, fit in orange");
        Comb(svg,law,jets,station,strip);
        Heading(820,639,strip == null ? "05    Continuity across knots" : "05    Boundary continuity");
        var g2 = report.Joins.Count(j => j.Status == "G2WithinSampledTolerance");
        var g1 = report.Joins.Count(j => j.Status == "G1");
        Text(820,678,report.Joins.Count == 0 ? "Single span   ·   No internal joins" :
            $"Knots    /    {g2} sampled G2    /    {g1} G1 only    /    {report.Joins.Count-g2-g1} below G1");
        void Peak(int y,string label,SurfacePeak value)
        {
            Text(820,y,label,18,"#122d46",600);
            Text(1080,y,Metric(value.Value)+" /mm",18,"#122d46",600);
            Text(820,y+27,$"Normalized U {F(value.U)}    V {F(value.V)}");
        }
        if (blend != null)
        {
            void Seam(int y,string label,SurfaceJoin seam)
            {
                var grade = seam.Status == "G2WithinSampledTolerance" ? "Sampled G2" : seam.Status;
                Text(820,y,label+"    /    "+grade,18,"#09695f",600);
                Text(820,y+25,$"{Metric(seam.GapMm.Value)} mm    ·    {Metric(seam.NormalDegrees.Value)}°    ·    {Metric(seam.CurvatureJumpPerMm.Value)} /mm");
            }
            Seam(718,"Start rail",blend.StartJoin);
            Seam(783,"End rail",blend.EndJoin);
            Text(820,853,$"Peak internal jump    {Metric(report.CurvatureJumpPerMm.Value)} /mm");
            foreach (var y in new[]{266,464})
                svg.AppendLine($"""<path d="M499 {y}h11 M930 {y}h11" stroke="#00877c" stroke-width="4"/>""");
        }
        else
        {
            Peak(732,"Peak curvature error",report.CurvatureErrorPerMm);
            if (report.Joins.Count > 0) Peak(815,"Worst curvature jump",report.CurvatureJumpPerMm);
        }
        Text(50,921,"Sampled tolerances    /    Position 0.0000001 mm     ·     Normal 0.001°     ·     Curvature 0.000001 /mm");
        return svg.AppendLine("</svg>").ToString();
    }

    private static PatchJet2 Source(FirmamentEquationSurface law,double u,double v) =>
        law.Source.EvaluateJet2(law.Domain.U.Map(u),law.Domain.V.Map(v));

    private static Vector3D Normal(PatchJet2 jet) => jet.IsRegular && jet.Du.Cross(jet.Dv).TryNormalize(out var n)
        ? n : throw new InvalidOperationException("Undefined normal in surface review.");

    private readonly record struct Node(double X,double Y,double Depth,double Light);
    private static Node Project(PatchJet2 jet)
    {
        var p = jet.Point-Point3D.Origin;
        var ray = SurfaceReview.Reflection(Normal(jet));
        return new(p.Dot(Right),p.Dot(Up),p.Dot(Eye),ray.X*.89+ray.Z*.456);
    }

    // Reserve a fifth of the review domain for each support, clipping long
    // surfaces locally so the boundary behavior remains visible.
    private sealed class Strip(CubicSurfaceJets start,CubicSurfaceJets middle,CubicSurfaceJets end,CurvatureBlendEvidence evidence)
    {
        private static double Fraction(CubicSurfaceJets side,double v,CubicSurfaceJets middle)
        {
            var chord = (middle.Evaluate(.5,1).Point-middle.Evaluate(.5,0).Point).Length;
            return Math.Min(1,.6*chord/side.Evaluate(.5,v).Dv.Length);
        }
        private readonly double before = Fraction(start,1,middle), after = Fraction(end,0,middle);
        // Match display speed on both sides of the seam. Linear rescaling
        // of the lands would introduce an artificial kink into the stripes.
        private static double Offset(double t,double span,double speed)
        {
            double slope = speed/3;
            return span*(slope*t/(span*(1-t)+slope*t));
        }
        private static double Speed(double u,double left,double? right) => left*(1-u)+(right ?? left)*u;
        public PatchJet2 At(double u,double t) => t < .2
            ? start.Evaluate(u,1-Offset(1-5*t,before,Speed(u,evidence.StartSpeed,evidence.AtU1?.StartSpeed)))
            : t > .8 ? end.Evaluate(u,Offset(5*t-4,after,Speed(u,evidence.EndSpeed,evidence.AtU1?.EndSpeed)))
            : middle.Evaluate(u,Math.Clamp((5*t-1)/3,0,1));
    }

    // Both meshes use the same world projection and depth test. The error map
    // stays in UV so that the hidden side of a folded sheet is still visible.
    private static (byte[],byte[],byte[],double) Raster(FirmamentEquationSurface law,CubicSurfaceJets jets,Strip? strip,ProjectedTrim? trim=null)
    {
        const int nx=420, ny=165;
        var unwrapped=strip!=null || trim!=null;
        var a = new Node[(nx+1)*(ny+1)];
        var b = new Node[a.Length];
        var heat = new byte[Width*Height*4];
        var values = new double[nx*ny];
        for (var j=0; j<=ny; j++)
        for (var i=0; i<=nx; i++)
        {
            var u = i/(double)nx;
            var v = j/(double)ny;
            var k = j*(nx+1)+i;
            var fit = jets.Evaluate(u,v);
            var src = trim!=null ? fit : strip?.At(u,v) ?? Source(law,u,v);
            a[k] = Project(src);
            b[k] = !unwrapped ? Project(fit) : a[k] with { X=u*Width,Y=v*Height };
            if (i == nx || j == ny) continue;
            if (trim!=null && !trim.Contains(u,v)) continue;
            values[j*nx+i] = !unwrapped
                ? SurfaceReview.Angle(SurfaceReview.Reflection(Normal(src)),SurfaceReview.Reflection(Normal(fit)))
                : Math.Abs(fit.Dvv.Dot(Normal(fit)))/fit.Dv.LengthSquared;
        }
        var peak = !unwrapped ? .05 : values.Max();
        for (var j=0; j<ny; j++)
        for (var i=0; i<nx; i++)
        {
            var t = peak == 0 ? 0 : Math.Sqrt(Math.Min(1,values[j*nx+i]/peak));
            for (int r=0;r<4;r++)
            for (int c=0;c<2;c++)
            {
                int m = 4*((Height-1-j*4-r)*Width+i*2+c);
                if (trim!=null && !trim.Contains((i*2+c+.5)/Width,(j*4+r+.5)/Height)) continue;
                heat[m] = (byte)(80+90*Math.Sin(Math.PI*t)-35*t);
                heat[m+1] = (byte)(48+125*Math.Sin(Math.PI*t)+55*t);
                heat[m+2] = (byte)(15+235*t*t);
                heat[m+3] = 255;
            }
        }
        var minX = a.Min(n=>n.X);
        var maxX = a.Max(n=>n.X);
        var minY = a.Min(n=>n.Y);
        var maxY = a.Max(n=>n.Y);
        var scale = Math.Min((Width-32)/(maxX-minX),(Height-32)/(maxY-minY));
        byte[] Paint(Node[] nodes)
        {
            var pixels = new byte[Width*Height*4];
            var depth = Enumerable.Repeat(double.NegativeInfinity,Width*Height).ToArray();
            for (var k=0; k<nodes.Length; k++)
            {
                var node = nodes[k];
                nodes[k] = unwrapped && nodes == b ? node with { Y = Height-node.Y } : node with { X = Width*.5+scale*(node.X-(minX+maxX)*.5),
                    Y = Height*.5-scale*(node.Y-(minY+maxY)*.5) };
                if (k <= nx || k%(nx+1)==0) continue;
                var u=(k%(nx+1)-1)/(double)nx;
                var v=(k/(nx+1)-1)/(double)ny;
                Triangle(nodes[k-nx-2],nodes[k-nx-1],nodes[k],pixels,depth,trim,u,v,1d/nx,1d/ny,true);
                Triangle(nodes[k-nx-2],nodes[k],nodes[k-1],pixels,depth,trim,u,v,1d/nx,1d/ny,false);
            }
            return pixels;
        }
        return (Paint(a),Paint(b),heat,peak);
    }

    private static void Triangle(Node a,Node b,Node c,byte[] pixels,double[] depth,
        ProjectedTrim? trim,double u,double v,double du,double dv,bool lower)
    {
        double dx=b.X-a.X, dy=b.Y-a.Y, ex=c.X-a.X, ey=c.Y-a.Y;
        var det = dx*ey-ex*dy;
        if (Math.Abs(det)<1e-12) return;
        int x0 = Math.Max(0,(int)Math.Ceiling(Math.Min(a.X,Math.Min(b.X,c.X))));
        int x1 = Math.Min(Width-1,(int)Math.Max(a.X,Math.Max(b.X,c.X)));
        int y0 = Math.Max(0,(int)Math.Ceiling(Math.Min(a.Y,Math.Min(b.Y,c.Y))));
        int y1 = Math.Min(Height-1,(int)Math.Max(a.Y,Math.Max(b.Y,c.Y)));
        for (int y=y0; y<=y1; y++)
        for (int x=x0; x<=x1; x++)
        {
            var s = ((x-a.X)*ey-(y-a.Y)*ex)/det;
            var t = ((y-a.Y)*dx-(x-a.X)*dy)/det;
            if (s < -1e-9 || t < -1e-9 || s+t>1+1e-9) continue;
            if (trim!=null && !trim.Contains(u+du*(lower ? s+t : s),v+dv*(lower ? t : s+t))) continue;
            var k = y*Width+x;
            var z = a.Depth+s*(b.Depth-a.Depth)+t*(c.Depth-a.Depth);
            if (z <= depth[k]) continue;
            depth[k] = z;
            var phase = a.Light+s*(b.Light-a.Light)+t*(c.Light-a.Light);
            // Integrate across a pixel near grazing angles to suppress stripe aliasing.
            double d1 = b.Light-a.Light, d2 = c.Light-a.Light;
            var frequency = 12*Math.PI;
            var width = frequency*(Math.Abs(d1*ey-d2*dy)+Math.Abs(d2*dx-d1*ex))/Math.Abs(det);
            var h = Math.Clamp(.5+Math.Cos(frequency*phase)/Math.Max(.25,width),0,1);
            if (width > Math.PI) h = .5;
            pixels[k*4] = (byte)(72+158*h);
            pixels[k*4+1] = (byte)(45+166*h);
            pixels[k*4+2] = (byte)(20+166*h);
            pixels[k*4+3] = 255;
        }
    }

    private static void Comb(StringBuilder svg,FirmamentEquationSurface law,CubicSurfaceJets jets,double v,Strip? strip)
    {
        var count = strip == null ? 256 : 300;
        var data = new List<(Vector3D Point,Vector3D K,bool Fit)>();
        for (int i=0;i<=count;i++)
        foreach (var fit in new[]{false,true})
        {
            var u = i/(double)count;
            if (strip != null && fit != (u >= .2 && u <= .8)) continue;
            var jet = strip?.At(v,u) ?? (fit ? jets.Evaluate(u,v) : Source(law,u,v));
            var d = strip == null ? jet.Du : jet.Dv;
            var dd = strip == null ? jet.Duu : jet.Dvv;
            if (!d.TryNormalize(out var tangent)) throw new InvalidOperationException("Singular section tangent.");
            var k = (dd-tangent*dd.Dot(tangent))*(1/d.LengthSquared);
            data.Add((jet.Point-Point3D.Origin,k,fit));
        }
        var origin = data[0].Point;
        var chord = data.MaxBy(p => (p.Point-origin).Length).Point-origin;
        if (!chord.TryNormalize(out var x)) throw new InvalidOperationException("Collapsed section.");
        var transverse = data.Select(p=>p.Point-origin).Select(p=>p-x*x.Dot(p)).MaxBy(p=>p.Length);
        if (!transverse.TryNormalize(out var y)) y = Normal(Source(law,.5,v));
        var peak = data.Max(p=>p.K.Length);
        var gain = peak == 0 ? 0 : .15*chord.Length/peak;
        var points = data.SelectMany(p=>new[]{p.Point,p.Point-p.K*gain}).ToArray();
        var left = points.Min(p=>p.Dot(x));
        var bottom = points.Min(p=>p.Dot(y));
        var width = points.Max(p=>p.Dot(x))-left;
        var height = points.Max(p=>p.Dot(y))-bottom;
        var scale = Math.Min(680/width,145/height);
        string XY(Vector3D p) => F(393+scale*(p.Dot(x)-left-width/2))+","+F(770-scale*(p.Dot(y)-bottom-height/2));
        foreach (var fit in new[]{false,true})
        {
            var row = data.Where(p=>p.Fit==fit).ToArray();
            var color = fit ? "#cd5523" : "#00877c";
            var drawing = new StringBuilder();
            for (int i=fit ? 1 : 0; i<row.Length; i+=2)
                drawing.Append("M"+XY(row[i].Point)+"L"+XY(row[i].Point-row[i].K*gain));
            if (strip != null)
            {
                // Keep the two separated support combs disconnected.
                var split = fit ? row.Length : row.Length/2;
                void Envelope(IEnumerable<(Vector3D Point,Vector3D K,bool Fit)> part) =>
                    drawing.Append("M"+string.Join(" L",part.Select(p=>XY(p.Point-p.K*gain))));
                Envelope(row.Take(split));
                if (!fit) Envelope(row.Skip(split));
            }
            else drawing.Append("M"+string.Join(" L",row.Select(p=>XY(p.Point-p.K*gain))));
            svg.AppendLine($"""<path d="{drawing}" fill="none" stroke="{color}" stroke-width="{(fit?"1.3":"2.6")}"/>""");
        }
        svg.AppendLine($"""<path d="M{string.Join(" L",data.Where(p=>strip != null || p.Fit).Select(p=>XY(p.Point)))}" fill="none" stroke="#122d46" stroke-width="1.4"/>""");
    }
}
