using Aetheris.Kernel.Core.Math;
using Patch = Aetheris.Kernel.Firmament.Cnc.InspectionGeometry.Patch;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record ProbeTouch(string Site, int PmiFace, string Surface, Point3D Contact, Point3D Entry,
    Point3D Approach, Point3D Center, Point3D StemEnd);
public sealed record ProbeCheck(InspectionItem Item, ProbeTouch[] Touches, string[] Blockers)
{
    public bool Reachable => Blockers.Length==0;
    public string? Review { get; internal set; }
}

internal sealed class InspectionAccess(InspectionGeometry part,InspectionGeometry nest,InspectionProbe probe)
{
    private readonly double ball = probe.BallDiameter/2;
    private readonly double stem = probe.StemDiameter/2;
    private static readonly Vector3D Up = new(0,0,1);
    private static readonly Vector3D[] Sides = [new(1,0,0),new(-1,0,0),new(0,1,0),new(0,-1,0)];
    private const double Eps = 1e-6;

    internal ProbeCheck Check(Characteristic row)
    {
        var touches = new List<ProbeTouch>();
        var issues = new List<string>();
        if (row.Sites.Length==0) issues.Add(row.Review ?? "Bind geometric sites for this check.");
        foreach (var site in row.Sites)
        foreach (var id in site.Faces)
        {
            var f = part.Faces[id];
            if (row.Item.Kind=="Hole depth")
                issues.Add($"{site.Target} · Resolve the bottom and entry land for this depth before probing.");
            else if (row.Item.Kind=="counterbore depth" && f.Axis is { } axis)
            {
                // PMI names the wall. Depth actually needs a seat and a reference land, not another radial hit.
                var inner = part.Faces.Values.Where(p=>p.Axis is { } a && Math.Abs(a.X-axis.X)<Eps && Math.Abs(a.Y-axis.Y)<Eps &&
                    p.Radius<f.Radius && Math.Abs(p.High-f.Low)<Eps).MaxBy(p=>p.Radius);
                if (inner==null) { issues.Add($"{site.Target} · Identify the shoulder and shaft."); continue; }
                // Keep the ball clear of the outer wall, not just its point of contact.
                if (f.Radius-inner.Radius<=ball+.01)
                {
                    issues.Add($"{site.Target} · Use a smaller ball to reach the annular seat on face {id}.");
                    continue;
                }
                Ring("Seat",f.Low,(inner.Radius+f.Radius-ball)/2);
                Ring("Entry land",f.High,f.Radius+ball);
                void Ring(string label,double z,double radius) =>
                    Require(label, f.Arc.Select(p=>new Point3D(axis.X+(p.X-axis.X)*radius/f.Radius,
                        axis.Y+(p.Y-axis.Y)*radius/f.Radius,z)),_=>Up,1);
            }
            else if (f.HalfAngle>0 && f.Axis is { } apex)
            {
                var angle = f.HalfAngle;
                foreach (double u in new[]{.32,.68})
                {
                    var z = f.Low+(f.High-f.Low)*u;
                    var r = (z-apex.Z)*Math.Tan(angle);
                    var points = new[]{0,3,6,1,4,7,2,5}.Where(i=>i<f.Arc.Length).Select(i=>
                        apex+(f.Arc[i]-apex)*((z-apex.Z)/(f.Arc[i].Z-apex.Z)));
                    Require("Conical seat",points,p=>new Vector3D((apex.X-p.X)*Math.Cos(angle)/r,
                        (apex.Y-p.Y)*Math.Cos(angle)/r,Math.Sin(angle)),3);
                }
            }
            else if (f.Axis is { } center)
            {
                // Multiple B-rep patches may describe one bore. Test both levels on every trimmed patch.
                // A shallow counterbore can put the lower sample within one ball radius
                // of the shoulder. Move it up while preserving two distinct levels.
                var lower = Math.Max(.32,Math.Min(.6,(ball+.05)/(f.High-f.Low)));
                foreach (double u in new[]{lower,Math.Max(.68,lower+.18)})
                    Require("Wall",new[]{0, 3, 6, 1, 4, 7, 2, 5}.Where(i=>i<f.Arc.Length).Select(i=>f.Arc[i] with { Z=f.Low+(f.High-f.Low)*u }),
                        p=>new Vector3D(p.X-center.X,p.Y-center.Y,0)*(f.Sense/f.Radius),3);
            }
            else if (part.SupportsBevel(f))
                Require("Bevel",[new Point3D(f.Vertices.Average(p=>p.X),f.Vertices.Average(p=>p.Y),f.Vertices.Average(p=>p.Z))],_=>f.Normal,1);
            else if (Math.Abs(f.Normal.Z) is >Eps and <1-Eps)
                issues.Add($"{site.Target} · Face {id} is sloped. Use optical edge inspection or a qualified angled probe.");
            else
            {
                var n = f.Normal;
                double[] grid = [.18,.82,.50,.32,.68,.08,.92];
                var points = from u in grid from v in grid
                    select new Point3D(f.X0+(f.X1-f.X0)*u,f.Y0+(f.Y1-f.Y0)*(n.Z==0 ? u : v),f.Low+(f.High-f.Low)*v);
                Require("Plane",points,_=>n,row.Item.Kind is "Datum" or "Flatness" or "Parallelism" ? 3 : 1);
            }

            void Require(string surface,IEnumerable<Point3D> candidates,Func<Point3D,Vector3D> normal,int count)
            {
                var found = new List<Point3D>();
                string? reason = null;
                foreach (var contact in candidates)
                {
                    if (found.Any(p=>(contact-p).Length<Eps) ||
                        found.Count==2 && (contact-found[0]).Cross(found[1]-found[0]).Length<Eps) continue;
                    var n = normal(contact);
                    if (part.Distance(contact-n*.001)>=0 || part.Distance(contact+n*.001)<=0) continue;
                    if (TryTouch(site.Target,id,surface,contact,n,out var hit,out var failure))
                    {
                        found.Add(contact);
                        touches.Add(hit!);
                        if (found.Count==count) return;
                    }
                    else reason ??= failure;
                }
                issues.Add($"{site.Target} · {surface} on face {id}, {found.Count}/{count} contacts. " +
                    (reason ?? "No supported material patch. Review the face association."));
            }
        }
        return new(row.Item,touches.ToArray(),issues.Distinct().ToArray())
        {
            Review = row.Review ?? (row.Item.NeedsLimitReview ? "Specify a tolerance or applicable general limit." : null)
        };
    }

