using Aetheris.Geometry;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Surfacing;

/// <summary>Materializes bounded polynomial supports as open midsurfaces or thin closed CAD panels.</summary>
public static partial class SurfacePatchBrepMaterializer
{
    /// <summary>One open, exactly bound midsurface face. This is not a closed solid or
    /// a qualified STEP solid export. Clamped full-domain polynomial supports only.</summary>
    public static BrepBody MaterializeSheet(BSplineSurfaceWithKnots spline) => MaterializeSheet(spline,null);

    public static BrepBody MaterializeSheet(PanelIr panel) => panel.SurfaceConstruction.PartitionedSheet ?? MaterializeSheet(
        panel.RealizedSpline ?? throw new ArgumentException("Expected a spline support."),
        panel.Trim);

    internal static SheetSegment[] Rectangle(BSplineSurfaceWithKnots spline)
    {
        var uv = new SurfaceParameterPoint[] { new(spline.DomainStartU, spline.DomainStartV), new(spline.DomainEndU, spline.DomainStartV),
            new(spline.DomainEndU, spline.DomainEndV), new(spline.DomainStartU, spline.DomainEndV) };
        string[] names = ["South","East","North","West"];
        return Boundaries(spline).Select((curve,i)=>new SheetSegment(names[i],curve,
            PcurveGeometry.Line(new(curve.DomainStart,curve.DomainEnd),uv[i],uv[(i+1)%4]))).ToArray();
    }

    private static BrepBody MaterializeSheet(BSplineSurfaceWithKnots spline, ProjectedTrim? trim) =>
        BuildSheets([(spline,trim)]);

    public static BrepBody Stitch(IReadOnlyList<PanelIr> panels)
    {
        if (panels.Any(p=>p.SurfaceConstruction.Junction!=null && p.Trim==null))
            return StitchJunction(panels);
        if (panels.Count<2 || panels.Any(p=>p.Trim==null || p.Orientation!=panels[0].Orientation ||
            p.Trim.Evidence.Outline!=panels[0].Trim?.Evidence.Outline ||
            p.Trim.Evidence.RecessMm!=panels[0].Trim?.Evidence.RecessMm ||
            p.Trim.Evidence.RetainedSide!=panels[0].Trim?.Evidence.RetainedSide))
            throw new ArgumentException("Stitch two or more panels with the same outline, retained side, recess and orientation.");
        return BuildSheets(panels.Select(p=>(p.RealizedSpline!,p.Trim)).ToArray());
    }

    private static BrepBody StitchJunction(IReadOnlyList<PanelIr> panels)
    {
        var junctions=panels.Select(p=>p.SurfaceConstruction.Junction).OfType<JunctionEvidence>().ToArray();
        var plane=junctions[0].Plane;
        if (panels.Any(p=>p.Trim!=null || p.Orientation!=panels[0].Orientation) ||
            junctions.Any(j=>j.Plane!=plane || j.Supports.Any(id=>panels.Count(p=>p.AuthoredPatch.StableId==id)!=1)))
            throw new ArgumentException("Stitch the full junction with its four untrimmed supports in one plane and orientation.");
        var nets=panels.Select(p=>p.RealizedSpline ?? throw new ArgumentException("Expected a spline.")).ToArray();
        var bounds=nets.Select(p=>SurfaceJunction.CheckGraph(p,plane)).ToArray();
        const double eps=1e-8;
        for(int i=0;i<nets.Length;i++)
        for(int j=0;j<i;j++)
        {
            var a=bounds[i];
            var b=bounds[j];
            double u=Math.Min(a.X+a.W,b.X+b.W)-Math.Max(a.X,b.X);
            double v=Math.Min(a.Y+a.H,b.Y+b.H)-Math.Max(a.Y,b.Y);
            if (u>eps && v>eps) throw new ArgumentException("Overlapping junction supports. Trim the domains to the opening.");
            if (u < -eps || v < -eps || (u<=eps && v<=eps)) continue;
            bool alongU=u<=eps;
            bool first=alongU ? a.X<b.X : a.Y<b.Y;
            string edge=alongU ? "U" : "V";
            var join=SurfaceReview.CompareEdges(nets[i],edge+(first?"1":"0"),nets[j],edge+(first?"0":"1"));
            if (join.Status!="G2WithinSampledTolerance")
                throw new ArgumentException($"Match the full G2 edges of {panels[i].StableId} and {panels[j].StableId}. Found {join.Status}.");
        }
        return BuildSheets(nets.Select(n=>(n,(ProjectedTrim?)null)).ToArray());
    }

