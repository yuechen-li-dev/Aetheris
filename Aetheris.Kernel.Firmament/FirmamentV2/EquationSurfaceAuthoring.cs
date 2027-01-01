using System.Text.Json.Serialization;
using Aetheris.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>Authored coordinates stay in the declared domain. Only spline coordinates are normalized.</summary>
public sealed record FirmamentEquationSurface(string Name, string ParameterU, string ParameterV,
    string Equation, string Representation, double? MaxDeviation, FirmamentV2SourceSpan SourceSpan,
    [property: JsonIgnore] PanelConstruction Construction)
{
    public CurvatureBlendEvidence? Blend => Construction.Blend;
    public string StableId => Construction.StableId;
    public ParametricDomain Domain => Construction.ParameterDomain;
    public string GeometryKind => Construction.MaterializationKind.ToString();
    public ApproximationCertificate Certificate => Construction.Approximation!;
    [JsonIgnore] public BoundedParametricPatch3 Source => Construction.AuthoredPatch;
}

internal static partial class ConceptPointAuthoring
{
    private static string ExpandSurfaces(string source, MathCatalog math, FirmamentCompileTimeValues? scalars,
        Action<string,string,FirmamentV2SourceSpan> error, List<FirmamentEquationCurve> outlines)
    {
        var declarations = FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document).ToArray();
        var metricGaps = new List<(int Index,string Mode,string Skin,double Width,FirmamentV2SourceSpan Span)>();
        var changes = new List<(FirmamentV2SourceSpan Span, string Text)>();
        foreach (var d in declarations.Where(d => d.Type.Name.Text is "Surface" or "Outline2"))
        {
            var owner = declarations.FirstOrDefault(o => o.Body?.Statements.Contains(d) == true);
            if (owner?.Name is null || owner.Type.Name.Text != "Struct" || owner.Modifiers.Count != 1 ||
                owner.Modifiers[0].Name.Text != "Concept" || owner.Annotation != null || owner.Clauses.Count != 0 ||
                owner.HasParameterList || owner.Type.Arguments.Count != 0 || owner.Initializer != null || owner.Occurrence ||
                d.Body is null || d.Name is null || d.Modifiers.Count != 0 || d.Occurrence || d.HasParameterList ||
                d.Clauses.Count != 0 || d.Annotation != null || d.Initializer != null || d.ResultType != null || d.Type.Arguments.Count != 0)
            {
                error("surface-header-invalid","Declare a named Surface directly in a plain, unplaced Concept Struct.",d.Span);
                continue;
            }
            var id = owner.Name.Text + "." + d.Name.Text;
            try
            {
                if (math.Surfaces.Count >= 192) throw new FormatException("Use at most 192 surfaces per compilation.");
                if (math.Surfaces.ContainsKey(id) || owner.Body!.Statements.OfType<DeclarationSyntax>().Count(m => m.Name?.Text == d.Name.Text) != 1)
                    throw new FormatException("Use a unique member name.");
                var fields = new Dictionary<string,ExpressionSyntax>(StringComparer.OrdinalIgnoreCase);
                foreach (var statement in d.Body.Statements)
                    if (statement is not FieldSyntax field || !fields.TryAdd(field.Name.Text,field.Value))
                        throw new FormatException("Supply each named field once.");
                ExpressionSyntax? Take(string key) => fields.Remove(key,out var e) ? e : null;
                string Choice(string key,string fallback) => Take(key) switch
                {
                    null => fallback, ReferenceSyntax r => r.Name.Text,
                    _ => throw new FormatException($"Expected an identifier for {key}.")
                };
                SequenceSyntax Pair(string key) =>
                    Take(key) is SequenceSyntax { Kind: SequenceKind.List, Items.Count: 2 } pair &&
                    pair.Items.All(item => item.Name is null && item.Default is null) ? pair
                    : throw new FormatException($"Supply two items in {key}.");
                double Scalar(ExpressionSyntax expression, string unit)
                {
                    if (!math.Evaluate(expression, new Dictionary<string,(double,string)>(),out var value,out var actual)
                        || actual != unit || !double.IsFinite(value))
                        throw new FormatException(unit == "" ? "Provide finite dimensionless bounds." : "Provide a finite length in mm.");
                    return value;
                }
                ParameterInterval2 Domain(string key)
                {
                    var pair = Pair(key);
                    return new(Scalar(pair.Items[0].Value,""),Scalar(pair.Items[1].Value,""));
                }
                if (d.Type.Name.Text=="Outline2")
                {
                    var frame=Choice("on","XY");
                    var mode=Choice("interpolation","Linear");
                    if (mode is not ("Linear" or "PeriodicCubic"))
                        throw new FormatException("Use Linear or PeriodicCubic interpolation.");
                    var gap=mode=="PeriodicCubic" && Take("gap") is { } width ? Scalar(width,"mm") : 0;
                    var gapMode=mode=="PeriodicCubic" ? Choice("gapMode","Projected") : "Projected";
                    var skin=Take("gapOn");
                    if (gapMode is not ("Projected" or "PhysicalClearance" or "SurfaceDistance"))
                        throw new FormatException("Use gapMode: Projected, PhysicalClearance or SurfaceDistance.");
                    if (gapMode=="Projected" && skin!=null)
                        throw new FormatException("Remove gapOn for a projected gap.");
                    var gapOn=FirmamentSyntaxValues.Reference(skin);
                    if (gapMode!="Projected" && (!(gap>0) || gapOn==null))
                        throw new FormatException("A measured gap needs a positive gap and gapOn: Body.Skin covering the whole outline.");
                    if (frame is not ("XY" or "XZ" or "YZ") || Take("vertices") is not SequenceSyntax
                        { Kind: SequenceKind.List, Items.Count: >=3 and <=4096 } vertices || fields.Count!=0 ||
                        outlines.Count>=128 || outlines.Any(c=>c.Name==id))
                        throw new FormatException("Use a unique Outline2 on XY, XZ or YZ with 3 to 4096 vertices.");
                    var xy=vertices.Items.Select(item=>
                    {
                        if (item.Name!=null || item.Default!=null || item.Value is not SequenceSyntax { Kind: SequenceKind.List, Items.Count:2 } pair ||
                            pair.Items.Any(p=>p.Name!=null || p.Default!=null))
                            throw new FormatException("Each outline vertex needs two length coordinates.");
                        return pair.Items.Select(p=>Scalar(p.Value,"mm")).ToArray();
                    }).ToArray();
                    var spline=mode=="PeriodicCubic" ? new PeriodicOutline(xy.Select(p=>new OutlineVertex(p[0],p[1])).ToArray(),gapOn==null ? gap : 0) : null;
                    var segments=spline?.Spans.Select(c=>new FirmamentEquationCurveSegment(c.Start,c.End,"CubicBezier",
                        [[c.A.X,c.A.Y],[c.B.X,c.B.Y],[c.C.X,c.C.Y],[c.D.X,c.D.Y]])).ToArray() ??
                        xy.Select((point,i)=>new FirmamentEquationCurveSegment(i,i+1,"Line",[point,xy[(i+1)%xy.Length]])).ToArray();
                    if (gapOn!=null) metricGaps.Add((outlines.Count,gapMode,gapOn,gap,d.Span));
                    outlines.Add(new("concept-curve:"+id,id,"Point2","t",0,segments[^1].End,frame,"Exact",
                        spline==null ? "Polyline" : "PeriodicCubic",null,0,segments,true,spline!=null,
                        FirmamentSyntaxWriter.Expression(vertices),scalars?.OriginalPointSpan(d.Span,source) ?? d.Span)
                        { SplineOutline=spline });
                    changes.Add((d.Span,Blank(source.Substring(d.Span.Start,d.Span.Length))));
                    continue;
                }
                var depths=Take("depthRows");
                if ((depths ?? Take("stationRows")) is { } data)
                {
                    static SequenceSyntax Items(ExpressionSyntax e) =>
                        e is SequenceSyntax { Kind:SequenceKind.List } list &&
                        list.Items.All(x=>x.Name==null && x.Default==null) ? list :
                        throw new FormatException("Use rectangular station rows.");
                    Point3D Triple(ExpressionSyntax e,string unit)
                    {
                        var a=Items(e).Items;
                        if(a.Count!=3) throw new FormatException("Supply three coordinates.");
                        return new(Scalar(a[0].Value,unit),Scalar(a[1].Value,unit),Scalar(a[2].Value,unit));
                    }
                    var scale=Take("scale") is { } factors ? Triple(factors,"") : new Point3D(1,1,1);
                    var offset=Take("offset") is { } shift ? Triple(shift,"mm") : new Point3D(0,0,0);
                    if (!(scale.X>0 && scale.Y>0 && scale.Z>0)) throw new FormatException("Use positive scale factors.");
                    Point3D Place(Point3D p)=>new(offset.X+p.X*scale.X,offset.Y+p.Y*scale.Y,offset.Z+p.Z*scale.Z);
                    var rows=Items(data).Items.Select(r=>Items(r.Value).Items).ToArray();
                    int n=rows.Length,m=n==0 ? 0 : rows[0].Count;
                    if(n is <3 or >512 || m is <3 or >512 || rows.Any(r=>r.Count!=m))
                        throw new FormatException("Use 3 to 512 stations on each axis with equal row lengths.");
                    double[] Stations(string key,int count)=>StationSurface.Parameters(count,
                        Take(key) is { } samples ? Items(samples).Items.Select(t=>Scalar(t.Value,"")).ToArray() : null);
                    var ku=Stations("stationsU",n);
                    var kv=Stations("stationsV",m);
                    var lift=Take("lift") is { } liftLaw
                        ? FirmamentPanelCompiler.Expression(math.BindLaw(liftLaw,"u","v")) : null;
                    if(lift!=null && lift.Unit!=UnitDimension.Length)
                        throw new FormatException("Use a length for the station lift over normalized u and v.");
                    Point3D[][] points;
                    (double X,double Y,double W,double H)? chart=null;
                    if(depths!=null)
                    {
                        if(Take("eye") is not { } e) throw new FormatException("Give the projection eye below the XY plane.");
                        var eye=Triple(e,"mm");
                        var ur=Pair("rangeU"); var vr=Pair("rangeV");
                        double x=Scalar(ur.Items[0].Value,"mm"), y=Scalar(vr.Items[0].Value,"mm");
                        double w=Scalar(ur.Items[1].Value,"mm")-x, h=Scalar(vr.Items[1].Value,"mm")-y;
                        var mirror=Choice("symmetry","None");
                        if (!(eye.Z<0 && w>0 && h>0) || mirror is not ("None" or "MirrorV") || mirror=="MirrorV" && y!=0)
                            throw new FormatException("Use a negative eye Z, increasing eye-relative ranges and start V at zero for MirrorV.");
                        int mid=mirror=="MirrorV" ? m-1 : 0;
                        if(mid>0)
                            kv=StationSurface.Parameters(2*m-1,[..kv.Skip(1).Reverse().Select(t=>(1-t)/2),..kv.Select(t=>(1+t)/2)]);
                        chart=(x,mid==0 ? y : -h,w,mid==0 ? h : 2*h);
                        var bounds=chart.Value;
                        points=rows.Select((row,i)=>Enumerable.Range(-mid,m+mid).Select(j=>
                        {
                            var z=Scalar(row[Math.Abs(j)].Value,"mm");
                            if(z<=eye.Z) throw new FormatException("Every station must be above the eye.");
                            double f=1-z/eye.Z;
                            return Place(new(eye.X+(x+w*ku[i])*f,eye.Y+(bounds.Y+bounds.H*kv[j+mid])*f,z));
                        }).ToArray()).ToArray();
                    }
                    else points=rows.Select(r=>r.Select(a=>Place(Triple(a.Value,"mm"))).ToArray()).ToArray();
                    if(fields.Count!=0) throw new FormatException($"Unknown station grid field '{fields.Keys.First()}'.");
                    if(lift!=null)
                        for(int i=0;i<n;i++)
                        for(int j=0;j<points[i].Length;j++)
                        {
                            var p=points[i][j];
                            var dz=lift.Evaluate(ku[i],kv[j]).Value;
                            points[i][j]=new(p.X,p.Y,p.Z+dz);
                        }
                    var grid=StationSurface.Create("concept-surface:"+id,points,ku,kv) with { StationChart=chart };
                    math.Surfaces.Add(id,new(id,"u","v",depths==null ? "stationRows" : "depthRows","StationGrid",null,
                        scalars?.OriginalPointSpan(d.Span,source) ?? d.Span,grid));
                    changes.Add((d.Span,Blank(source.Substring(d.Span.Start,d.Span.Length))));
                    continue;
                }
                if (Take("heightPoles") is { } poles)
                {
                    var plane = Choice("on","XY");
                    var rangeU = Pair("rangeU");
                    var rangeV = Pair("rangeV");
                    if (fields.Count != 0) throw new FormatException($"Unknown height net field '{fields.Keys.First()}'.");
                    static SequenceSyntax ListOf(ExpressionSyntax e) =>
                        e is SequenceSyntax { Kind: SequenceKind.List } list &&
                        list.Items.All(x=>x.Name==null && x.Default==null) ? list :
                        throw new FormatException("Use a list of length rows for heightPoles.");
                    var rows = ListOf(poles).Items;
                    if (rows.Count is < 4 or > 128 || rows.Any(row=>ListOf(row.Value).Items.Count is < 4 or > 128))
                        throw new FormatException("Use 4 to 128 height poles on each axis.");
                    var heights = rows.Select(row=>ListOf(row.Value).Items
                        .Select(h=>Scalar(h.Value,"mm")).ToArray()).ToArray();
                    var grid = HeightSurface.Create("concept-surface:"+id,plane,
                        Scalar(rangeU.Items[0].Value,"mm"),Scalar(rangeU.Items[1].Value,"mm"),
                        Scalar(rangeV.Items[0].Value,"mm"),Scalar(rangeV.Items[1].Value,"mm"),heights);
                    math.Surfaces.Add(id,new(id,"u","v","heightPoles on "+plane,"HeightNet",null,
                        scalars?.OriginalPointSpan(d.Span,source) ?? d.Span,grid));
                    changes.Add((d.Span,Blank(source.Substring(d.Span.Start,d.Span.Length))));
                    continue;
                }
                if (Take("fillG2") is { } fill)
                {
                    var parentName=FirmamentSyntaxValues.Reference(fill);
                    var openingName=FirmamentSyntaxValues.Reference(Take("opening"));
                    if (parentName==null || !math.Surfaces.TryGetValue(parentName,out var parent) ||
                        outlines.SingleOrDefault(o=>o.Name==openingName) is not { GeometryKind:"Polyline" } path)
                        throw new FormatException("Use fillG2 with an earlier cubic skin and opening with an earlier polygonal Outline2.");
                    var polygon=path.Segments.Select(s=>new OutlineVertex(s.Controls[0][0],s.Controls[0][1])).ToArray();
                    double? limit=Take("maxGuideError") is { } bound ? Scalar(bound,"mm") : null;
                    OpeningGuide[] guides=Take("guideStations") switch
                    {
                        null=>[],
                        SequenceSyntax { Kind:SequenceKind.List,Items.Count:>=1 and <=256 } list=>
                            list.Items.Select(item=>
                            {
                                if (item.Name!=null || item.Default!=null ||
                                    item.Value is not SequenceSyntax { Kind:SequenceKind.List,Items.Count:3 } row ||
                                    row.Items.Any(v=>v.Name!=null || v.Default!=null))
                                    throw new FormatException("Specify each station as [first axis, second axis, height] in lengths.");
                                return new OpeningGuide(Scalar(row.Items[0].Value,"mm"),Scalar(row.Items[1].Value,"mm"),
                                    Scalar(row.Items[2].Value,"mm"));
                            }).ToArray(),
                        _=>throw new FormatException("Supply 1 to 256 guide stations or omit guideStations.")
                    };
                    if (fields.Count!=0) throw new FormatException($"Unknown fill field '{fields.Keys.First()}'.");
                    var result=SurfaceOpening.Fill("concept-surface:"+id,parent.Construction,path.StableId,path.Frame,polygon,guides,limit);
                    math.Surfaces.Add(id,new(id,"u","v",parentName,"FillG2",null,
                        scalars?.OriginalPointSpan(d.Span,source) ?? d.Span,result));
                    changes.Add((d.Span,Blank(source.Substring(d.Span.Start,d.Span.Length))));
                    continue;
                }
                if (Take("junctionG2") is { } junction)
                {
                    if (junction is not SequenceSyntax { Kind: SequenceKind.List, Items.Count:4 } edges)
                        throw new FormatException("Supply four junctionG2 boundaries in U1, U0, V1, V0 order.");
                    string[] suffixes=[".U1",".U0",".V1",".V0"];
                    var supports=edges.Items.Select((item,i)=>
                    {
                        var name=FirmamentSyntaxValues.Reference(item.Value);
                        if (item.Name!=null || item.Default!=null || name==null ||
                            !name.EndsWith(suffixes[i],StringComparison.Ordinal) ||
                            !math.Surfaces.TryGetValue(name[..^3],out var parent))
                            throw new FormatException($"Use an earlier surface ending in {suffixes[i]} at junction rail {i+1}.");
                        return parent.Construction;
                    }).ToArray();
                    static SequenceSyntax GridRow(ExpressionSyntax e) =>
                        e is SequenceSyntax { Kind:SequenceKind.List, Items.Count:>=1 and <=32 } list &&
                        list.Items.All(x=>x.Name==null && x.Default==null) ? list :
                        throw new FormatException("Supply 1 to 32 rows and columns of guide heights.");
                    var guides=Take("guideHeights") is { } guide ? GridRow(guide).Items.Select(row=>
                        GridRow(row.Value).Items.Select(h=>Scalar(h.Value,"mm")).ToArray()).ToArray() : [];
                    double? limit=Take("maxGuideError") is { } bound ? Scalar(bound,"mm") : null;
                    var plane=Choice("on","XY");
                    if (fields.Count!=0) throw new FormatException($"Unknown junction field '{fields.Keys.First()}'.");
                    var patchNet=SurfaceJunction.Build("concept-surface:"+id,plane,supports,guides,limit);
                    math.Surfaces.Add(id,new(id,"u","v",FirmamentSyntaxWriter.Expression(edges),"JunctionG2",null,
                        scalars?.OriginalPointSpan(d.Span,source) ?? d.Span,patchNet));
                    changes.Add((d.Span,Blank(source.Substring(d.Span.Start,d.Span.Length))));
                    continue;
                }
                if (fields.ContainsKey("blendG2"))
                {
                    var rails = Pair("blendG2");
                    PanelConstruction Rail(int index, string suffix)
                    {
                        var name = FirmamentSyntaxValues.Reference(rails.Items[index].Value);
                        if (name == null || !name.EndsWith(suffix,StringComparison.Ordinal) ||
                            !math.Surfaces.TryGetValue(name[..^suffix.Length],out var parent))
                            throw new FormatException($"Use a previously declared surface ending in {suffix} for rail {index+1}.");
                        return parent.Construction;
                    }
                    (double Left,double Right) Rate(string key, double fallback)
                    {
                        if (!fields.TryGetValue(key,out var value)) return (fallback,fallback);
                        try
                        {
                            if (value is SequenceSyntax)
                            {
                                var pair = Pair(key);
                                return (Scalar(pair.Items[0].Value,""),Scalar(pair.Items[1].Value,""));
                            }
                            var constant = Scalar(Take(key)!,"");
                            return (constant,constant);
                        }
                        catch (FormatException) { throw new FormatException($"Use one finite dimensionless value or a pair at U0 and U1 for {key}."); }
                    }
                    var speedA = Rate("startSpeed",1);
                    var speedB = Rate("endSpeed",1);
                    var accelA = Rate("startAcceleration",0);
                    var accelB = Rate("endAcceleration",0);
                    var blend = CurvatureBlend.Build("concept-surface:"+id,Rail(0,".V1"),Rail(1,".V0"),
                        speedA.Left,speedB.Left,accelA.Left,accelB.Left,new(speedA.Right,speedB.Right,accelA.Right,accelB.Right));
                    if (fields.Count != 0) throw new FormatException($"Unknown blend field '{fields.Keys.First()}'.");
                    math.Surfaces.Add(id,new(id,"u","v",FirmamentSyntaxWriter.Expression(rails),"BlendG2",null,
                        scalars?.OriginalPointSpan(d.Span,source) ?? d.Span,blend));
                    changes.Add((d.Span,Blank(source.Substring(d.Span.Start,d.Span.Length))));
                    continue;
                }
                var parameters = Pair("parameters");
                if (parameters.Items[0].Value is not ReferenceSyntax a || parameters.Items[1].Value is not ReferenceSyntax b ||
                    a.Name.Text == b.Name.Text) throw new FormatException("Use distinct parameter names.");
                var u = a.Name.Text;
                var v = b.Name.Text;
                var domain = new ParametricDomain(Domain("domainU"),Domain("domainV"));
                var from = Take("from") ?? throw new FormatException("Supply from: with a Point3 equation.");
                var representation = Choice("representation","Exact");
                var deviation = Take("maxDeviation");
                var curvatureField = Take("maxCurvatureErrorPerMm");
                double? curvature = null;
                if (curvatureField != null)
                {
                    if (representation != "Approximate" || !math.Evaluate(curvatureField,new Dictionary<string,(double,string)>(),
                        out var limit,out var unit) || unit != "" || !double.IsFinite(limit) || limit <= 0)
                        throw new FormatException("maxCurvatureErrorPerMm requires Approximate and a positive numeric value in inverse millimetres.");
                    curvature = limit;
                }
                if (Choice("on","World") != "World") throw new FormatException("Use the World frame.");
                if (fields.Count != 0) throw new FormatException($"Unknown field '{fields.Keys.First()}'.");
                if (representation is not ("Exact" or "Approximate") || (representation == "Approximate") != (deviation != null))
                    throw new FormatException("Choose Exact without maxDeviation or Approximate with a positive maxDeviation.");
                double? tolerance = deviation == null ? null : Scalar(deviation,"mm");
                if (tolerance is <= 0) throw new FormatException("Use a positive maxDeviation.");
                if (math.BindLaw(from,u,v) is not CallSyntax { Target: ReferenceSyntax { Name.Text: "Point3" }, Arguments.Count: 3 } point)
                    throw new FormatException("The surface law must return Point3.");
                SurfaceScalarExpression Coordinate(int i) => FirmamentPanelCompiler.Expression(point.Arguments[i].Value,u,v);
                var law = new SurfacePointExpression(Coordinate(0),Coordinate(1),Coordinate(2));
                if (tolerance == null && !SurfaceInterpolation.IsBicubic(law))
                    throw new FormatException("Exact requires a polynomial through degree three in each parameter. Use Approximate with maxDeviation.");
                var patch = new ParametricSurfaceIr("concept-surface:" + id, SurfaceConstructionKind.ParametricSurface,
                    domain,law,"firmament:Surface:" + id);
                var construction = PanelFactory.ParametricConstruction(patch,tolerance: tolerance ?? .1,maxCurvatureErrorPerMm: curvature);
                if (construction.Approximation!.SingularSamples > 0)
                    throw new FormatException("An inspection point has no regular normal. Check the two parameter directions.");
                math.Surfaces.Add(id,new(id,u,v,FirmamentSyntaxWriter.Expression(from),representation,tolerance,
                    scalars?.OriginalPointSpan(d.Span,source) ?? d.Span,construction));
                changes.Add((d.Span,Blank(source.Substring(d.Span.Start,d.Span.Length))));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException or ArithmeticException)
            {
                error("surface-admission-failed",$"{d.Type.Name.Text} '{id}': {ex.Message}",d.Span);
            }
        }
        // Resolve once, after all Concept members. Split panels may cover only
        // part of the outline and must consume the very same pair of rims.
        foreach (var gap in metricGaps)
        {
            var outline=outlines[gap.Index];
            try
            {
                if (!math.Surfaces.TryGetValue(gap.Skin,out var master) ||
                    master.Construction.Support.BSplineSurfaceWithKnots is not { } net)
                    throw new ArgumentException($"Unknown gapOn surface '{gap.Skin}'. Use the full Concept surface name.");
                outlines[gap.Index]=outline with { SplineOutline=outline.SplineOutline!.WithMetricGap(
                    gap.Mode,gap.Width,gap.Skin,outline.Frame,net) };
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ArithmeticException)
            {
                error("surface-admission-failed",$"Outline2 '{outline.Name}': {ex.Message}",gap.Span);
            }
        }
        return Apply(source,changes);
    }
}