    private bool TryTouch(string site,int id,string surface,Point3D contact,Vector3D normal,out ProbeTouch? touch,out string issue)
    {
        touch = null;
        var center = contact+normal*ball;
        var backoff = Math.Min(.35,(ball-stem)*.6);
        var approach = center+normal*backoff;
        var b = nest.Base;
        bool under = normal.Z<-.99;
        issue = under ? "Enable side entry underneath or change setup." : "Increase usable reach to keep the head outside the work envelope.";
        if (under && probe.TopOnly) return false;
        bool withinReach = false;
        foreach (var axis in under ? Sides : new[]{Up})
        {
            // The head lies entirely beyond the stem-end plane. Bound the complete entry by an axial sweep.
            var distance = axis.Z>0 ? Math.Max(part.Top,nest.Top)-center.Z :
                axis.X>0 ? Math.Max(part.Base.X1,b.X1)-center.X : axis.X<0 ? center.X-Math.Min(part.Base.X0,b.X0) :
                axis.Y>0 ? Math.Max(part.Base.Y1,b.Y1)-center.Y : center.Y-Math.Min(part.Base.Y0,b.Y0);
            if (distance+ball+.1>=probe.Reach)
            {
                if (!withinReach) issue = "Increase usable reach or move the contact closer to an accessible edge.";
                continue;
            }
            withinReach = true;
            var entry = approach+axis*Math.Max(ball+.1,distance+ball+.1);
            var end = center+axis*probe.Reach;
            if (nest.Distance(center)<=ball+backoff || !Clear(nest,entry,approach,ball+.01) ||
                !Clear(nest,center,end,stem+backoff))
            {
                issue = "Fixture obstructs the stylus. Move the locator or increase the lift.";
                continue;
            }
            if (!Clear(part,entry,approach,ball+Math.Min(.01,backoff/2)) ||
                !Clear(part,approach,center,ball,terminal:true))
            {
                issue = "Ball cannot approach through the part. Use a smaller tip or another approach.";
                continue;
            }
            // A capsule inflated by backoff contains all stem positions during the final normal touch.
            if (!Clear(part,center,end,stem+backoff))
            {
                issue = "Stem clearance failed. Use a slimmer stylus or change the approach.";
                continue;
            }
            touch = new(site,id,surface,contact,entry,approach,center,end);
            return true;
        }
        return false;
    }

    // A signed distance is 1-Lipschitz. Certify each interval, including the space between samples.
    // Allow equality only at the intended terminal contact. Exhaustion refuses the witness.
    private static bool Clear(InspectionGeometry solid,Point3D a,Point3D b,double radius,bool terminal=false)
    {
        if (terminal && Math.Abs(solid.Distance(b)-radius)>Eps) return false;
        var budget = 4096;
        return Segment(a,b,terminal);
        bool Segment(Point3D p,Point3D q,bool last)
        {
            if (--budget<0) return false;
            var half = (q-p)*.5;
            var mid = p+half;
            var margin = solid.Distance(mid)-radius;
            if (margin>half.Length || last && margin>=half.Length-Eps) return true;
            return margin>0 && half.Length>Eps && Segment(p,mid,false) && Segment(mid,q,last);
        }
    }
}