    internal static BrepBody SewOpening(IReadOnlyList<(BSplineSurfaceWithKnots,ProjectedTrim?)> sheets)
        => BuildSheets(sheets,fill:true);

    internal static BrepBody Partition(BSplineSurfaceWithKnots surface,IReadOnlyList<ProjectedTrim> regions) =>
        BuildSheets(regions.Select(t=>(surface,(ProjectedTrim?)t)).ToArray(),partition:true);

    private static BrepBody BuildSheets(IReadOnlyList<(BSplineSurfaceWithKnots Surface, ProjectedTrim? Trim)> sheets, IReadOnlyList<bool>? senses=null,bool fill=false,bool partition=false)
    {
        var builder=new TopologyBuilder();
        var geometry=new BrepGeometryStore();
        var bindings=new BrepBindingModel();
        var vertices=new Dictionary<VertexId,Point3D>();
        var faces=new List<FaceId>();
        var seams=new Dictionary<(VertexId,VertexId),(EdgeId Edge,BSpline3Curve Curve,int Face)>();
        var joins=new List<(int A,int B)>();
        int edgeCount=0;
        VertexId Vertex(Point3D p)
        {
            if (sheets.Count>1)
                foreach(var (id,point) in vertices)
                    if ((point-p).Length<=1e-7) return id;
            var vertex=builder.AddVertex();
            vertices.Add(vertex,p);
            return vertex;
        }
        foreach(var (spline,trim) in sheets)
        {
            if (spline.IsRational || spline.KnotMultiplicitiesU[0]!=spline.DegreeU+1
                || spline.KnotMultiplicitiesU[^1]!=spline.DegreeU+1 || spline.KnotMultiplicitiesV[0]!=spline.DegreeV+1
                || spline.KnotMultiplicitiesV[^1]!=spline.DegreeV+1)
                throw new ArgumentException("spline-sheet-support: Require a clamped polynomial support.");
            var support=new SurfaceGeometryId(partition ? 1 : faces.Count+1);
            if (!partition || faces.Count==0) geometry.AddSurface(support,SurfaceGeometry.FromBSplineSurfaceWithKnots(spline));
            var loops=new List<LoopId>();
            var traces=new List<(CoedgeId Use,PcurveGeometry Trace)>();
            bool aligned=senses?[faces.Count] ?? true;
            foreach(var raw in trim?.Loops ?? [Rectangle(spline)])
            {
                var boundary=aligned ? raw : raw.Reverse().Select(ReverseSegment).ToArray();
                var count=boundary.Count;
                var ids=boundary.Select(e=>Vertex(e.Curve.Evaluate(e.Curve.DomainStart))).ToArray();
                var loop=builder.AllocateLoopId();
                var uses=Enumerable.Range(0,count).Select(_=>builder.AllocateCoedgeId()).ToArray();
                for(int i=0;i<count;i++)
                {
                    var (name,curve,trace)=boundary[i];
                    var start=ids[i]; var end=ids[(i+1)%count];
                    bool rim=partition || fill || senses!=null || sheets.Count>1 && !name.StartsWith("Trim",StringComparison.Ordinal);
                    if(start==end || rim && seams.ContainsKey((start,end)))
                        throw new ArgumentException("A seam collapsed or runs in the same direction on both panels.");
                    EdgeId edge;
                    bool reversed=false;
                    if (rim && seams.TryGetValue((end,start),out var peer))
                    {
                        if (peer.Face<0 || peer.Face==faces.Count)
                            throw new ArgumentException("A seam requires exactly two different incident panels.");
                        // Compare both spatial curves on the union of their knot partitions before sharing.
                        var breaks=curve.KnotValues.Concat(peer.Curve.KnotValues.Select(k=>1-k)).Distinct().Order().ToArray();
                        for(int k=1;k<breaks.Length;k++)
                        for(int j=0;j<=12;j++)
                        {
                            var t=breaks[k-1]+(breaks[k]-breaks[k-1])*j/12;
                            if ((curve.Evaluate(t)-peer.Curve.Evaluate(1-t)).Length>2e-7)
                                throw new ArgumentException("The support heights disagree along the seam. Match their boundary curves.");
                        }
                        edge=peer.Edge;
                        reversed=true;
                        trace=ReverseTrace(trace);
                        joins.Add((peer.Face,faces.Count));
                        seams[(end,start)]=(edge,peer.Curve,-1);
                    }
                    else
                    {
                        edge=builder.AddEdge(start,end);
                        if (rim) seams.Add((start,end),(edge,curve,faces.Count));
                        var id=new CurveGeometryId(++edgeCount);
                        geometry.AddCurve(id,CurveGeometry.FromBSpline(curve));
                        bindings.AddEdgeBinding(new(edge,id,new(curve.DomainStart,curve.DomainEnd)));
                    }
                    builder.AddCoedge(new(uses[i],edge,loop,uses[(i+1)%count],uses[(i+count-1)%count],reversed));
                    traces.Add((uses[i],trace));
                }
                builder.AddLoop(new Loop(loop,uses));
                loops.Add(loop);
            }
            var face=builder.AddFace(loops);
            bindings.AddFaceBinding(new(face,support,aligned));
            foreach(var (use,trace) in traces) bindings.AddPcurveBinding(new(use,face,support,trace));
            faces.Add(face);
        }
        var connected=new HashSet<int>{0};
        for(int i=0;i<faces.Count;i++)
            foreach(var (a,b) in joins)
                if (connected.Contains(a) || connected.Contains(b)) { connected.Add(a); connected.Add(b); }
        if (connected.Count!=faces.Count)
            throw new ArgumentException("Stitch group is disconnected. Align matching support edges and the retained sides of the cut.");
        // A partial match on an outside cut can hide a crack in the second
        // half of a seam. Every rim incident on the same cut across the seam
        // must be accounted for, even when the faces are already connected.
        if (senses!=null && seams.Any(s=>s.Value.Face>=0))
            throw new ArgumentException("Panel solid has an open edge. Check the return and support seams.");
        if (fill && (seams.Values.Count(s=>s.Face==0)!=4 || seams.Values.Any(s=>s.Face>0)))
            throw new ArgumentException("Unmatched opening seam. Check the polygon and local patch boundaries.");
        if (partition && seams.Values.Any(edge=>edge.Face>0))
            throw new ArgumentException("An insert is missing its matching skin edge.");
        if (!partition && sheets.Count>1 && senses==null && sheets[0].Trim!=null)
        {
            var unmatched=seams.Where(s=>s.Value.Face>=0).ToArray();
            foreach(var (key,value) in unmatched)
            foreach(var (other,peer) in unmatched)
            {
                if (value.Face>=peer.Face) continue;
                var plane=sheets[value.Face].Trim!.Evidence.Plane;
                var a=HeightSurface.Project(plane,vertices[key.Item1]);
                var b=HeightSurface.Project(plane,vertices[key.Item2]);
                var c=HeightSurface.Project(plane,vertices[other.Item1]);
                var d=HeightSurface.Project(plane,vertices[other.Item2]);
                static bool Overlap(double a,double b,double c,double d) =>
                    Math.Min(Math.Max(a,b),Math.Max(c,d))-Math.Max(Math.Min(a,b),Math.Min(c,d))>1e-7;
                if (Math.Abs(a.X-b.X)<1e-7 && Math.Abs(c.X-d.X)<1e-7 && Math.Abs(a.X-c.X)<1e-7 && Overlap(a.Y,b.Y,c.Y,d.Y)
                    || Math.Abs(a.Y-b.Y)<1e-7 && Math.Abs(c.Y-d.Y)<1e-7 && Math.Abs(a.Y-c.Y)<1e-7 && Overlap(a.X,b.X,c.X,d.X))
                    throw new ArgumentException("A projected seam is only partly matched. Align the full support boundaries.");
            }
        }
        builder.AddBody([builder.AddShell(faces)]);
        return new(builder.Model,geometry,bindings,vertices);
    }

