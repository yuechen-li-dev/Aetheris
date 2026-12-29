// Compiled once against Aetheris and separately against each external assembly.
using System.Text.Json;
using System.Globalization;
#if AETHERIS
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Surfacing;
#else
using CADability;
using CADability.GeoObject;
#endif

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var x = double.Parse(args[0]);
var z = double.Parse(args[1]);
var d = double.Parse(args[2]);
var extent = double.Parse(args[3]);
var curves = new List<object>();
string classification;
#if AETHERIS
static Direction3D D(double x,double y,double z) => Direction3D.Create(new Vector3D(x,y,z));
var tube = new CylinderSurface(Point3D.Origin, D(0,0,1), 5, D(1,0,0));
var plane = new PlaneSurface(new(x*d,0,z*d), D(x,0,z), D(0,1,0));
var result = BoundedSurfaceIntersector.Intersect(new("Tube", SurfaceGeometry.FromCylinder(tube), new(0,double.Tau,-extent,extent),
    "Plane", SurfaceGeometry.FromPlane(plane), new(-20,20,-20,20)));
classification = result.Classification.ToString();
foreach (var b in result.Branches)
{
    curves.Add(Enumerable.Range(0,129).Select(i => {
        var t = b.CurveDomain.Start + (b.CurveDomain.End - b.CurveDomain.Start)*i/128;
        var p = b.Curve3D.Line3?.Evaluate(t) ?? b.Curve3D.Circle3?.Evaluate(t) ?? b.Curve3D.Ellipse3!.Value.Evaluate(t);
        var st = b.PcurveOnA.Evaluate(t);
        var uv = b.PcurveOnB.Evaluate(t);
        return new[] {p.X,p.Y,p.Z,(tube.Evaluate(st.U,st.V)-p).Length,(plane.Evaluate(uv.U,uv.V)-p).Length};
    }).ToArray());
}
#else
var tube = new CylindricalSurface(new GeoPoint(0,0,0), 5*GeoVector.XAxis, 5*GeoVector.YAxis, GeoVector.ZAxis);
var plane = new PlaneSurface(new GeoPoint(x*d,0,z*d), GeoVector.YAxis, new GeoVector(-z,0,x));
var result = tube.GetDualSurfaceCurves(new BoundingRect(0,-extent,double.Tau,extent), plane,
    new BoundingRect(-20,-20,20,20), new List<GeoPoint>(), null);
classification = "dual-curves";
foreach (var b in result)
{
    curves.Add(Enumerable.Range(0,129).Select(i => {
        var f = i/128d;
        var p = b.Curve3D.PointAt(f);
        var a = b.Surface1.PointAt(b.Curve2D1.PointAt(f));
        var c = b.Surface2.PointAt(b.Curve2D2.PointAt(f));
        return new[] {p.x,p.y,p.z,(a-p).Length,(c-p).Length};
    }).ToArray());
}
#endif
Console.WriteLine(JsonSerializer.Serialize(new { classification, curves }));
