using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Evidence for a geometric interpretation of a pinned part, not a feature history.</summary>
public sealed record StepPlateEvidence(string Path, string Hash, string HashKind, int FaceCount, StepCutEvidence[] Cuts, StepSectionEvidence[] Sections);
public sealed record StepCutEvidence(string Feature, int[] WallFaces, int[] StepEntities);

/// <summary>Recognize an axial stack from a plate, its deck features and disjoint drills. Every face must be
/// consumed. No guessed direction, tessellation, or replacement STEP enters verification.</summary>
internal static partial class StepPlateRecovery
{
    private const double Tol = 1e-7;
    private static bool Near(double a, double b) => Math.Abs(a-b) <= Tol;
    private static InvalidDataException Refuse(string reason) =>
        new($"STEP plate: {reason} Use one XY plate with separate +Z holes, floors and raised islands.");

    private sealed record Shoulder(int Face, double X, double Y, double Z, double Inner, double Outer);
    private sealed record Wall(double X, double Y, double Low, double High, double R0, double R1, double Angle)
    {
        public double LowerSweep, UpperSweep;
        public List<int> Faces { get; } = [];
        public bool SameAxis(Wall b) => Near(X,b.X) && Near(Y,b.Y);
        public bool SameBand(Wall b) => SameAxis(b) && Near(Low,b.Low) && Near(High,b.High)
            && Near(R0,b.R0) && Near(R1,b.R1) && Near(Angle,b.Angle);
    }