    public static (BrepBody? Body,IReadOnlyList<SurfacingDiagnostic> Diagnostics) Materialize(
        SurfaceGeometry support,Func<double,double,Point3D> evaluate,double thickness=1d)
    {
        ArgumentNullException.ThrowIfNull(support);ArgumentNullException.ThrowIfNull(evaluate);
        if(!double.IsFinite(thickness)||thickness<=0)return(null,[new("surfacing-panel-thickness-invalid","Panel thickness must be finite and positive.")]);
        if(support.BSplineSurfaceWithKnots is not { } spline)return(null,[new("surfacing-support-incompatible","Bounded gallery panel materialization currently requires a non-rational B-spline support.")]);
        var dz=new Vector3D(0,0,thickness);var bottom=new[]{evaluate(0,0),evaluate(1,0),evaluate(1,1),evaluate(0,1)};var top=bottom.Select(p=>p+dz).ToArray();
        if(bottom.Any(p=>!double.IsFinite(p.X)||!double.IsFinite(p.Y)||!double.IsFinite(p.Z)))return (null,[new("surfacing-boundary-invalid","Patch corner coordinates must be finite.")]);
        var builder=new TopologyBuilder();var vb=bottom.Select(_=>builder.AddVertex()).ToArray();var vt=top.Select(_=>builder.AddVertex()).ToArray();var eb=Enumerable.Range(0,4).Select(i=>builder.AddEdge(vb[i],vb[(i+1)%4])).ToArray();var et=Enumerable.Range(0,4).Select(i=>builder.AddEdge(vt[i],vt[(i+1)%4])).ToArray();var ev=Enumerable.Range(0,4).Select(i=>builder.AddEdge(vb[i],vt[i])).ToArray();
        var faces=new List<FaceId>{AddFace(builder,eb.Select(Use.F).ToArray()),AddFace(builder,et.Reverse().Select(Use.R).ToArray())};for(var i=0;i<4;i++)faces.Add(AddFace(builder,[Use.F(eb[i]),Use.F(ev[(i+1)%4]),Use.R(et[i]),Use.R(ev[i])]));var shell=builder.AddShell(faces);builder.AddBody([shell]);
        var geometry=new BrepGeometryStore();var bindings=new BrepBindingModel();var surfaceId=1;geometry.AddSurface(new(surfaceId),support);bindings.AddFaceBinding(new(faces[0],new(surfaceId++),false));var translated=Translate(spline,dz);geometry.AddSurface(new(surfaceId),SurfaceGeometry.FromBSplineSurfaceWithKnots(translated));bindings.AddFaceBinding(new(faces[1],new(surfaceId++),true));
        var boundaryCurves=Boundaries(spline);for(var i=0;i<4;i++){var curve=boundaryCurves[i];geometry.AddCurve(new(i+1),CurveGeometry.FromBSpline(curve));bindings.AddEdgeBinding(new(eb[i],new(i+1),new ParameterInterval(curve.DomainStart,curve.DomainEnd)));var raised=Translate(curve,dz);geometry.AddCurve(new(i+5),CurveGeometry.FromBSpline(raised));bindings.AddEdgeBinding(new(et[i],new(i+5),new ParameterInterval(raised.DomainStart,raised.DomainEnd)));var side=Ruled(curve,dz);geometry.AddSurface(new(surfaceId),SurfaceGeometry.FromBSplineSurfaceWithKnots(side));bindings.AddFaceBinding(new(faces[i+2],new(surfaceId++)));}
        for(var i=0;i<4;i++){geometry.AddCurve(new(i+9),CurveGeometry.FromLine(new Line3Curve(bottom[i],Direction3D.Create(dz))));bindings.AddEdgeBinding(new(ev[i],new(i+9),new ParameterInterval(0,thickness)));}
        var vertexPoints=vb.Select((id,index)=>(id,bottom[index])).Concat(vt.Select((id,index)=>(id,top[index]))).ToDictionary(pair=>pair.id,pair=>pair.Item2);var body=new BrepBody(builder.Model,geometry,bindings,vertexPoints);var validation=BrepBindingValidator.Validate(body,true);
        return validation.IsSuccess?(body,[]):(null,validation.Diagnostics.Select(d=>new SurfacingDiagnostic("surfacing-brep-invalid",d.Message)).ToArray());
    }

