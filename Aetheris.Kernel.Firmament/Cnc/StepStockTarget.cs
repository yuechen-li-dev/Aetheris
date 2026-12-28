using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Scan the reimported final B-rep independently of the CAM regions and feature names.
/// +Z height fields admit vertical sides, a flat underside and planar or countersunk roof patches.</summary>
internal static class StepStockTarget
{
    internal static double[] Read(RemovalReport report, int nx, int ny, double pitch, double firstRowOffset = .5)
    {
        const double eps = 1e-7;
        var body = report.FinalBody ?? throw new InvalidDataException("Compile the job from source to recover its final STEP boundary.");
        var blank = report.Blank;
        if (report.ShadowVolume > eps || body.Topology.Shells.Count() != 1)
            throw new InvalidDataException("Stock verification requires one solid visible from +Z.");
        var heights = new double[nx*ny];
        Array.Fill(heights,blank.Bottom);
        var rows = Enumerable.Range(0,ny).Select(_ => new List<double>()).ToArray();
        int patches = 0;
        foreach (var face in body.Topology.Faces)
        {
            if (!body.TryGetFaceSurfaceGeometry(face.Id,out var surface) || surface == null ||
                !body.Bindings.TryGetFaceBinding(face.Id,out var binding))
                throw new InvalidDataException("Missing support on a final STEP face.");
            if (surface.Cylinder is { } cyl && Math.Abs(cyl.Axis.ToVector().Z) > 1-eps) continue;
            var plane = surface.Plane.GetValueOrDefault();
            var cone = surface.Cone.GetValueOrDefault();
            if (surface.Plane == null && (surface.Cone == null || cone.Axis.ToVector().Z < 1-eps || binding.Orientation.IsAlignedWithSurface ||
                !report.Features.Any(f => f.SinkAngle is double angle &&
                    Math.Abs(angle*Math.PI/360-cone.SemiAngleRadians)<eps &&
                    Math.Abs(f.X!.Value-cone.Apex.X)<eps && Math.Abs(f.Y!.Value-cone.Apex.Y)<eps &&
                    Math.Abs(f.To-f.SeatDiameter!.Value/(2*Math.Tan(cone.SemiAngleRadians))-cone.Apex.Z)<eps)))
                throw new InvalidDataException($"STEP face {face.Id.Value} requires a nonplanar height evaluator.");
            var n = surface.Plane?.Normal.ToVector() ?? new Vector3D(0,0,1);
            if (Math.Abs(n.Z) < eps) continue;
            if (surface.Plane != null && (n.Z > 0) != binding.Orientation.IsAlignedWithSurface)
            {
                if (Math.Abs(plane.Origin.Z-blank.Bottom) > eps || Math.Abs(n.Z) < 1-eps)
                    throw new InvalidDataException("The underside must coincide with the blank bottom.");
                continue;
            }
            patches++;
            foreach (var row in rows) row.Clear();
            foreach (var id in face.LoopIds.SelectMany(body.GetCoedgeIds).Select(body.GetCoedgeEdgeId))
            {
                var edge = body.Topology.GetEdge(id);
                if (!body.TryGetEdgeCurveGeometry(id,out var curve) || curve == null ||
                    !body.TryGetVertexPoint(edge.StartVertexId,out var a) || !body.TryGetVertexPoint(edge.EndVertexId,out var b))
                    throw new InvalidDataException("Missing final STEP trim or vertex.");
                if (curve.Line3 != null)
                    Cross(a,b,null,0);
                else if (curve.Circle3 is { } circle && Math.Abs(circle.Normal.ToVector().Z) > 1-eps &&
                    body.Bindings.TryGetEdgeBinding(id,out var eb) && eb.TrimInterval is { } interval)
                {
                    // Split at Y extrema. Each piece contributes at most one crossing per scanline.
                    double t = Math.Min(interval.Start,interval.End), end = Math.Max(interval.Start,interval.End);
                    if (!double.IsFinite(end-t) || end-t > Math.Tau+eps || Math.Abs(t)>1e6)
                        throw new InvalidDataException("Invalid circular STEP trim.");
                    // Use the shared vertex at a trim end. A fresh sin/cos evaluation
                    // may put an arc a few ulps across a scanline from its incident
                    // straight edge, breaking the half-open crossing rule.
                    Point3D Endpoint(double angle)
                    {
                        var p=circle.Evaluate(angle);
                        if(double.Hypot(p.X-a.X,p.Y-a.Y)<1e-10)return a;
                        if(double.Hypot(p.X-b.X,p.Y-b.Y)<1e-10)return b;
                        return p;
                    }
                    var phase = Math.Atan2(circle.YAxis.ToVector().Y,circle.XAxis.ToVector().Y);
                    var next = phase + (Math.Floor((t-phase)/Math.PI)+1)*Math.PI;
                    for (; t < end; next += Math.PI)
                    {
                        var u = Math.Min(next,end);
                        if (u <= t) continue;
                        var sign = Math.Sign(circle.Evaluate((t+u)/2).X-circle.Center.X);
                        Cross(Endpoint(t),Endpoint(u),circle.Center,sign*circle.Radius);
                        t = u;
                    }
                }
                else throw new InvalidDataException("Only line and horizontal circle trims can be verified.");
            }
            for (int j=0;j<ny;j++)
            {
                var row = rows[j];
                row.Sort();
                if (row.Count%2 != 0) throw new InvalidDataException($"Open STEP trim on face {face.Id.Value} at row {j}.");
                var y = (j+firstRowOffset)*pitch-blank.Depth/2;
                for (int k=0;k<row.Count;k+=2)
                {
                    int Column(double x) => Math.Clamp((int)Math.Ceiling((x+blank.Width/2)/pitch-0.5),0,nx);
                    int limit = Column(row[k+1]);
                    for (int i=Column(row[k]);i<limit;i++)
                    {
                        double x = (i+0.5)*pitch-blank.Width/2;
                        double z = surface.Cone != null
                            ? cone.Apex.Z + double.Hypot(x-cone.Apex.X,y-cone.Apex.Y)/Math.Tan(cone.SemiAngleRadians)
                            : plane.Origin.Z-((x-plane.Origin.X)*n.X+(y-plane.Origin.Y)*n.Y)/n.Z;
                        if (!double.IsFinite(z) || z < blank.Bottom-eps || z > blank.Top+eps)
                            throw new InvalidDataException("STEP height lies outside the blank.");
                        heights[j*nx+i] = Math.Max(heights[j*nx+i],z);
                    }
                }
            }
        }
        if (patches == 0) throw new InvalidDataException("No upward STEP patches.");
        return heights;

        void Cross(Point3D a,Point3D b,Point3D? center,double r)
        {
            if (a.Y > b.Y) (a,b) = (b,a);
            if (b.Y-a.Y < 1e-12) return;
            for (int j=0;j<ny;j++)
            {
                double y = (j+firstRowOffset)*pitch-blank.Depth/2;
                if (y < a.Y || y >= b.Y) continue;
                rows[j].Add(center is { } c ? c.X+Math.CopySign(Math.Sqrt(Math.Max(0,r*r-(y-c.Y)*(y-c.Y))),r)
                    : a.X+(y-a.Y)*(b.X-a.X)/(b.Y-a.Y));
            }
        }
    }
}
