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

    internal static string Draw(FirmamentEquationSurface law, SurfaceReviewReport report)
    {
        var spline = law.Construction.Support.BSplineSurfaceWithKnots!;
        var jets = new CubicSurfaceJets(spline);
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
        Text(870,92,$"Peak position {Metric(report.PositionMm.Value*1000)} µm     /     Normal {Metric(report.NormalDegrees.Value)}°",19);
        Heading(50,171,"01    Equation");
        Heading(510,171,"02    Fitted spline");
        Heading(970,171,"03    Reflection error");
        var (source,fit,heat) = Raster(law,jets);
        Image(50,source);
        Image(510,fit);
        Image(970,heat);
        Text(50,562,"Orthographic zebra stripes   /   same camera and light field on both surfaces");
        Text(970,562,$"UV   ·   0 to 0.05°   ·   Peak {Metric(report.ReflectionDegrees.Value)}°");
        Heading(50,639,"04    Section curvature");
        var station = report.CurvatureErrorPerMm.V;
        Text(50,672,$"U section at normalized V = {F(station)}   ·   Equation in teal, fit in orange");
        Comb(svg,law,jets,station);
        Heading(820,639,"05    Continuity across knots");
        var g2 = report.Joins.Count(j => j.Status == "G2WithinSampledTolerance");
        var g1 = report.Joins.Count(j => j.Status == "G1");
        Text(820,678,report.Joins.Count == 0 ? "Single span   ·   No internal joins" :
            $"{g2} sampled G2    /    {g1} G1 only    /    {report.Joins.Count-g2-g1} below G1");
        void Peak(int y,string label,SurfacePeak value)
        {
            Text(820,y,label,18,"#122d46",600);
            Text(1080,y,Metric(value.Value)+" /mm",18,"#122d46",600);
            Text(820,y+27,$"Normalized U {F(value.U)}    V {F(value.V)}");
        }
        Peak(732,"Peak curvature error",report.CurvatureErrorPerMm);
        if (report.Joins.Count > 0) Peak(815,"Worst curvature jump",report.CurvatureJumpPerMm);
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

    // Both meshes use the same world projection and depth test. The error map
    // stays in UV so that the hidden side of a folded sheet is still visible.
    private static (byte[],byte[],byte[]) Raster(FirmamentEquationSurface law,CubicSurfaceJets jets)
    {
        const int nx=420, ny=165;
        var a = new Node[(nx+1)*(ny+1)];
        var b = new Node[a.Length];
        var heat = new byte[Width*Height*4];
        for (var j=0; j<=ny; j++)
        for (var i=0; i<=nx; i++)
        {
            var u = i/(double)nx;
            var v = j/(double)ny;
            var k = j*(nx+1)+i;
            var src = Source(law,u,v);
            var fit = jets.Evaluate(u,v);
            a[k] = Project(src);
            b[k] = Project(fit);
            if (i == nx || j == ny) continue;
            var error = SurfaceReview.Angle(SurfaceReview.Reflection(Normal(src)),SurfaceReview.Reflection(Normal(fit)));
            var t = Math.Sqrt(Math.Min(1,error/.05));
            for (int r=0;r<4;r++)
            for (int c=0;c<2;c++)
            {
                int m = 4*((Height-1-j*4-r)*Width+i*2+c);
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
                nodes[k] = node with { X = Width*.5+scale*(node.X-(minX+maxX)*.5),
                    Y = Height*.5-scale*(node.Y-(minY+maxY)*.5) };
                if (k <= nx || k%(nx+1)==0) continue;
                Triangle(nodes[k-nx-2],nodes[k-nx-1],nodes[k],pixels,depth);
                Triangle(nodes[k-nx-2],nodes[k],nodes[k-1],pixels,depth);
            }
            return pixels;
        }
        return (Paint(a),Paint(b),heat);
    }

    private static void Triangle(Node a,Node b,Node c,byte[] pixels,double[] depth)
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

    private static void Comb(StringBuilder svg,FirmamentEquationSurface law,CubicSurfaceJets jets,double v)
    {
        const int count=256;
        var data = new List<(Vector3D Point,Vector3D K,bool Fit)>();
        for (int i=0;i<=count;i++)
        foreach (var fit in new[]{false,true})
        {
            var u = i/(double)count;
            var jet = fit ? jets.Evaluate(u,v) : Source(law,u,v);
            if (!jet.Du.TryNormalize(out var tangent)) throw new InvalidOperationException("Singular section tangent.");
            var k = (jet.Duu-tangent*jet.Duu.Dot(tangent))*(1/jet.Du.LengthSquared);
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
            drawing.Append("M"+string.Join(" L",row.Select(p=>XY(p.Point-p.K*gain))));
            svg.AppendLine($"""<path d="{drawing}" fill="none" stroke="{color}" stroke-width="{(fit?"1.3":"2.6")}"/>""");
        }
        svg.AppendLine($"""<path d="M{string.Join(" L",data.Where(p=>p.Fit).Select(p=>XY(p.Point)))}" fill="none" stroke="#122d46" stroke-width="1.4"/>""");
    }
}
