using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static BoundaryComposePlan PlanWireBendEnvelope(WireFormFeatureAir feature, WireStraightAir lead,
        WireBendAir bend, WireStraightAir tail)
    {
        var center = bend.Center;
        var normal = bend.PlaneNormal.ToVector();
        var inlet = bend.StartRadial.ToVector();
        var outlet = normal.Cross(inlet);
        var major = bend.RadiusMm;
        var minor = feature.WireRadiusMm;
        var radialSum = inlet + outlet;
        var height = double.Sqrt((minor - major) * (minor + major));
        var latitude = double.Atan2(height, -major);
        var upperPole = center + normal * height;
        var lowerPole = center - normal * height;
        var inletEquator = center + inlet * (major + minor);
        var outletEquator = center + outlet * (major + minor);
        var inletUpper = Meridian(inlet, new(0d, latitude), inletEquator, upperPole);
        var inletLower = Meridian(inlet, new(-latitude, 0d), lowerPole, inletEquator);
        var outletUpper = Meridian(outlet, new(0d, latitude), outletEquator, upperPole);
        var outletLower = Meridian(outlet, new(-latitude, 0d), lowerPole, outletEquator);
        var equator = new BoundaryEdge(null, CurveGeometry.FromCircle(new(center, bend.PlaneNormal, major + minor, bend.StartRadial)),
            new(0d, double.Pi / 2d), inletEquator, outletEquator);
        // On the overlapping straight legs the retained intersection lies in the bisecting plane.
        var ellipse = new Ellipse3Curve(center + radialSum * major, Direction3D.Create(radialSum.Cross(normal)),
            minor * double.Sqrt(2d), minor, Direction3D.Create(radialSum));
        var junction = new BoundaryEdge("LegJunction", CurveGeometry.FromEllipse(ellipse),
            new(latitude, double.Tau - latitude), upperPole, lowerPole);
        var torus = SurfaceGeometry.FromTorus(new TorusSurface(center, bend.PlaneNormal, major, minor, bend.StartRadial));

        var faces = new List<BoundaryComposeFace>
        {
            new(bend.Name + ".Upper", bend.Name, torus, [],
                [Latitude(equator.Forward), MeridianUv(outletUpper.Forward, double.Pi / 2d), MeridianUv(inletUpper.Backward, 0d)]),
            new(bend.Name + ".Lower", bend.Name, torus, [],
                [MeridianUv(inletLower.Backward, 0d), MeridianUv(outletLower.Forward, double.Pi / 2d), Latitude(equator.Backward)]),
        };
        AddLeg(lead, inlet, outlet, [inletLower, inletUpper, junction], increasing: false);
        AddLeg(tail, outlet, inlet, [outletLower, outletUpper, junction], increasing: true);
        return new(feature.Name, faces);

        BoundaryEdge Meridian(Vector3D radial, ParameterInterval interval, Point3D start, Point3D end) =>
            new(null, CurveGeometry.FromCircle(new(center + radial * major, Direction3D.Create(radial.Cross(normal)),
                minor, Direction3D.Create(radial))), interval, start, end);

        static BoundaryUse MeridianUv(BoundaryUse use, double u) => use with
        { Pcurve = PcurveGeometry.Line(use.Edge.Interval, new(u, use.Edge.Interval.Start), new(u, use.Edge.Interval.End)) };

        static BoundaryUse Latitude(BoundaryUse use) => use with
        { Pcurve = PcurveGeometry.Line(use.Edge.Interval, new(use.Edge.Interval.Start, 0d), new(use.Edge.Interval.End, 0d)) };

        void AddLeg(WireStraightAir leg, Vector3D radial, Vector3D towardsBend, BoundaryEdge[] near, bool increasing)
        {
            var axial = Direction3D.Create(towardsBend);
            var reference = Direction3D.Create(radial);
            var capCenter = center + radial * major - towardsBend * leg.LengthMm;
            var circle = new Circle3Curve(capCenter, Direction3D.Create(radial.Cross(normal)), minor, reference);
            Point3D[] capCorners = [center - normal * height - towardsBend * leg.LengthMm,
                capCenter + radial * minor, center + normal * height - towardsBend * leg.LengthMm];
            var cap = near.Select((edge, i) => new BoundaryEdge(null, CurveGeometry.FromCircle(circle),
                edge.Interval, capCorners[i], capCorners[(i + 1) % near.Length])).ToArray();
            var generators = capCorners.Zip(near, (corner, edge) => LineEdge(corner, edge.Start)).ToArray();
            var cylinder = SurfaceGeometry.FromCylinder(new CylinderSurface(capCenter, axial, minor, reference));
            for (var i = 0; i < near.Length; i++)
            {
                BoundaryUse[] loop = [cap[i].Forward, generators[(i + 1) % near.Length].Forward, near[i].Backward, generators[i].Backward];
                faces.Add(new(leg.Name + "." + (i + 1), leg.Name, cylinder, [], increasing ? loop : ReverseTrim(loop)));
            }
            var outward = Direction3D.Create(-towardsBend);
            var plane = SurfaceGeometry.FromPlane(new PlaneSurface(capCenter, outward, reference));
            var capLoop = cap.Select(edge => edge.Forward).ToArray();
            faces.Add(new(leg.Name + ".Cap", leg.Name, plane, [], increasing ? ReverseTrim(capLoop) : capLoop));
        }
    }
}
