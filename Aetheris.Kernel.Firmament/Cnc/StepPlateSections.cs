using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record StepSectionEvidence(string Feature, string Kind, double From, double To,
    int CapFace, int[] WallFaces, int[] StepEntities, double? Radius);

// Recover extrusions from actual cap loops. The opposite rim must be an entire loop on
// the deck. Never extrapolate a cut from a bounding box or consume an adjacent side cut.
internal static partial class StepPlateRecovery
{
    private sealed record Section(StepSectionEvidence Proof, LineArcProfileCurve2D[] Curves, FaceId Deck);

    private static Section[] Sections(BrepBody body,double bottom, bool local = false)
    {
        var topology=body.Topology;
        var faces=topology.Faces.ToArray();
        var owners=faces.SelectMany(f=>f.LoopIds.SelectMany(body.GetCoedgeIds)
            .Select(c=>(Edge:body.GetCoedgeEdgeId(c),Face:f.Id))).ToLookup(p=>p.Edge,p=>p.Face);
        var horizontal=new Dictionary<FaceId,double>();
        Face? underside=null;
        foreach(var face in faces)
        {
            if(!body.TryGetFaceSurfaceGeometry(face.Id,out var s) || s?.Plane is not { } plane ||
                !Vertical(plane.Normal.ToVector())) continue;
            if((plane.Normal.ToVector().Z>0)==body.Bindings.GetFaceBinding(face.Id).Orientation.IsAlignedWithSurface)
                horizontal.Add(face.Id,plane.Origin.Z);
            else if(Near(plane.Origin.Z,bottom))
            {
                if(underside!=null) throw Refuse("Use a single bottom plane.");
                underside=face;
            }
        }
        if(underside==null) throw Refuse("The part needs a flat underside.");
        LoopId Outer(Face face)
        {
            var outer=face.LoopIds.Where(l=>body.Bindings.TryGetFaceBoundaryRoleBinding(l,out var b) &&
                b.Role==FaceBoundaryRole.Outer).ToArray();
            return outer.Length==1 ? outer[0] : throw Refuse($"Check the outer trim on face {face.Id.Value}.");
        }
        Point3D P(VertexId vertex)=>body.TryGetVertexPoint(vertex,out var p)?p:throw Refuse("Missing rim vertex.");
        EdgeId[] Edges(LoopId loop)=>body.GetCoedgeIds(loop).Select(body.GetCoedgeEdgeId).ToArray();
        var used=new HashSet<FaceId>();
        var sections=new List<Section>();
        // Direct editing only needs the cap and its complete opposite rim.
        // The outside stock can have a chamfer that CAM cannot yet reproduce.
        if (local)
        {
            foreach (var (id,z) in horizontal)
            {
                used.Clear();
                try { Read(topology.GetFace(id),z,false); }
                catch (InvalidDataException) { /* Not a closed extrusion on this deck. */ }
            }
            return sections.ToArray();
        }
        var deck=Read(underside,bottom,true);
        foreach(var (id,z) in horizontal.OrderBy(p=>p.Key.Value))
        {
            if(id==deck) continue;
            var face=topology.GetFace(id);
            // A concentric two-ring shoulder is handled by the coaxial hole recognizer.
            if(z<horizontal[deck] && face.LoopIds.Count==2 && face.LoopIds.SelectMany(Edges)
                .All(e=>body.TryGetEdgeCurveGeometry(e,out var c) && c?.Circle3!=null)) continue;
            if(z<horizontal[deck] && face.LoopIds.Count!=1)
                throw Refuse($"Face {id.Value} has islands or nested cuts. Separate the pocket.");
            if(Read(face,z,false)!=deck)
                throw Refuse($"Face {id.Value} needs a separate machining level.");
        }
        return sections.ToArray();

        FaceId Read(Face cap,double z,bool stock)
        {
            var rim=Outer(cap);
            var sides=Edges(rim).SelectMany(e=>owners[e]).Where(id=>id!=cap.Id).Distinct().ToArray();
            var opposite=new HashSet<EdgeId>();
            InvalidDataException Invalid(string why)=>Refuse($"Check face {cap.Id.Value}. {why}");
            if(!used.Add(cap.Id)) throw Invalid("Overlapping features.");
            foreach(var side in sides)
            {
                var wall=topology.GetFace(side);
                if(!used.Add(side)||wall.LoopIds.Count!=1||!body.TryGetFaceSurfaceGeometry(side,out var support)||
                    !(support?.Plane is { } plane && Near(plane.Normal.ToVector().Z,0) ||
                      support?.Cylinder is { } cyl && Vertical(cyl.Axis.ToVector())))
                    throw Invalid($"Wall face {side.Value} is not a separate vertical extrusion. Check for edge breakouts, draft or a chamfer.");
                foreach(var edgeId in Edges(wall.LoopIds[0]))
                {
                    var edge=topology.GetEdge(edgeId);
                    var a=P(edge.StartVertexId);
                    var b=P(edge.EndVertexId);
                    if(Near(a.Z,b.Z))
                    {
                        if(!Near(a.Z,z)) opposite.Add(edgeId);
                        else if(!owners[edgeId].Contains(cap.Id)) throw Invalid("Interrupted rim.");
                    }
                    else if(!Near(a.X,b.X)||!Near(a.Y,b.Y)||!body.TryGetEdgeCurveGeometry(edgeId,out var curve)||curve?.Line3==null)
                        throw Invalid("Use vertical wall seams.");
                }
            }
            var other=opposite.SelectMany(e=>owners[e]).Where(horizontal.ContainsKey).Distinct().ToArray();
            if(other is not [var target] || Near(horizontal[target],z) ||
                !topology.GetFace(target).LoopIds.Any(l=>opposite.SetEquals(Edges(l)) && (l==Outer(topology.GetFace(target)))==stock))
                throw Invalid("The opposite wall edges must form one complete outline. Separate intersecting features.");
            var level=horizontal[target];
            var curves=new List<LineArcProfileCurve2D>();
            foreach(var use in body.GetCoedgeIds(rim).Select(topology.GetCoedge))
            {
                var id=use.EdgeId;
                var direction=DirectedEdgeUse.Resolve(topology.GetEdge(id),use);
                var a=P(direction.StartVertexId);
                var b=P(direction.EndVertexId);
                if(!body.TryGetEdgeCurveGeometry(id,out var c)) throw Invalid("Missing cap trim.");
                if(c?.Line3!=null) curves.Add(new LineArcLineSegment2D((a.X,a.Y),(b.X,b.Y)));
                else if(c?.Circle3 is { } arc && Vertical(arc.Normal.ToVector()) &&
                    body.Bindings.GetEdgeBinding(id).TrimInterval is { } t)
                {
                    var center=arc.Center;
                    var sweep=Math.Abs(t.End-t.Start);
                    if(Near(sweep,Math.Tau)) curves.Add(new LineArcFullCircle2D((center.X,center.Y),arc.Radius));
                    else
                    {
                        var mid=arc.Evaluate((t.Start+t.End)/2);
                        var start=Math.Atan2(a.Y-center.Y,a.X-center.X);
                        var turn=(a.X-center.X)*(mid.Y-center.Y)-(a.Y-center.Y)*(mid.X-center.X);
                        curves.Add(new LineArcCircularArc2D((center.X,center.Y),arc.Radius,start,Math.CopySign(sweep,turn)));
                    }
                }
                else throw Invalid("Only line and circular trims are supported.");
            }
            // CAD exporters often split an end radius at the cylinder seam.
            for(int i=curves.Count-1;i>=0 && curves.Count>1;i--)
            {
                int j=(i+1)%curves.Count;
                if(curves[i] is LineArcCircularArc2D a && curves[j] is LineArcCircularArc2D b &&
                   Near(a.Center.X,b.Center.X) && Near(a.Center.Y,b.Center.Y) && Near(a.Radius,b.Radius) &&
                   a.SweepAngleRadians*b.SweepAngleRadians>0)
                {
                    curves[i]=a with { SweepAngleRadians=a.SweepAngleRadians+b.SweepAngleRadians };
                    curves.RemoveAt(j);
                }
            }
            var arcs=curves.OfType<LineArcCircularArc2D>().ToArray();
            if(arcs.Length==curves.Count && arcs.Length>0 && arcs.All(a=>Near(a.Radius,arcs[0].Radius) &&
                Near(a.Center.X,arcs[0].Center.X) && Near(a.Center.Y,arcs[0].Center.Y)) &&
                Near(arcs.Sum(a=>Math.Abs(a.SweepAngleRadians)),Math.Tau))
                curves=[new LineArcFullCircle2D(arcs[0].Center,arcs[0].Radius)];
            var round=curves.Count==1 ? curves[0] as LineArcFullCircle2D : null;
            bool slot=arcs.Length==2 && curves.Count==4 && arcs.All(a=>Near(Math.Abs(a.SweepAngleRadians),Math.PI)) &&
                Near(arcs[0].Radius,arcs[1].Radius);
            var kind=stock ? "Profile" : z>level ? "Boss" : round!=null ? "BlindHole" : slot ? "Slot" : "Pocket";
            var name=stock ? "stock" : kind+(1+sections.Count(s=>s.Proof.Kind==kind));
            var proof=new StepSectionEvidence(name,kind,Math.Min(z,level),Math.Max(z,level),cap.Id.Value,
                sides.Select(i=>i.Value).Order().ToArray(),
                sides.Append(cap.Id).Select(i=>body.Bindings.GetFaceBinding(i).SourceStepEntityId).OfType<int>().Order().ToArray(),
                round?.Radius ?? (arcs.Length>0 && arcs.All(a=>Near(a.Radius,arcs[0].Radius)) ? arcs[0].Radius : null));
            sections.Add(new(proof,curves.ToArray(),target));
            return target;
        }
    }
}