    private readonly record struct Use(EdgeId Edge,bool Reverse){internal static Use F(EdgeId edge)=>new(edge,false);internal static Use R(EdgeId edge)=>new(edge,true);}
    private static FaceId AddFace(TopologyBuilder builder,IReadOnlyList<Use> uses){var loop=builder.AllocateLoopId();var ids=uses.Select(_=>builder.AllocateCoedgeId()).ToArray();for(var i=0;i<ids.Length;i++)builder.AddCoedge(new Coedge(ids[i],uses[i].Edge,loop,ids[(i+1)%ids.Length],ids[(i+ids.Length-1)%ids.Length],uses[i].Reverse));builder.AddLoop(new Loop(loop,ids));return builder.AddFace([loop]);}
    private static BSplineSurfaceWithKnots Translate(BSplineSurfaceWithKnots source,Vector3D offset)=>new(source.DegreeU,source.DegreeV,source.ControlPoints.Select(row=>(IReadOnlyList<Point3D>)row.Select(p=>p+offset).ToArray()).ToArray(),source.SurfaceForm,source.UClosed,source.VClosed,source.SelfIntersect,source.KnotMultiplicitiesU,source.KnotMultiplicitiesV,source.KnotValuesU,source.KnotValuesV,source.KnotSpec);
    private static BSpline3Curve Translate(BSpline3Curve source,Vector3D offset)=>new(source.Degree,source.ControlPoints.Select(p=>p+offset).ToArray(),source.KnotMultiplicities,source.KnotValues,source.CurveForm,source.ClosedCurve,source.SelfIntersect,source.KnotSpec);
    private static BSplineSurfaceWithKnots Ruled(BSpline3Curve boundary,Vector3D offset)=>new(boundary.Degree,1,boundary.ControlPoints.Select(p=>(IReadOnlyList<Point3D>)new[]{p,p+offset}).ToArray(),"RULED_SURFACE",false,false,false,boundary.KnotMultiplicities,[2,2],boundary.KnotValues,[0d,1d],"UNSPECIFIED");
    private static IReadOnlyList<BSpline3Curve> Boundaries(BSplineSurfaceWithKnots surface)
    {
        var south=surface.ControlPoints.Select(row=>row[0]).ToArray();var east=surface.ControlPoints[^1].ToArray();var north=surface.ControlPoints.Select(row=>row[^1]).Reverse().ToArray();var west=surface.ControlPoints[0].Reverse().ToArray();
        return [Curve(surface.DegreeU,south,surface.KnotMultiplicitiesU,surface.KnotValuesU,false),Curve(surface.DegreeV,east,surface.KnotMultiplicitiesV,surface.KnotValuesV,false),Curve(surface.DegreeU,north,surface.KnotMultiplicitiesU,surface.KnotValuesU,true),Curve(surface.DegreeV,west,surface.KnotMultiplicitiesV,surface.KnotValuesV,true)];
    }
    private static BSpline3Curve Curve(int degree,IReadOnlyList<Point3D> controls,IReadOnlyList<int> multiplicities,IReadOnlyList<double> knots,bool reverse)
    {var m=reverse?multiplicities.Reverse().ToArray():multiplicities.ToArray();var k=reverse?knots.Reverse().Select(value=>knots[0]+knots[^1]-value).ToArray():knots.ToArray();return new(degree,controls,m,k,"UNSPECIFIED",false,false,"UNSPECIFIED");}
}