    internal static PrismaticProfileCompositionParseResult Read(FirmamentStepExportResult part, out StepPlateEvidence evidence)
    {
        if (part.RuntimeAdmissionDocument?.Solids is not [{ Primitive: FirmamentV2InlineStepRecord step }]
            || part.RuntimeBody is not { } body || step.SourceHashPin == null)
            throw Refuse("Pin the original STEP with textSha256 or sha256 and rebuild.");
        try { BrepLocalEditValidation.RequireQualified(body, .001); }
        catch (ArgumentException e) { throw Refuse($"Repair the solid or its trims before planning. {e.Message}"); }

        var points = body.Topology.Vertices.Select(v => body.TryGetVertexPoint(v.Id, out var p)
            ? p : throw Refuse("Missing vertex.")).ToArray();
        if (points.Length < 2) throw Refuse("The footprint has no base.");
        double x0 = points.Min(p => p.X), x1 = points.Max(p => p.X);
        double y0 = points.Min(p => p.Y), y1 = points.Max(p => p.Y);
        double bottom = points.Min(p => p.Z);
        var sections=Sections(body,bottom);
        var claimed=sections.SelectMany(s=>s.Proof.WallFaces.Append(s.Proof.CapFace)).ToHashSet();
        double top=sections[0].Proof.To;
        var walls = new List<Wall>();
        bool foundDeck = false;
        var shoulders = new List<Shoulder>();
        foreach (var face in body.Topology.Faces)
        {
            var id = face.Id.Value;
            if(claimed.Contains(id)) continue;
            if (!body.TryGetFaceSurfaceGeometry(face.Id, out var s) || s == null)
                throw Refuse($"Missing support at face {id}.");
            var aligned = body.Bindings.GetFaceBinding(face.Id).Orientation.IsAlignedWithSurface;
            var edges = face.LoopIds.SelectMany(body.GetCoedgeIds).Select(body.GetCoedgeEdgeId).ToArray();
            if (s.Plane is { } plane)
            {
                var n = plane.Normal.ToVector();
                var o = plane.Origin;
                var sign = aligned ? 1 : -1;
                if (Vertical(n) && n.Z*sign > 0 && Near(o.Z,top))
                {
                    if (foundDeck) throw Refuse($"Face {id} splits the top deck.");
                    foundDeck=true;
                    continue;
                }
                else if (Vertical(n) && face.LoopIds.Count == 2 && edges.Length > 0)
                {
                    var rings = edges.Select(e => body.TryGetEdgeCurveGeometry(e,out var c) &&
                        c?.Circle3 is { } ring && Vertical(ring.Normal.ToVector()) ? ring :
                        throw Refuse($"Face {id} is not an annular floor. Plan the pocket separately.")).ToArray();
                    var center = rings[0].Center;
                    var inner = rings.Min(r => r.Radius);
                    var outer = rings.Max(r => r.Radius);
                    if (rings.Any(r => !Near(r.Center.X,center.X) || !Near(r.Center.Y,center.Y) ||
                        !Near(r.Center.Z,o.Z) || !(Near(r.Radius,inner) || Near(r.Radius,outer))))
                        throw Refuse($"Face {id} needs two concentric circular rims.");
                    if (n.Z*sign < 0)
                        throw Refuse($"Face {id} has an underside seat. Flip the plate to put the seat on +Z or plan a second setup.");
                    shoulders.Add(new(id,center.X,center.Y,o.Z,inner,outer));
                    continue;
                }
                else if (Vertical(n) && edges.Length > 0 && edges.All(e =>
                    body.TryGetEdgeCurveGeometry(e,out var c) && c?.Circle3 != null))
                    throw Refuse($"Face {id} closes a blind hole. Plan its depth separately. The automatic drill cycle breaks through the underside.");
                else throw Refuse($"Face {id} is an extra floor, side cut or sloped plane. Reorient the part or plan that feature separately.");
            }

            var rims = new List<(double Z, double Radius, double Sweep)>();
            double x, y, angle = 0;
            if (!aligned && s.Cylinder is { } cylinder && Vertical(cylinder.Axis.ToVector()))
                (x,y) = (cylinder.Origin.X,cylinder.Origin.Y);
            else if (!aligned && s.Cone is { } cone && Vertical(cone.Axis.ToVector()) && cone.Axis.ToVector().Z > 0)
                (x,y,angle) = (cone.Apex.X,cone.Apex.Y,cone.SemiAngleRadians*360/Math.PI);
            else if (!aligned && s.Cone is { } under && Vertical(under.Axis.ToVector()) && under.Axis.ToVector().Z < 0)
                throw Refuse($"Face {id} opens toward -Z. Flip the plate or plan a second setup.");
            else throw Refuse($"Face {id} is not an inward vertical cylinder or upward-opening cone. Reorient the part or use another setup.");

            foreach (var edge in edges)
            {
                if (!body.TryGetEdgeCurveGeometry(edge,out var curve)) throw Refuse($"Missing trim on face {id}.");
                if (curve?.Line3 != null) continue; // axial seams between patches
                if (curve?.Circle3 is not { } circle || !Vertical(circle.Normal.ToVector()) ||
                    !Near(circle.Center.X,x) || !Near(circle.Center.Y,y) ||
                    body.Bindings.GetEdgeBinding(edge).TrimInterval is not { } t)
                    throw Refuse($"Face {id} has a noncircular opening. Isolate the hole from other cuts.");
                double z = circle.Center.Z;
                var radius = s.Cylinder?.Radius ?? (z-s.Cone!.Value.Apex.Z)*Math.Tan(s.Cone.Value.SemiAngleRadians);
                if (!Near(circle.Radius,radius)) throw Refuse($"Repair the off-axis trim on face {id}.");
                rims.Add((z,radius,Math.Abs(t.End-t.Start)));
            }
            if (s.Cone is { } point && point.Apex.Z > bottom+Tol && rims.Count > 0 &&
                rims.All(r => Near(r.Z,rims[0].Z)) && rims[0].Z > point.Apex.Z+Tol)
                throw Refuse($"Face {id} ends in a blind drill point. Plan its depth separately. The automatic drill cycle breaks through the underside.");
            if (rims.Count < 2) throw Refuse($"Face {id} has no complete pair of rims.");
            var lo = rims.MinBy(r => r.Z);
            var hi = rims.MaxBy(r => r.Z);
            if (hi.Z-lo.Z <= Tol || rims.Any(r => !Near(r.Z,lo.Z) && !Near(r.Z,hi.Z)))
                throw Refuse($"Face {id} spans an interrupted wall. Split the operation.");
            var band = new Wall(x,y,lo.Z,hi.Z,lo.Radius,hi.Radius,angle);
            var wall = walls.FirstOrDefault(w => w.SameBand(band));
            if (wall == null) walls.Add(wall = band);
            wall.Faces.Add(id);
            wall.LowerSweep += rims.Where(r => Near(r.Z,lo.Z)).Sum(r => r.Sweep);
            wall.UpperSweep += rims.Where(r => Near(r.Z,hi.Z)).Sum(r => r.Sweep);
        }
        if (!foundDeck) throw Refuse("The part needs a single top deck.");
        foreach (var w in walls)
            if (!Near(w.LowerSweep,Math.Tau) || !Near(w.UpperSweep,Math.Tau))
                throw Refuse($"Face {w.Faces[0]} does not form a full round wall. Keep the hole clear of edges and other cuts.");

        var composition = Compose(body,part.ExportedFeatureId,x0,x1,y0,y1,bottom,top,walls,shoulders,sections,out var cuts);
        evidence = new(step.SourcePath,step.SourceHashPin,step.TextHashPin ? "textSha256" : "sha256",
            body.Topology.Faces.Count(),cuts,sections.Select(s=>s.Proof).ToArray());
        return composition;
    }

