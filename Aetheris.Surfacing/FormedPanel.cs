using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public static partial class SurfacePatchBrepMaterializer
{
    private static BSpline3Curve ReverseSpline(BSpline3Curve c) =>
        Curve(c.Degree,c.ControlPoints.Reverse().ToArray(),c.KnotMultiplicities,c.KnotValues,true);

    private static PcurveGeometry ReverseTrace(PcurveGeometry trace) =>
        trace.PolynomialCurve is { } spline
            ? PcurveGeometry.Polynomial(new(0,1),ReverseSpline(spline))
            : PcurveGeometry.Line(new(0,1),trace.Evaluate(1),trace.Evaluate(0));

    internal static SheetSegment ReverseSegment(SheetSegment segment) =>
        new(segment.Name,ReverseSpline(segment.Curve),ReverseTrace(segment.Trace));

    /// <summary>Close a retained spline insert against a normal-offset back.
    /// A return adds an outer wall, end strip and inner wall around the free rim.
    /// The stitching boundary stays inside each skin and never gets a wall.</summary>
    public static BrepBody Form(IReadOnlyList<PanelIr> panels)
    {
        if (panels.Count==0 || panels[0] is not { Thickness: >0, SolidReturnDepth: >=0 } first ||
            panels.Count>1 && first.Stitch==null ||
            panels.Any(p=>p.Stitch!=first.Stitch || p.SolidReturnDepth!=first.SolidReturnDepth ||
                p.BendRadius!=first.BendRadius || p.HemLength!=first.HemLength || p.Thickness!=first.Thickness || p.Orientation!=first.Orientation || p.Material!=first.Material))
            throw new ArgumentException("Build one solid panel or stitch group per model. Match form, thickness, returnDepth, bendRadius, hemLength, material and orientation on every member.");
        var gauge=first.Thickness.Value;
        var depth=first.SolidReturnDepth.Value;
        var same=first.Orientation.SameSense;
        var radius=first.BendRadius;
        var hem=first.HemLength;
        var outerRadius=radius+gauge;
        if (!(radius>=0 && hem>=0 && double.IsFinite(hem)) || (hem>0 && radius==0) ||
            radius>0 && !(hem>0 ? depth>=2*outerRadius : depth>outerRadius))
            throw new ArgumentException("Exceed the outside bend radius (bendRadius + thickness) for a return. Allow at least twice that radius for an open hem. Increase returnDepth or reduce bendRadius.");
        var patches=new List<(BSplineSurfaceWithKnots,ProjectedTrim?)>();
        var senses=new List<bool>();
        PeriodicOutline? inset=null;
        PeriodicOutline.HemGuide? guide=null;
        var seams=panels.Count>1 ? new ProjectedTrim.OffsetSeams() : null;
        void Add(BSplineSurfaceWithKnots net,ProjectedTrim? trim,bool aligned)
        {
            patches.Add((net,trim));
            senses.Add(aligned);
        }
        foreach(var panel in panels)
        {
            if (panel.Trim is not { SourceOutline: { } source, Evidence.RetainedSide: "Inside" } face ||
                panel.SurfaceConstruction.Support.BSplineSurfaceWithKnots is not { } master)
                throw new ArgumentException("Use form: Solid on a retained Inside PeriodicCubic outline. Export the surround separately.");
            var ev=face.Evidence;
            var rim=source.GapOn==null ? source : source.Rim(true);
            if (depth>0)
            {
                if (depth<=gauge || ev.RecessMm>0 || panels.Count>1 && source.GapOn==null)
                    throw new ArgumentException("A return needs a flush panel and depth greater than thickness. For stitched returns use a measured gap with a common gapOn skin.");
                inset??=radius>0 ? source.BendContact(outerRadius,ev.Plane,master,same)
                    : source.Inset(gauge,ev.Plane,master);
                if (hem>0) guide??=source.LipGuide(inset,ev.Plane,master,hem,same,gauge);
                if (radius>0)
                    face=ProjectedTrim.Clip(master,ev.Outline,ev.Plane,[],true,inset);
            }
            ProjectedTrim Offset(PeriodicOutline path,double distance) =>
                ProjectedTrim.Project(master,ev.Outline,ev.Plane,[],true,path,distance,same,seams);
            if (ev.RecessMm>0 && seams!=null) face=Offset(rim,ev.RecessMm);
            var back=Offset(inset ?? rim,ev.RecessMm+gauge);
            Add(face.RecessedSupport ?? master,face,same);
            Add(back.RecessedSupport!,back,!same);
            if (face.LoopCount!=1 || back.LoopCount!=1 ||
                !back.Segments.Select(e=>e.Name).SequenceEqual(face.Segments.Select(e=>e.Name)))
                throw new ArgumentException("The inset changes the rim or seam layout. Move the seam or reduce thickness.");
            for(int i=0;i<face.Segments.Count;i++)
            {
                if (!face.Segments[i].Name.StartsWith("Trim",StringComparison.Ordinal))
                {
                    if (panels.Count==1) throw new ArgumentException("The insert crosses a support edge. Extend the support or stitch the neighboring panel.");
                    continue;
                }
                var outside=face.Segments[i];
                var inside=back.Segments[i];
                if (depth==0)
                    Add(Bridge(outside.Curve,inside.Curve),null,!same);
                else if (radius>0)
                {
                    foreach(var strip in BentRim(master,outside,inside,same,gauge,depth,radius,hem,guide))
                        Add(strip,null,!same);
                }
                else
                {
                    double distance=same ? -depth : depth;
                    var (end,lip)=ProjectedTrim.ReturnRails(master,outside,inside,distance,gauge);
                    Add(Bridge(outside.Curve,end),null,!same);
                    Add(Bridge(end,lip),null,!same);
                    Add(Bridge(lip,inside.Curve),null,!same);
                }
            }
        }
        var body=BuildSheets(patches,senses);
        var validation=BrepBindingValidator.Validate(body,true);
        if (!validation.IsSuccess) throw new ArgumentException(string.Join("; ",validation.Diagnostics.Select(d=>d.Message)));
        var traces=BrepPcurveValidator.Validate(body,1e-6,requireEveryCoedge:true);
        if (!traces.IsValid)
            throw new ArgumentException("Panel boundary failed UV reconstruction. "+string.Join("; ",traces.Diagnostics.Take(3)));
        return body;
    }

    // Edges on independently trimmed supports generally use different knots.
    // Restrict the same quintics to a common partition before ruling between
    // their poles. Recheck both boundaries in BuildSheets before sharing.
    private static BSplineSurfaceWithKnots Bridge(BSpline3Curve a,BSpline3Curve b)
    {
        var knots=new List<double>{0};
        foreach(var k in a.KnotValues.Concat(b.KnotValues).Order())
            if (k-knots[^1]>1e-10 && 1-k>1e-10) knots.Add(k);
        knots.Add(1);
        List<Point3D> Refine(BSpline3Curve c)
        {
            var result=new List<Point3D>();
            for(int i=1;i<knots.Count;i++)
            {
                double s=knots[i-1],t=knots[i],h=t-s;
                var poles=ProjectedTrim.QuinticSpan(c.Evaluate(s),c.EvaluateTangent(s)*h,
                    c.Evaluate(t),c.EvaluateTangent(t)*h,c.Evaluate(s+h/3),c.Evaluate(t-h/3));
                result.AddRange(poles[(i==1?0:1)..(i==knots.Count-1?6:5)]);
            }
            return result;
        }
        var rows=Refine(a).Zip(Refine(b),(p,q)=>(IReadOnlyList<Point3D>)new[]{p,q}).ToArray();
        return new(5,1,rows,"RULED_SURFACE",false,false,false,
            [6,..Enumerable.Repeat(4,knots.Count-2),6],[2,2],knots,[0d,1d],"UNSPECIFIED");
    }
}