public sealed record SurfacingGalleryEntry(string StableId,SurfaceConstructionKind ConstructionKind,SurfaceGeometry Support,
    Func<double,double,Point3D> Evaluate,SurfaceMaterializationKind MaterializationKind,ApproximationCertificate? Approximation,
    DevelopabilityEvidence Developability,int SourceDeclarations,string AuthoringSummary,PanelIr Panel);

public static class SurfacingGallery
{
    public static IReadOnlyList<SurfacingGalleryEntry> Build()
    {
        var entries=new List<SurfacingGalleryEntry>();
        AddParametric(MathematicalSurfaces.HyperbolicParaboloid("pringles-saddle",40,30,12),9,9,4,"named HyperbolicParaboloid(width, depth, rise)");
        var canopyIr=RuledSurfaceLowering.Saddle("twisted-ruled-canopy",40,25,12);var canopy=RuledSurfaceLowering.Lower(canopyIr).Patch!;AddRuled(canopyIr,canopy,4,"two authoritative lines and straight rulings");
        var conoidA=new RuledBoundary.Line("conoid:axis",new(-35,-20,0),new(35,-20,0));var conoidB=new RuledBoundary.Arc("conoid:arch",new(0,20,0),Direction3D.Create(new(0,-1,0)),35,Direction3D.Create(new(-1,0,0)),0,double.Pi);
        var conoidIr=new RuledSurfaceIr("conoid-panel",RuledConstructionKind.RuledSurface,conoidA,conoidB,new(conoidA.StableId,"gallery","axis"),new(conoidB.StableId,"gallery","arch"));AddRuled(conoidIr,RuledSurfaceLowering.Lower(conoidIr).Patch!,5,"line-to-arc ruled conoid family");
        var south=new RuledBoundary.Line("panel:south",new(-30,-20,0),new(30,-20,0));var north=new RuledBoundary.Line("panel:north",new(-30,20,5),new(30,20,5));
        RuledBoundary west=SideArc("panel:west",-30);RuledBoundary east=SideArc("panel:east",30);
        var boundaries=new RuledBoundary[]{south,north,west,east};var bp=boundaries.Select(b=>new BoundaryProvenance(b.StableId,"gallery:boundary-panel",b.StableId)).ToArray();var boundaryIr=new BoundaryPatchIr("four-boundary-panel",south,north,west,east,bp);var panel=BoundaryPatchLowering.Lower(boundaryIr).Patch!;AddConstructed(panel,PanelFactory.FromBoundaryPatch(boundaryIr).Panel!,8,"four boundary curves; no authored control net");
        var sections=new RuledBoundary[]{Section("fairing:s0",0,0,26),Section("fairing:s1",20,12,34),Section("fairing:s2",40,4,22),Section("fairing:s3",60,0,14)};var sp=sections.Select((s,i)=>new BoundaryProvenance(s.StableId,"gallery:fairing",$"section-{i}")).ToArray();var sectionIr=new SectionSurfaceIr("section-fairing",sections,sp);var fairing=SectionSurfaceLowering.Lower(sectionIr).Patch!;AddConstructed(fairing,PanelFactory.FromSectionSurface(sectionIr).Panel!,7,"four ordered semantic sections");
        AddParametric(MathematicalSurfaces.Helicoid("helicoid-panel",32,18,.75),17,17,5,"named Helicoid(radius, rise, turns)");
        return entries;

        void AddParametric(ParametricSurfaceIr source,int cu,int cv,int declarations,string summary){var mat=ParametricSurfaceMaterializer.Materialize(source,cu,cv,.1);var p=PanelFactory.FromParametric(source,controlCountU:cu,controlCountV:cv).Panel!;entries.Add(new(source.StableId,source.ConstructionKind,SurfaceGeometry.FromBSplineSurfaceWithKnots(mat.Surface),(u,v)=>source.Evaluate(source.Domain.U.Map(u),source.Domain.V.Map(v)).Point,mat.Kind,mat.Certificate,new(DevelopabilityKind.Indeterminate,"parametric curvature classification",null,0,"Not assumed developable."),declarations,summary,p));}
        void AddRuled(RuledSurfaceIr source,RuledSurfacePatch patch,int declarations,string summary)=>entries.Add(new(patch.Ir.StableId,patch.Ir.Kind==RuledConstructionKind.RuledTransition?SurfaceConstructionKind.RuledTransition:SurfaceConstructionKind.RuledSurface,patch.ExactSurface,patch.Evaluate,patch.MaterializationKind,patch.ApproximationCertificate,patch.Developability,declarations,summary,PanelFactory.FromRuled(source).Panel!));
        void AddConstructed(ConstructedSurfacePatch patch,PanelIr p,int declarations,string summary)=>entries.Add(new(patch.StableId,patch.ConstructionKind,patch.Support,patch.Evaluate,patch.MaterializationKind,patch.ApproximationCertificate,patch.Developability,declarations,summary,p));
    }