    private static PrismaticProfileCompositionParseResult Compose(BrepBody body, string nameOfPart,
        double x0, double x1, double y0, double y1, double bottom, double top,
        List<Wall> walls, List<Shoulder> shoulders, Section[] sections, out StepCutEvidence[] evidence)
    {
        var profiles = new Dictionary<string,ResolvedProfile2D>();
        var maker = new HoleSectionProfiles("step-plate","Recovered");
        var ops = new List<PrismaticProfileOperation>();
        foreach(var section in sections)
        {
            var item=section.Proof;
            var profile=item.Feature+"Outline";
            var contour=maker.Profile(profile,"Edge",section.Curves);
            var loop=contour.Loops.Single();
            var segments=loop.Segments.Select((e,i)=>e with {
                Name="Edge"+i, Provenance=e.Provenance with { StableId=$"profile:{profile}.Outer.Edge{i}" }
            }).ToArray();
            profiles[profile]=new(profile,"XY",[new("Outer",true,segments)]);
            var intent=item.Kind switch
            {
                "Profile"=>PrismaticProfileIntent.Base,
                "Boss"=>PrismaticProfileIntent.Add,
                _=>PrismaticProfileIntent.Remove
            };
            var kind=item.Kind is "BlindHole" or "Slot" ? "Pocket" : item.Kind=="Profile" ? null : item.Kind;
            ops.Add(new(item.Feature,intent,profile,item.From,item.To,intent==PrismaticProfileIntent.Base?"Stock":"Recovered",
                "step:"+item.Feature,kind==null?null:"step:"+item.Feature,kind));
        }
        var shafts = new List<PrismaticShaftHoleFeature>();
        var bores = new List<PrismaticCounterboreHoleFeature>();
        var sinks = new List<PrismaticCountersinkHoleFeature>();
        var cuts = new List<StepCutEvidence>();
        var openings = new List<Wall>();
        var remaining = walls.ToHashSet();
        foreach (var lower in walls.Where(w => Near(w.Low,bottom)).OrderBy(w => w.X).ThenBy(w => w.Y))
        {
            if (lower.Angle != 0) throw Refuse($"Face {lower.Faces[0]} opens underneath. Flip the part.");
            remaining.Remove(lower);
            var upper = lower;
            if (!Near(lower.High,top) && !sections.Any(s=>s.Proof.Kind=="Boss" && Near(s.Proof.To,lower.High)))
            {
                var next = walls.Where(w => lower.SameAxis(w) && Near(w.Low,lower.High) && Near(w.High,top)).ToArray();
                if (next is not [var seat] || !remaining.Remove(seat) || seat.R1 <= lower.R0+Tol)
                    throw Refuse($"Face {lower.Faces[0]} needs one coaxial seat opening to +Z.");
                upper = seat;
            }
            var (x,y,_,_,r,_,_) = lower;
            if (Math.Min(Math.Min(x-x0,x1-x),Math.Min(y-y0,y1-y)) <= upper.R1+Tol ||
                openings.Any(o => double.Hypot(o.X-x,o.Y-y) <= upper.R1+o.R1+Tol))
                throw Refuse($"Separate the opening at face {upper.Faces[0]} from adjacent holes and outside edges.");
            openings.Add(upper);
            var name = $"Hole{cuts.Count+1}";
            var stable = "step:"+name;
            var shaft = name+"Core";
            profiles[shaft] = maker.Profile(shaft,"Wall",new LineArcFullCircle2D((x,y),r));
            double d = 2*r, entry = 2*upper.R1;
            if (upper == lower)
            {
                shafts.Add(new(name,stable,shaft,x,y,d,bottom,lower.High,"Relief",stable));
                ops.Add(new(name,PrismaticProfileIntent.Remove,shaft,bottom,lower.High,"Relief",stable,stable,"Hole<Shaft>",d));
            }
            else if (upper.Angle > 0)
            {
                if (!Near(upper.R0,r)) throw Refuse($"Face {upper.Faces[0]} has a step below the cone.");
                var angle = Near(upper.Angle,90) ? 90 : upper.Angle;
                sinks.Add(new(name,stable,shaft,x,y,d,entry,angle,bottom,top,"Relief",stable));
                ops.Add(new(name,PrismaticProfileIntent.Remove,shaft,bottom,top,"Relief",stable,stable,"Hole<Countersink>",d));
            }
            else
            {
                var floor = shoulders.FindIndex(p => Near(p.Z,upper.Low) && Near(p.X,x) && Near(p.Y,y)
                    && Near(p.Inner,r) && Near(p.Outer,upper.R1));
                if (floor < 0) throw Refuse($"Face {upper.Faces[0]} needs a flat counterbore floor.");
                shoulders.RemoveAt(floor);
                var seatProfile = name+"Seat";
                profiles[seatProfile] = maker.Profile(seatProfile,"Wall",new LineArcFullCircle2D((x,y),upper.R1));
                bores.Add(new(name,stable,shaft,seatProfile,x,y,d,entry,top-upper.Low,bottom,top,"Relief",stable));
                ops.Add(new(name+"Shaft",PrismaticProfileIntent.Remove,shaft,bottom,top,"Relief",stable,stable,"Hole<Counterbore>",d));
                ops.Add(new(name+"Counterbore",PrismaticProfileIntent.Remove,seatProfile,upper.Low,top,"Relief",stable,stable,"Hole<Counterbore>",entry));
            }
            var faces = lower.Faces.Union(upper.Faces).Order().ToArray();
            cuts.Add(new(name,faces,faces.Select(i => body.Bindings.GetFaceBinding(new(i)).SourceStepEntityId).OfType<int>().ToArray()));
        }
        if (remaining.Count != 0 || shoulders.Count != 0)
            throw Refuse($"Unaccounted wall or floor on face {remaining.FirstOrDefault()?.Faces[0] ?? shoulders[0].Face}. Check for blind or extra steps.");
        evidence = cuts.ToArray();
        var levels = ops.SelectMany(o => new[] {o.From,o.To}).Distinct().Order().ToArray();
        return new(new(nameOfPart,"XY","+Z",new("LegacyImplicitWorldXY",0,0,0,"XY","+Z","+X",false),
            ops,levels,"step-plate",ShaftHoles:shafts,CounterboreHoles:bores,CountersinkHoles:sinks),profiles,[]);
    }

    private static bool Vertical(Vector3D v) => Near(v.X,0) && Near(v.Y,0);
}