public sealed partial class ProjectedTrim
{
    // A return only needs its end rail. Fit P(u(t),v(t)) + d N(u(t),v(t))
    // on the actual rim, without approximating a fictitious deep skin.
    internal static (BSpline3Curve End,BSpline3Curve Lip) ReturnRails(
        BSplineSurfaceWithKnots master,SheetSegment outer,SheetSegment inner,double distance,double gauge)
    {
        var jets=new CubicSurfaceJets(master);
        static BSpline3Curve UV(SheetSegment e) => e.Trace.PolynomialCurve
            ?? throw new ArgumentException("Return needs a polynomial trim.");
        var a=UV(outer);
        var b=UV(inner);
        Sample Rail(BSpline3Curve uv,double t)
        {
            var p=uv.Evaluate(t);
            var d=uv.EvaluateTangent(t);
            var j=jets.Evaluate(Math.Clamp(p.X,0,1),Math.Clamp(p.Y,0,1));
            var tangent=j.Du*d.X+j.Dv*d.Y;
            var cross=j.Du.Cross(j.Dv);
            if (!cross.TryNormalize(out var normal))
                throw new ArgumentException("Return crosses a singular surface normal.");
            var dc=(j.Duu*d.X+j.Duv*d.Y).Cross(j.Dv)+j.Du.Cross(j.Duv*d.X+j.Dvv*d.Y);
            var slope=tangent+(dc-normal*normal.Dot(dc))*(distance/cross.Length);
            if (!(slope.Dot(tangent)>0))
                throw new ArgumentException("Return folds along the edge. Reduce returnDepth or ease the local curvature.");
            return new(p,d,j.Point+normal*distance,slope);
        }
        // Normals on a curved skin converge or diverge with depth. Keep
        // the outer rail fixed and constrain the end strip to one gauge.
        Sample Lip(double t)
        {
            var p=Rail(a,t);
            var q=Rail(b,t);
            var delta=q.P-p.P;
            var slope=q.Dp-p.Dp;
            if (!delta.TryNormalize(out var axis) || delta.Dot(inner.Curve.Evaluate(t)-outer.Curve.Evaluate(t))<=0)
                throw new ArgumentException("Return walls cross. Reduce returnDepth or thickness.");
            var derivative=p.Dp+(slope-axis*slope.Dot(axis))*(gauge/delta.Length);
            return new(p.UV,p.Duv,p.P+axis*gauge,derivative);
        }
        var fit=new EdgeFit(null);
        var end=fit.Fit(outer.Name,t=>Rail(a,t),new(a.KnotValues)).Curve;
        var lip=fit.Fit(inner.Name,Lip,new(a.KnotValues.Concat(b.KnotValues))).Curve;
        // Check the wall across its depth, including skew from differing
        // seam parameters. A wide diagonal must not disguise a thin return.
        var knots=lip.KnotValues;
        for(int span=1;span<knots.Count;span++)
        for(int i=0;i<=4;i++)
        {
            var k=SurfaceReview.At(knots,span-1,i*.25);
            var x=outer.Curve.Evaluate(k);
            var y=end.Evaluate(k);
            var toe=lip.Evaluate(k);
            var root=inner.Curve.Evaluate(k);
            var direction=y-x;
            var tangent=outer.Curve.EvaluateTangent(k);
            if (!tangent.Cross(direction).TryNormalize(out var side) ||
                !end.EvaluateTangent(k).Cross(direction).TryNormalize(out var endSide))
                throw new ArgumentException("The return wall is singular.");
            var sign=distance>0 ? -1 : 1;
            if (Math.Abs(sign*endSide.Dot(toe-y)-gauge)>.01 || Math.Abs(sign*side.Dot(root-x)-gauge)>.01 ||
                (toe-root).Dot(direction)<=0 || (toe-y).Dot(root-x)<=0)
                throw new ArgumentException("The return loses wall thickness. Reduce depth or gauge, or move the seam.");
        }
        return (end,lip);
    }
}