    private static RuledBoundary.BSpline SideArc(string id,double x)
    {
        var points=new[]{new Point3D(x,-20,0),new Point3D(x-5,-7,8),new Point3D(x-5,7,10),new Point3D(x,20,5)};
        return new(id,new BSpline3Curve(3,points,[4,4],[0d,1d],"UNSPECIFIED",false,false,"UNSPECIFIED"));
    }
    private static RuledBoundary.BSpline Section(string id,double x,double z,double width)
    {
        var half=width/2;var points=new[]{new Point3D(-half,x,z),new Point3D(-half/3,x,z+4),new Point3D(half/3,x,z+4),new Point3D(half,x,z)};
        return new(id,new BSpline3Curve(3,points,[4,4],[0d,1d],"UNSPECIFIED",false,false,"UNSPECIFIED"));
    }
}

public sealed record PanelShowcase(string StableId,IReadOnlyList<PanelIr> Panels,IReadOnlyList<PanelMateRequest> Mates,PanelNetworkReport Network);

public static class PanelShowcases
{
    /// <summary>Four individually planar/developable strips joined into a deterministic folded canopy.</summary>
    public static PanelShowcase DevelopableFoldedCanopy()
    {
        var stations=new[]{(-24d,0d),(-12d,7d),(0d,-2d),(12d,8d),(24d,0d)};
        var panels=new List<PanelIr>();
        for(var i=0;i<stations.Length-1;i++)
        {
            var a=new RuledBoundary.Line($"fold:{i}:south",new(-35,stations[i].Item1,stations[i].Item2),new(35,stations[i].Item1,stations[i].Item2));
            var b=new RuledBoundary.Line($"fold:{i}:north",new(-35,stations[i+1].Item1,stations[i+1].Item2),new(35,stations[i+1].Item1,stations[i+1].Item2));
            var ir=new RuledSurfaceIr($"folded-canopy:{i}",RuledConstructionKind.RuledSurface,a,b,new(a.StableId,"showcase:folded-canopy","south"),new(b.StableId,"showcase:folded-canopy","north"));
            panels.Add(PanelFactory.FromRuled(ir,thickness:1.2,material:"Aluminum").Panel!);
        }
        var mates=Enumerable.Range(0,panels.Count-1).Select(i=>new PanelMateRequest($"folded-canopy:seam:{i}",panels[i]["North"],panels[i+1]["South"])).ToArray();
        var network=PanelNetworkValidator.Validate(panels,mates);
        return new("panel-showcase:developable-folded-canopy",panels,mates,network);
    }
}
