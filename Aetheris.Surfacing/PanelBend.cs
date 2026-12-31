using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public static partial class SurfacePatchBrepMaterializer
{
    // The section runs from the exterior to the back. X points out across
    // the cut, Y into the skin. Z blends out the small offset fit residual
    // on the last arc so the strip lands on the actual inside trim.
    private static IEnumerable<Point3D[]> BendSections(double gauge,double depth,double radius,double leg)
    {
        double outer=radius+gauge;
        double stop=leg>0 ? depth-outer : depth;
        Point3D[] Quarter(double r,double y,bool second,bool reverse)
        {
            const int count=3;
            double step=Math.PI/(2*count);
            Point3D P(double t)
            {
                double angle=(second ? Math.PI/2 : 0)+t*Math.PI/2;
                return new(r*Math.Sin(angle),y-r*Math.Cos(angle),
                    reverse && !second ? (1-t)*(1-t)*(1+2*t) : 0);
            }
            Vector3D D(double t)
            {
                double angle=(second ? Math.PI/2 : 0)+t*Math.PI/2;
                return new(r*step*Math.Cos(angle),r*step*Math.Sin(angle),
                    reverse && !second ? 6*t*(t-1)/count : 0);
            }
            var points=new List<Point3D>();
            for(int i=0;i<count;i++)
            {
                double a=(double)i/count,b=(i+1d)/count;
                var controls=ProjectedTrim.QuinticSpan(P(a),D(a),P(b),D(b),P(a+(b-a)/3),P(b-(b-a)/3));
                points.AddRange(controls[(i==0 ? 0 : 1)..(i==count-1 ? 6 : 5)]);
            }
            if (reverse) points.Reverse();
            return points.ToArray();
        }
        yield return Quarter(outer,outer,false,false);
        if (stop>outer) yield return [new(outer,outer,0),new(outer,stop,0)];
        if (leg>0)
        {
            yield return Quarter(outer,stop,true,false);
            yield return [new(0,depth,0),new(-leg,depth,0)];
            yield return [new(-leg,depth,0),new(-leg,depth-gauge,0)];
            yield return [new(-leg,depth-gauge,0),new(0,depth-gauge,0)];
            yield return Quarter(radius,stop,true,true);
        }
        else yield return [new(outer,stop,0),new(radius,stop,0)];
        if (stop>outer) yield return [new(radius,stop,0),new(radius,outer,0)];
        yield return Quarter(radius,outer,false,true);
    }

    // Represent the moving frame by five curves on the same partition.
    // Affine combinations of their poles then sweep every section control
    // along the rim, with identical rails on both sides of each join.
    private static IEnumerable<BSplineSurfaceWithKnots> BentRim(BSplineSurfaceWithKnots master,
        SheetSegment outside,SheetSegment inside,bool same,double gauge,double depth,double radius,double leg,PeriodicOutline.HemGuide? guide)
    {
        var jets=new CubicSurfaceJets(master);
        var front=outside.Curve;
        var back=inside.Curve;
        var scale=Math.Max(depth,leg);
        Point3D[] Frame(double t)
        {
            var uv=outside.Trace.Evaluate(t);
            var j=jets.Evaluate(Math.Clamp(uv.U,0,1),Math.Clamp(uv.V,0,1));
            var p=front.Evaluate(t);
            var tangent=front.EvaluateTangent(t);
            if (!j.Du.Cross(j.Dv).TryNormalize(out var n) || !tangent.Cross(n).TryNormalize(out var x))
                throw new ArgumentException("The bend crosses a singular edge. Ease the outline or move the seam.");
            var lip=x;
            if (guide!=null)
            {
                var along=guide.Direction(p);
                if (along.Dot(tangent)<0) along*= -1;
                if (!along.Cross(n).TryNormalize(out lip) || lip.Dot(x)<.45)
                    throw new ArgumentException("The hem leg would run along the rim. Shorten hemLength or ease the corner.");
            }
            return [p,back.Evaluate(t),p+x*scale,p+n*(same ? -scale : scale),p+lip*leg];
        }
        Vector3D[] Slope(double t)
        {
            double lo=Math.Max(0,t-1e-6),hi=Math.Min(1,t+1e-6);
            var a=Frame(lo);
            var b=Frame(hi);
            return [front.EvaluateTangent(t),back.EvaluateTangent(t),
                (b[2]-a[2])*(1/(hi-lo)),(b[3]-a[3])*(1/(hi-lo)),(b[4]-a[4])*(1/(hi-lo))];
        }
        var knots=new List<double>{0};
        var rows=new List<Point3D[]>();
        void Fit(double a,double b,int level)
        {
            var h=b-a;
            var p=Frame(a); var q=Frame(b);
            var dp=Slope(a); var dq=Slope(b);
            var m=Frame(a+h/3); var n=Frame(b-h/3);
            var poles=new Point3D[5][];
            for(int k=0;k<5;k++)
                poles[k]=ProjectedTrim.QuinticSpan(p[k],dp[k]*h,q[k],dq[k]*h,m[k],n[k]);
            var probes=new Point3D[8][];
            for(int k=2;k<(guide==null ? 4 : 5);k++)
            {
                var curve=new BSpline3Curve(5,poles[k],[6,6],[0,1],"UNSPECIFIED",false,false,"UNSPECIFIED");
                for(int i=1;i<8;i++)
                {
                    double t=i/8d;
                    var frame=probes[i]??=Frame(a+t*h);
                    if ((curve.Evaluate(t)-frame[k]).Length<=.00002) continue;
                    if (level>=14 || knots.Count>4096)
                        throw new ArgumentException("Bend frame exceeds the fit budget. Ease sharp corners or shorten the return.");
                    Fit(a,a+h/2,level+1);
                    Fit(a+h/2,b,level+1);
                    return;
                }
            }
            for(int j=a==0 ? 0 : 1;j<(b==1 ? 6 : 5);j++)
                rows.Add([poles[0][j],poles[1][j],poles[2][j],poles[3][j],poles[4][j]]);
            knots.Add(b);
        }
        foreach(var b in front.KnotValues.Concat(back.KnotValues).Order())
            if (b-knots[^1]>1e-10 && (b==1 || 1-b>1e-10)) Fit(knots[^1],b,0);

        foreach(var section in BendSections(gauge,depth,radius,leg))
        {
            var net=new List<IReadOnlyList<Point3D>>();
            foreach(var row in rows)
            {
                var p=row[0];
                var x=(row[2]-p)*(1/scale);
                var y=(row[3]-p)*(1/scale);
                var residual=row[1]-(p+y*gauge);
                // Negative X identifies the free lip. Its ruling is allowed
                // to skew in the tangent plane to avoid a cusp in a corner.
                net.Add(section.Select(c=>p+(leg>0 && c.X==-leg ? p-row[4] : x*c.X)+y*c.Y+residual*c.Z).ToArray());
            }
            bool arc=section.Length>2;
            var surface=new BSplineSurfaceWithKnots(5,arc ? 5 : 1,net,"UNSPECIFIED",false,false,false,
                [6,..Enumerable.Repeat(4,knots.Count-2),6],arc ? [6,4,4,6] : [2,2],
                knots,arc ? [0d,1d/3,2d/3,1d] : [0d,1d],"UNSPECIFIED");
            // A folded inner lip reverses along the sweep before losing closure.
            var rails=Boundaries(surface);
            bool lipFace=guide!=null && !arc && section[0].X!=section[1].X;
            for(int i=1;i<knots.Count;i++)
            for(int j=0;j<=4;j++)
            {
                var t=SurfaceReview.At(knots,i-1,j*.25);
                var tangent=front.EvaluateTangent(t);
                if (lipFace)
                {
                    var a=rails[0].Evaluate(t);
                    var b=rails[2].Evaluate(1-t);
                    var across=b-a;
                    var normal=tangent.Cross(across);
                    if (rails[0].EvaluateTangent(t).Cross(across).Dot(normal)<=0 ||
                        rails[2].EvaluateTangent(1-t).Cross(across).Dot(normal)>=0)
                        throw new ArgumentException("Hem rulings cross. Shorten hemLength or increase the corner radius.");
                    for(int k=0;k<=4;k++) guide!.CheckInside(a+across*(.25*k));
                }
                if (!(rails[0].EvaluateTangent(t).Dot(tangent)>0 && rails[2].EvaluateTangent(1-t).Dot(tangent)<0))
                    throw new ArgumentException(FormattableString.Invariant(
                        $"The bent rim folds on {outside.Name} at {t:G6} near {front.Evaluate(t)}. Shorten hemLength or returnDepth, or ease the corner."));
            }
            yield return surface;
        }
    }
}
