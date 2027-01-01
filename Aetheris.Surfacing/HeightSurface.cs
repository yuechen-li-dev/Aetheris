using Aetheris.Geometry;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

/// <summary>A graph over a principal plane. Ordinates are control heights in mm,
/// not interpolation samples. U and V are affine in the two plane coordinates.</summary>
public static class HeightSurface
{
    internal static (double X,double Y) Project(string plane,Point3D p) => plane switch
    {
        "XY" => (p.X,p.Y), "XZ" => (p.X,p.Z), "YZ" => (p.Y,p.Z),
        _ => throw new ArgumentException("Choose the XY, XZ or YZ projection plane.")
    };

    internal static double[] Greville(int degree,IReadOnlyList<double> knots,IReadOnlyList<int> multiplicities)
    {
        var full = knots.SelectMany((k,i)=>Enumerable.Repeat(k,multiplicities[i])).ToArray();
        return Enumerable.Range(0,full.Length-degree-1)
            .Select(i=>full.Skip(i+1).Take(degree).Average()).ToArray();
    }

    public static PanelConstruction Create(string id,string plane,double x0,double x1,double y0,double y1,
        IReadOnlyList<IReadOnlyList<double>> heights)
    {
        if (!(x1>x0 && y1>y0 && double.IsFinite(x1-x0) && double.IsFinite(y1-y0)))
            throw new ArgumentException("Use finite increasing plane extents.");
        if (heights.Count is < 4 or > 128 || heights[0].Count is < 4 or > 128 ||
            heights.Any(row=>row.Count!=heights[0].Count || row.Any(z=>!double.IsFinite(z))))
            throw new ArgumentException("Use a rectangular heightPoles array with 4 to 128 finite lengths per axis.");
        static (double[] Knots,int[] Counts,double[] Positions) Grid(int n)
        {
            var knots = Enumerable.Range(0,n-2).Select(i=>i/(n-3d)).ToArray();
            int[] counts = [4,.. Enumerable.Repeat(1,n-4),4];
            return (knots,counts,Greville(3,knots,counts));
        }
        var u = Grid(heights.Count);
        var v = Grid(heights[0].Count);
        Point3D Point(double x,double y,double h) => plane switch
        {
            "XY" => new(x,y,h), "XZ" => new(x,h,y), "YZ" => new(h,x,y),
            _ => throw new ArgumentException("Use XY, XZ or YZ for the height net.")
        };
        var net = heights.Select((row,i)=>row.Select((h,j)=>
            Point(x0+(x1-x0)*u.Positions[i],y0+(y1-y0)*v.Positions[j],h)).ToArray()).ToArray();
        var spline = new BSplineSurfaceWithKnots(3,3,net,"UNSPECIFIED",false,false,false,
            u.Counts,v.Counts,u.Knots,v.Knots,"UNSPECIFIED");
        return FromSpline(id,spline,SurfaceConstructionKind.HeightNet,"height-net");
    }

    internal static PanelConstruction FromSpline(string id,BSplineSurfaceWithKnots spline,SurfaceConstructionKind kind,string label)
    {
        var jets = new CubicSurfaceJets(spline);
        var domain = new ParametricDomain(new(0,1),new(0,1));
        SurfaceDifferential Evaluate(double a,double b)
        {
            var p = jets.Evaluate(a,b);
            return new(p.Point,p.Du,p.Dv,Direction3D.Create(p.Du.Cross(p.Dv)),false);
        }
        var law = BoundedParametricPatch3.Procedural(id,domain,Evaluate,jets.Evaluate,kind==SurfaceConstructionKind.HeightNet ? "Authored cubic height net" : "Interpolated cubic station grid");
        return new(id,kind,domain,SurfaceGeometry.FromBSplineSurfaceWithKnots(spline),
            law.EvaluatePoint,law,SurfaceMaterializationKind.ExactPolynomialBSpline,
            new(0,0,0,spline.ControlPoints.Count,spline.ControlPoints[0].Count,
                kind==SurfaceConstructionKind.HeightNet ? "Authored height poles. No bound on external fit error." :
                "Authored station interpolant. No bound on external fit error.",id)
            { InterpolationErrorBound=0 },
            new(DevelopabilityKind.Indeterminate,label,null,0,"Developability is unqualified."),
            [new(id,id,label)]);
    }
}
