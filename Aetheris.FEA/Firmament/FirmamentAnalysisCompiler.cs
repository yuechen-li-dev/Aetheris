using Aetheris.Continuum.Boundaries;
using System.Globalization;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Scope = Aetheris.Kernel.Firmament.FirmamentV2.Syntax.FirmamentSyntaxScope;
using System.Text.RegularExpressions;
using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.Continuum.Regions.Analytic;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Semantics;
using Aetheris.Kernel.StandardLibrary.Materials;
using Aetheris.FEA.Geometry;
using Aetheris.FEA.Mechanics;
using Aetheris.SheetMetal;
using System.Security.Cryptography;
using System.Text;

namespace Aetheris.FEA.Firmament;

public sealed record FirmamentAnalysisResource(string Name,string ContentHash,BrepBody Body);
public sealed record FirmamentAnalysisCompilation(LinearElasticAnalysisIr? Analysis,IReadOnlyList<AnalysisDiagnostic> Diagnostics,TimeSpan CompilationTime)
{
    public bool IsSuccess=>Analysis is not null&&!Diagnostics.Any(item=>item.Severity==AnalysisDiagnosticSeverity.Error);
}

/// <summary>Firmament analysis-intent compiler. Geometry, materials and selections are fully resolved before solver execution.</summary>
public static class FirmamentAnalysisCompiler
{
    public static IReadOnlyList<Aetheris.Kernel.Core.Diagnostics.KernelDiagnostic> KernelDiagnostics(FirmamentAnalysisCompilation compilation) => KernelDiagnostics(compilation.Diagnostics);
    public static IReadOnlyList<Aetheris.Kernel.Core.Diagnostics.KernelDiagnostic> KernelDiagnostics(IReadOnlyList<AnalysisDiagnostic> diagnostics) =>
        diagnostics.Select(d=>new Aetheris.Kernel.Core.Diagnostics.KernelDiagnostic(
            Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticCode.ValidationFailed,
            d.Severity==AnalysisDiagnosticSeverity.Error?Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticSeverity.Error:Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticSeverity.Warning,
            d.Code+": "+d.Message,"Firmament.Analysis")
        {OriginalSourceSpan=d.Provenance is {Length:>0} span?new(span.Start,span.Length):null}).ToArray();
    /// <summary>An Analysis of one part. One inside an Assembly is part of that product; <see cref="AssemblyAnalysisCompiler"/> reads it.</summary>
    public static bool IsAnalysisSource(string source) => FirmamentAnalysisSyntax.Mentions(source)
        && FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document).Any(FirmamentAnalysisSyntax.Is)
        && !AssemblyAnalysisCompiler.IsAssemblyAnalysis(source);
    public static FirmamentAnalysisCompilation Compile(string source,string? sourcePath=null,string? sourceDirectory=null,IReadOnlyDictionary<string,FirmamentAnalysisResource>? resources=null,IMaterialResolver? materialResolver=null)
    {
        var started=System.Diagnostics.Stopwatch.GetTimestamp();var diagnostics=new List<AnalysisDiagnostic>();
        var vibration=FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document).Any(d=>FirmamentAnalysisSyntax.Is(d)&&d.Type.Name.Text==FirmamentAnalysisSyntax.Vibration);
        var binding=new FirmamentDomainBinding(source,sourcePath??"<memory>",vibration?FirmamentAnalysisSyntax.Vibration:FirmamentAnalysisSyntax.LinearElastic,new HashSet<string>(StringComparer.Ordinal));
        diagnostics.AddRange(binding.Diagnostics.Select(d=>new AnalysisDiagnostic(d.Code,AnalysisDiagnosticSeverity.Error,d.Message,
            new(sourcePath??"<memory>",d.SourceSpan?.Start??0,d.SourceSpan?.Length??0,d.Target??"analysis admission"))));
        if(diagnostics.Count>0)return Done(null,diagnostics,started);
        source=binding.Source;
        var declarations=FirmamentSyntaxTraversal.Declarations(binding.Document).ToArray();
        var analyses=declarations.Where(FirmamentAnalysisSyntax.Is).ToArray();
        if(analyses.Length!=1)return Done(null,[Error("firmament-analysis-cardinality","Exactly one Analysis declaration is required, LinearElastic or Vibration.",sourcePath)],started);
        var declaration=analyses[0];
        var block=new Scope(declaration,source,sourcePath??"<memory>",binding.Nominal,binding.OriginalSpan).AllowModifier("Analysis").AllowModifier("analysis");
        var open=0;
        var analysisSpan=new AnalysisProvenance(sourcePath??"<memory>",declaration.Span.Start,declaration.Span.Length,"Analysis "+declaration.Type.Name.Text+" "+declaration.Name?.Text);
        var chars=source.ToCharArray();for(var i=declaration.Span.Start;i<declaration.Span.Start+declaration.Span.Length;i++)if(chars[i] is not ('\r' or '\n'))chars[i]=' ';
        var partRegions=NamedRegionAuthoring.Resolve(new string(chars),new string(chars));
        if(partRegions.Diagnostics.Count>0)
            return Done(null,partRegions.Diagnostics.Select(d=>new AnalysisDiagnostic(d.Code,AnalysisDiagnosticSeverity.Error,d.Message,
                d.SourceSpan is {} span?new(sourcePath??"<memory>",binding.OriginalSpan(span)?.Start??span.Start,span.Length,"Region"):analysisSpan)).ToArray(),started);
        var stripped=partRegions.Source;
        var modeText=(vibration?null:Scalar(block,"mode"))??nameof(AnalysisMode.ProductionSolid);
        if((!Enum.TryParse<AnalysisMode>(modeText,true,out var mode)||!Enum.IsDefined(mode))){diagnostics.Add(Error("fea-analysis-mode-invalid",$"Analysis mode '{modeText}' is unsupported.",sourcePath));return Done(null,diagnostics,started);}
        var bodyExpression=Scalar(block,"body")??string.Empty;
        var bodyValue=block.Take("Body");
        var inlineCall=bodyValue as CallSyntax;
        var inlinePath=inlineCall is {Arguments.Count:1} && FirmamentSyntaxValues.Reference(inlineCall.Target) is "inlineSTEP" or "InlineStep"
            && inlineCall.Arguments[0].Name is null && inlineCall.Arguments[0].Value is LiteralSyntax {Kind:LiteralKind.String}
            ? FirmamentSyntaxValues.Reference(inlineCall.Arguments[0].Value):null;
        var bodyName=inlinePath is not null?"body":bodyExpression;var resourceName=(Scalar(block,"bodyResource")??string.Empty).TrimStart('$');
        IContinuumRegion? region=null;string sourceKind="";string? resourceHash=null;string? brepBodyId=null;string bodyId="";IReadOnlyDictionary<string,string> semanticFaceIds=new Dictionary<string,string>();var namedRegions=new Dictionary<string,SemanticValue>(StringComparer.Ordinal);MidsurfacePatchGraph? midsurfacePatchGraph=null;SheetMetalPartIr? sheetMetalPart=null;
        var openings=new List<ThroughOpening>();BrepBody? importedBody=null,builtBody=null;IReadOnlyList<ImportedFaceMeasurement>? importedFaces=null;var unnamed=new HashSet<string>(StringComparer.Ordinal);
        var sourceParse=FirmamentV2Parser.Parse(stripped,sourceDirectory);var directInline=sourceParse.Document?.Solids.SingleOrDefault(item=>item.Name==bodyName)?.InlineStep;
        Func<string,IReadOnlyList<FaceId>>? builtFaces=null;var builtWalls="";
        // A claim about an imported face that the file contradicts says so itself, not as a part that does not build.
        if((sourceParse.SyntaxDiagnostics??[]).Where(d=>d.Code.StartsWith("firmament-recognize-",StringComparison.Ordinal)).ToArray() is { Length: >0 } claims)
            return Done(null,claims.Select(d=>new AnalysisDiagnostic(d.Code,AnalysisDiagnosticSeverity.Error,d.Message,
                d.SourceSpan is { } at?new(sourcePath??"<memory>",binding.OriginalSpan(at)?.Start??at.Start,at.Length,"Region"):analysisSpan)).ToArray(),started);
        if(SheetMetalFirmament.LooksLikeSheetMetal(stripped))
        {
            if(mode!=AnalysisMode.ExperimentalShell){diagnostics.Add(Error("thinwall-mode-required","Native SheetMetal analysis requires explicit Mode: ExperimentalShell.",sourcePath));return Done(null,diagnostics,started);}
            var authored=SheetMetalFirmament.Compile(stripped,sourcePath??"<memory>");
            if(!authored.IsSuccess||authored.Part is null){diagnostics.AddRange(authored.Diagnostics.Select(x=>new AnalysisDiagnostic(x.Code,AnalysisDiagnosticSeverity.Error,x.Message,analysisSpan)));return Done(null,diagnostics,started);}
            sheetMetalPart=authored.Part;bodyId=bodyName;sourceKind=nameof(AnalysisGeometrySourceKind.NativeSheetMetal);
            var expectedBody=sheetMetalPart.StableId.StartsWith("sheetmetal-",StringComparison.Ordinal)?sheetMetalPart.StableId[11..]:sheetMetalPart.StableId;
            if(!bodyId.Equals(expectedBody,StringComparison.Ordinal)){diagnostics.Add(Error("thinwall-sheetmetal-body-mismatch",$"Analysis Body '{bodyId}' does not name native SheetMetal body '{expectedBody}'.",sourcePath));return Done(null,diagnostics,started);}
            var projected=ThinWallAnalysisAuthority.Project(sheetMetalPart,analysisSpan);diagnostics.AddRange(projected.Diagnostics);
            if(!projected.IsSuccess)return Done(null,diagnostics,started);
            midsurfacePatchGraph=projected.Graph;
            var combined=midsurfacePatchGraph!.Patches.Select(x=>x.ParameterDomain.Bounds).ToArray();
            var maxR=combined.Max(x=>x.Max.X-x.Min.X);var maxS=combined.Max(x=>x.Max.Y-x.Min.Y);
            region=new AxisAlignedBoxRegion(new RegionId(bodyId+":sheetmetal-analysis-projection"),new(new(0,0,-1),new(maxR,maxS,1)));
        }
        else if(resourceName.Length>0||directInline is not null||inlinePath is not null)
        {
            if(!sourceParse.IsSuccess && !AdmitResourceDocument(binding,source,sourcePath,declaration,diagnostics))return Done(null,diagnostics,started);
            bodyId=bodyName.Length>0?bodyName:resourceName;sourceKind="InlineStep";
            FirmamentAnalysisResource resource;
            if(resourceName.Length>0)
            {
                if(resources is null||!resources.TryGetValue(resourceName,out resource!)){diagnostics.Add(Error("firmament-analysis-resource-missing",$"InlineStep analysis resource '${resourceName}' is not bound.",sourcePath));return Done(null,diagnostics,started);}
            }
            else if(directInline is not null)
            {
                var imported=directInline!.RuntimeBody is { } pinned?Aetheris.Kernel.Core.Results.KernelResult<BrepBody>.Success(pinned):Step242Importer.ImportBody(directInline.SourceText??File.ReadAllText(directInline.NormalizedPath));
                if(!imported.IsSuccess||imported.Value is null){diagnostics.Add(Error("firmament-analysis-inline-step-import-failed",string.Join("; ",imported.Diagnostics.Select(item=>item.Message)),sourcePath));return Done(null,diagnostics,started);}
                resource=new(bodyId,directInline.ContentHash,imported.Value);
                var faceMap=new Dictionary<string,FaceId>(StringComparer.Ordinal);
                foreach(var pair in directInline.TopologyMap.FaceEntityToFaceId){var token=pair.Value.StartsWith("face-",StringComparison.Ordinal)?pair.Value[5..]:pair.Value;if(int.TryParse(token,out var id))faceMap[pair.Key]=new(id);}
                semanticFaceIds=faceMap.ToDictionary(pair=>pair.Key,pair=>pair.Value.Value.ToString(CultureInfo.InvariantCulture),StringComparer.Ordinal);
                if(sourceParse.Document!.RecognizedRegions?.Count>0)
                {
                    var semanticRoot=FirmamentSemanticValues.FromRecognizedRegions(sourceParse.Document,resource.Body,faceMap,directInline.ContentHash,new(sourcePath??"<memory>",0,stripped.Length)).Single(value=>value.Type.Name=="ImportedBody");
                    foreach(var member in semanticRoot.ExposedMembers)namedRegions[bodyId+"."+member.Key]=member.Value;
                }
            }
            else
            {
                var relativePath=inlinePath!;
                var normalizedPath=Path.GetFullPath(relativePath,sourceDirectory??Directory.GetCurrentDirectory());
                if(!File.Exists(normalizedPath)){diagnostics.Add(Error("firmament-analysis-inline-step-file-missing",$"InlineStep analysis file was not found: {normalizedPath}",sourcePath));return Done(null,diagnostics,started);}
                var stepText=File.ReadAllText(normalizedPath);var imported=Step242Importer.ImportBody(stepText);
                if(!imported.IsSuccess||imported.Value is null){diagnostics.Add(Error("firmament-analysis-inline-step-import-failed",string.Join("; ",imported.Diagnostics.Select(item=>item.Message)),sourcePath));return Done(null,diagnostics,started);}
                resource=new(bodyId,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stepText))).ToLowerInvariant(),imported.Value);
                var entityFaceIds=new Dictionary<string,string>(StringComparer.Ordinal);var ordinal=0;
                foreach(Match entity in Regex.Matches(stepText,@"(?m)^\s*(#[0-9]+)\s*=\s*ADVANCED_FACE\s*\(",RegexOptions.CultureInvariant))entityFaceIds[entity.Groups[1].Value]=(++ordinal).ToString(CultureInfo.InvariantCulture);
                semanticFaceIds=entityFaceIds;
            }
            var points=resource.Body.Topology.Vertices.Select(v=>resource.Body.TryGetVertexPoint(v.Id,out var point)?point:(Point3D?)null).Where(p=>p.HasValue).Select(p=>p!.Value).ToArray();
            if(points.Length==0){diagnostics.Add(Error("firmament-analysis-inline-step-bounds-unavailable","Imported STEP has no exact vertex positions for bounded M5 CIR recognition.",sourcePath));return Done(null,diagnostics,started);}
            var rawMin=new Point3D(points.Min(p=>p.X),points.Min(p=>p.Y),points.Min(p=>p.Z));var rawMax=new Point3D(points.Max(p=>p.X),points.Max(p=>p.Y),points.Max(p=>p.Z));const double stepMeters=0.001;var size=(rawMax-rawMin)*stepMeters;var center=new Vector3D((rawMin.X+rawMax.X)*stepMeters/2,(rawMin.Y+rawMax.Y)*stepMeters/2,(rawMin.Z+rawMax.Z)*stepMeters/2);
            if(resource.Body.Topology.Faces.Count()==6&&resource.Body.Bindings.FaceBindings.All(binding=>resource.Body.Geometry.GetSurface(binding.SurfaceGeometryId).Kind==SurfaceGeometryKind.Plane))
            {
                var faceIds=new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(var faceBinding in resource.Body.Bindings.FaceBindings)
                {
                    var plane=resource.Body.Geometry.GetSurface(faceBinding.SurfaceGeometryId).Plane!.Value;var n=plane.Normal.ToVector();
                    var token=double.Abs(n.X)>0.9?(double.Abs(plane.Origin.X-rawMin.X)<double.Abs(plane.Origin.X-rawMax.X)?"x-min":"x-max")
                        :double.Abs(n.Y)>0.9?(double.Abs(plane.Origin.Y-rawMin.Y)<double.Abs(plane.Origin.Y-rawMax.Y)?"y-min":"y-max")
                        :(double.Abs(plane.Origin.Z-rawMin.Z)<double.Abs(plane.Origin.Z-rawMax.Z)?"z-min":"z-max");
                    faceIds[token]=faceBinding.FaceId.Value.ToString(CultureInfo.InvariantCulture);
                }
                region=new ExactBrepBoxContinuumRegion(new RegionId(bodyId+":imported-box-cir"),size.X,size.Y,size.Z,Transform3D.CreateTranslation(center),faceIds);
                semanticFaceIds=faceIds;
            }
            else
            {
                ImportedBrepAnalysisRegion importedRegion;
                try{importedRegion=new ImportedBrepAnalysisRegion(new RegionId(bodyId+":imported-brep-cir"),resource.Body,stepMeters);}
                catch(Exception exception) when(exception is NotSupportedException or InvalidOperationException or ArgumentException)
                {diagnostics.Add(Error("firmament-analysis-inline-step-cir-unsupported",$"Imported STEP cannot be lowered to the bounded analysis domain: {exception.Message}",sourcePath));return Done(null,diagnostics,started);}
                if(!importedRegion.TryValidateOccupancySupport(out var evidence)){diagnostics.Add(Error("firmament-analysis-inline-step-containment-unsupported",$"Imported STEP cannot provide deterministic occupied-material classification. {evidence}",sourcePath));return Done(null,diagnostics,started);}
                region=importedRegion;
            }
            importedBody=resource.Body;resourceHash=resource.ContentHash;brepBodyId=resource.Body.Topology.Bodies.Single().Id.Value.ToString(CultureInfo.InvariantCulture);
        }
        else if(Native() is { } refusal)
        {
            // Boxes and plates with through openings have regions of their own. Any other solid is built and analysed as its BRep.
            if(mode!=AnalysisMode.ProductionSolid || refusal.Count==0 || !refusal.All(d=>d.Code is "fea-compose-unsupported" or "firmament-analysis-native-feature-unsupported" or "firmament-analysis-body-unsupported"))
                return Done(null,refusal,started);
            diagnostics.RemoveAll(refusal.Contains);
            if(Built(refusal) is { } problem) return Done(null,problem,started);
        }
        // Null when the body has an analysis region of its own; otherwise why it has none.
        IReadOnlyList<AnalysisDiagnostic>? Native()
        {
            if(Aetheris.Kernel.Firmament.Materializer.PrismaticProfileCompositionParser.IsCompositionSource(stripped))
            {
                var units=declarations.Where(d=>d.Type.Name.Text=="Model")
                    .SelectMany(d=>d.Body?.Statements.OfType<FieldSyntax>()??[])
                    .Where(f=>FirmamentSyntaxFields.SameField(f.Name.Text,"Units"))
                    .Select(f=>FirmamentSyntaxValues.Reference(f.Value)).ToArray();
                if(units is not ["mm"] || declarations.Any(d=>d.Type.Name.Text is "EdgeFinish" or "Pattern"))
                    return [Error("fea-compose-unsupported","Use a millimetre Model with explicit through cuts and no edge finishes or patterns.",sourcePath)];
                var refusal=StockBinding.Compose(stripped,bodyName,openings,out var stock);
                if(refusal!=null || mode==AnalysisMode.ExperimentalShell)
                    return [Error("fea-compose-unsupported",refusal??"Use ProductionSolid or LayeredPlate for Compose stock.",sourcePath)];
                bodyId=bodyName; sourceKind="FirmamentNative";
                var id=new RegionId(bodyName+":cir");
                region=openings.Count==0 ? new AxisAlignedBoxRegion(id,stock)
                    : openings.Count==1 && openings[0].HalfSpine.LengthSquared==0
                        ? new BlockWithCylindricalHoleRegion(id,stock,openings[0].Radius,openings[0].Center)
                        : new PerforatedStock(id,stock,openings);
            }
            else
            {
                var parse=sourceParse;
                var parsedSolid=parse.Document?.Solids.SingleOrDefault(item=>item.Name==bodyName);
                var parsedBox=parsedSolid?.Box;
                if(parsedSolid is not null && (parsedSolid.ConstructionPolicy!=FirmamentV2ConstructionPolicy.Solid || parsedSolid.Hollow is not null))
                    return [Error("firmament-analysis-native-feature-unsupported","Native analysis cannot replace a hollow body with a filled Box. Analyze the exported STEP body.",sourcePath)];
                var units=parse.Document?.Units??declarations.SelectMany(d=>d.Body?.Statements.OfType<FieldSyntax>()??[]).Where(f=>FirmamentSyntaxFields.SameField(f.Name.Text,"Units")).Select(f=>FirmamentSyntaxValues.Reference(f.Value)).FirstOrDefault()??"";
                double[] sizeRaw;
                if(parsedBox is not null)sizeRaw=parsedBox.Size.ToArray();
                else
                {
                    var legacyBoxes=declarations.Where(d=>d.Type.Name.Text=="solid" && d.Name?.Text==bodyName && FirmamentSyntaxValues.Reference(d.Annotation)=="Box").ToArray();
                    if(legacyBoxes.Length!=1){diagnostics.Add(Error("firmament-analysis-body-unsupported",$"Body '{bodyName}' is not a solid this part declares.",sourcePath));return [..diagnostics];}
                    var boxScope=new Scope(legacyBoxes[0] with {Annotation=null},source,sourcePath??"<memory>",binding.Nominal,binding.OriginalSpan);
                    sizeRaw=Numbers(boxScope.Take("Size"));
                    diagnostics.AddRange(boxScope.CompleteTree().Select(d=>new AnalysisDiagnostic(d.Code,AnalysisDiagnosticSeverity.Error,d.Message,analysisSpan)));
                }
                if(sizeRaw.Length!=3){diagnostics.Add(Error("firmament-analysis-body-size-invalid",$"Body '{bodyName}' requires three Box dimensions.",sourcePath));return [..diagnostics];}
                var scale=UnitScale(units);if(scale is null){diagnostics.Add(Error("firmament-analysis-length-unit-unsupported",$"Analysis body length unit '{units}' is unsupported; use mm, cm, or m.",sourcePath));return [..diagnostics];}
                var size=sizeRaw.Select(value=>value*scale.Value).ToArray();var bounds=new BoundingBox3D(new(0,0,0),new(size[0],size[1],size[2]));
                var legacyModify=declarations.Where(d=>d.Type.Name.Text=="modify" && d.Name?.Text==bodyName).ToArray();double? holeRadius=null;
                var legacy = declarations.Any(d=>d.Type.Name.Text=="solid" && FirmamentSyntaxValues.Reference(d.Annotation)=="Box");
                if(legacy && !AdmitLegacyGeometry(binding.Document,source,sourcePath,bodyName,declaration,diagnostics))return [..diagnostics];
                Point3D? holeCenter = null;
                var modifications = parse.Document?.ModifyBlocks?.Where(item => item.TargetSolid == bodyName).ToArray() ?? [];
                var semanticHoles = modifications.SelectMany(item => item.SemanticHoles).ToArray();
                if (semanticHoles.Length > 0)
                {
                    if(modifications.Any(item=>item.Regions.Count>0 || item.EdgeFinishes?.Count>0 || item.Perforations?.Count>0) ||
                        semanticHoles.Length>1 && mode==AnalysisMode.ExperimentalShell)
                        return [Error("firmament-analysis-native-feature-unsupported","Use ProductionSolid or LayeredPlate for multiple through shafts. Remove additional feature kinds.",sourcePath)];
                    foreach(var hole in semanticHoles)
                    {
                        if(hole.Variant!=FirmamentV2SemanticHoleVariant.Shaft || hole.EndCondition.Kind!=FirmamentV2SemanticHoleEndKind.ThroughAll ||
                            hole.EntryFace.Axis is not ("+Z" or "-Z") || hole.Placement is FirmamentV2ConstructionPlaneHolePlacement)
                            return [Error("firmament-analysis-native-feature-unsupported","Use face-local Z through shafts or analyze the exported STEP.",sourcePath)];
                        holeRadius=hole.ShaftDiameter*scale.Value/2;
                        holeCenter=new(size[0]/2+hole.Center.U*scale.Value,size[1]/2+hole.Center.V*scale.Value,size[2]/2);
                        openings.Add(new(hole.Name,holeCenter.Value,holeRadius.Value,Vector3D.Zero));
                    }
                    if(ThroughOpening.Check(bounds,openings) is { } problem)
                        return [Error("firmament-analysis-native-hole-outside",problem,sourcePath)];
                }
                else if(legacyModify.Length>0)
                {
                    var cuts=legacyModify.SelectMany(d=>FirmamentSyntaxTraversal.Declarations(d)).Where(d=>d.Type.Name.Text=="cut" && d.Name?.Text=="Cylinder").ToArray();
                    if(cuts.Length!=1)return [Error("firmament-analysis-native-feature-unsupported","Legacy native analysis admits exactly one through-cylinder cut.",sourcePath)];
                    var cutScope=new Scope(cuts[0],source,sourcePath??"<memory>");var radius=cutScope.Take("Radius");var through=cutScope.Take("Through");
                    if(!Face(through,"-Z"))cutScope.Invalid("Through","Legacy analysis cut must reach face(-Z).");
                    if(!FirmamentSyntaxValues.TryMeasure(radius,"",out var r)||!double.IsFinite(r)||r<=0)cutScope.Invalid("Radius");
                    holeRadius=r*scale.Value;
                    diagnostics.AddRange(cutScope.CompleteTree().Select(d=>new AnalysisDiagnostic(d.Code,AnalysisDiagnosticSeverity.Error,d.Message,analysisSpan)));
                }
                if(semanticHoles.Length==0 && modifications.Length>0)return [Error("firmament-analysis-native-feature-unsupported","Native analysis cannot omit Modify features; analyze exported STEP for this feature combination.",sourcePath)];
                region=openings.Count>1?new PerforatedStock(new RegionId(bodyName+":cir"),bounds,openings):holeRadius is null?new AxisAlignedBoxRegion(new RegionId(bodyName+":cir"),bounds):new BlockWithCylindricalHoleRegion(new RegionId(bodyName+":cir"),bounds,holeRadius.Value,holeCenter);
                if(!parse.IsSuccess && !legacy)
                    return [..parse.Diagnostics.Select(code=>Error(code,"Native V2 geometry must pass normal frontend admission; no analysis fallback is permitted.",sourcePath)).ToArray()];
                bodyId=bodyName;sourceKind="FirmamentNative";
            }
            return null;
        }
        // Null when the part was built and its BRep became the region.
        IReadOnlyList<AnalysisDiagnostic>? Built(IReadOnlyList<AnalysisDiagnostic> refusal)
        {
            var bodies=PartFaceSelectors.Bodies(stripped);
            if(!bodies.Contains(bodyName)) return refusal;
            if(bodies.Count>1) return [Error("firmament-analysis-body-not-alone",$"'{bodyName}' is one of {bodies.Count} bodies in this part ({string.Join(", ",bodies)}). Analyse a part with one body.",sourcePath)];
            var build=FirmamentBuildAndExport.CompileSource(stripped,sourceDirectory);
            if(!build.IsSuccess) return [..refusal.Where(d=>d.Code!="firmament-analysis-body-unsupported"),Error("firmament-analysis-build-failed","The part does not build: "+string.Join("; ",build.Diagnostics.Select(d=>d.Message)),sourcePath)];
            var imported=Step242Importer.ImportBody(build.Value.StepText);
            if(!imported.IsSuccess||imported.Value is null) return [Error("firmament-analysis-build-failed","The built part could not be read back: "+string.Join("; ",imported.Diagnostics.Select(d=>d.Message)),sourcePath)];
            try
            {
                var built=new ImportedBrepAnalysisRegion(new RegionId(bodyName+":cir"),imported.Value,.001);
                if(!built.TryValidateOccupancySupport(out var evidence)) return [Error("firmament-analysis-containment-unsupported",$"The solver cannot tell inside from outside for this solid. {evidence}",sourcePath)];
                region=built;
            }
            catch(Exception exception) when(exception is NotSupportedException or InvalidOperationException or ArgumentException)
            {return [Error("firmament-analysis-solid-unsupported",$"This solid cannot be analysed: {exception.Message}",sourcePath)];}
            openings.Clear();builtBody=imported.Value;
            bodyId=bodyName;sourceKind="FirmamentNative";
            brepBodyId=imported.Value.Topology.Bodies.Single().Id.Value.ToString(CultureInfo.InvariantCulture);
            builtFaces=selector=>PartFaceSelectors.Resolve(bodyName,selector,build.Value,imported.Value);
            builtWalls=PartFaceSelectors.Available(bodyName,build.Value);
            return null;
        }
        var materialBlock=Nested(block,"material",out var materialName,out var materialStart);
        var materialReference=materialBlock is null?(Scalar(block,"material")??sheetMetalPart?.Material):null;
        if(materialBlock is null&&string.IsNullOrWhiteSpace(materialReference)){diagnostics.Add(Error("fea-missing-material","Analysis has no material declaration or catalog material reference.",sourcePath));return Done(null,diagnostics,started);}
        LinearElasticMaterialIr material;
        if(materialBlock is not null)
        {
            var young=Stress(Scalar(materialBlock,"youngsModulus"));var poisson=Number(Scalar(materialBlock,"poissonRatio"));var density=Density(Scalar(materialBlock,"density"));
            var materialProv=new AnalysisProvenance(sourcePath??"<memory>",open+materialStart,materialBlock.Length,"material "+materialName);
            material=new LinearElasticMaterialIr(materialName,young,poisson,density,bodyId,materialProv);
        }
        else
        {
            materialReference=materialReference!.Trim();
            var referenceOffset=(block.Declaration.Body?.Statements.OfType<FieldSyntax>().FirstOrDefault(f=>FirmamentSyntaxFields.SameField(f.Name.Text,"Material"))?.Value.Span.Start??block.Start)-1;var materialProv=new AnalysisProvenance(sourcePath??"<memory>",open+1+referenceOffset,materialReference.Length,"material: "+materialReference);
            var materialLookup=sheetMetalPart is null?materialReference:NativeSheetMetalMaterialReference(materialReference);
            if(CatalogMaterial(materialReference,materialLookup,bodyId,materialProv,materialResolver,diagnostics) is not { } catalog)return Done(null,diagnostics,started);
            material=catalog;
        }
        // A Region or Datum name stands for the selector it was given, so naming a face cannot change a result.
        (IReadOnlyList<string> Paths,string? Name,AnalysisDiagnostic? Diagnostic) NamedSelectors(string text,AnalysisProvenance provenance)
        {
            (IReadOnlyList<string>,string?,AnalysisDiagnostic?) Reject(string code,string message)=>([],null,new(code,AnalysisDiagnosticSeverity.Error,message,provenance));
            if(Regex.Match(text,@"^[Dd]atum\(\s*(?<name>[A-Za-z_]\w*)\s*\)$") is {Success:true} datum)
                return partRegions.Datums.TryGetValue(datum.Groups["name"].Value,out var target)?([bodyId+"."+target],text,null)
                    :Reject("fea-region-datum-unknown",$"'{text}' does not name a Pmi Datum of this part with one face or feature as its target.");
            var named=partRegions.Regions.Where(r=>r.Name==text).ToArray();
            if(named.Length>1)named=named.Where(r=>r.Body==bodyId).ToArray();
            if(named.Length>1)return Reject("fea-region-ambiguous",$"'{text}' is a Region of {string.Join(" and ",named.Select(r=>r.Owner))}. Give them different names.");
            if(named is [] && namedRegions.ContainsKey(bodyId+"."+text))return Reject("fea-region-unknown",$"'{text}' is a region of the imported body. Write {bodyId}.{text}.");
            if(named is not [var region])
                return Regex.IsMatch(text,@"^[A-Za-z_]\w*$")?Reject("fea-region-unknown",$"'{text}' is not a Region of this part"+(partRegions.Regions.Count==0?".":$". It declares {string.Join(", ",partRegions.Regions.Select(r=>r.Name))}."))
                    :([text],null,null);
            if(region.Body!=bodyId)return Reject("fea-region-body-mismatch",$"Region '{text}' names faces of '{region.Body}', but the Analysis body is '{bodyId}'.");
            return(region.Selectors,text,null);
        }
        // An entity number means whatever the next export gives it. A region with evidence notices; a number cannot.
        void Unnamed(string path,SemanticRegionBinding face,AnalysisProvenance provenance)
        {
            if(importedBody is null||face.ExactBrepFaceId is null||!Regex.IsMatch(path,@"\.face\(#?[0-9]+\)$")||!unnamed.Add(face.ExactBrepFaceId))return;
            var all=importedFaces??=ImportedFaceMeasurement.All(importedBody);
            if(all.FirstOrDefault(f=>f.Face.Value.ToString(CultureInfo.InvariantCulture)==face.ExactBrepFaceId) is not { StepEntity: not null,Area: not null } measured)return;
            diagnostics.Add(new("fea-region-unnamed",AnalysisDiagnosticSeverity.Warning,$"'{path}' is an entity number, which a new export can give to another face without a word. Name it where the STEP is declared: Recognize {bodyId} {{ {measured.Declaration("Name",all)} }} and use {bodyId}.Name.",provenance));
        }
        // One entry per face. A condition on several faces becomes one condition per face, so every solver and exporter sees
        // the single-face form it already knows. Two selectors for the same face count once.
        IReadOnlyList<(SemanticRegionBinding Region,string Id,string? Condition)> Faces(string condition,string text,AnalysisProvenance provenance)
        {
            var named=NamedSelectors(text,provenance);if(named.Diagnostic is not null){diagnostics.Add(named.Diagnostic);return[];}
            var faces=new List<SemanticRegionBinding>();
            foreach(var path in named.Paths)
            {
                if(builtFaces is not null)
                {
                    var found=path.StartsWith(bodyId+".",StringComparison.Ordinal)?builtFaces(path):[];
                    if(found.Count==0){diagnostics.Add(new("fea-boundary-region-unresolved",AnalysisDiagnosticSeverity.Error,$"'{path}' is not a face or feature of body '{bodyId}'.{builtWalls}",provenance));return[];}
                    foreach(var face in found.Select(f=>f.Value.ToString(CultureInfo.InvariantCulture)).Where(f=>faces.All(known=>known.ExactBrepFaceId!=f)))
                        faces.Add(new(bodyId,path,face,Provenance:provenance,SemanticStableId:$"analysis-region:FirmamentNative:{path}:{face}",ExactBindingKind:"BuiltBrepFace"){RegionName=named.Name});
                    continue;
                }
                var normalized=NormalizeSelector(path,provenance);
                if(normalized.Region is null){diagnostics.Add(normalized.Diagnostic!);return[];}
                if(namedRegions.ContainsKey(path))
                {
                    foreach(var face in (normalized.Region.RecognizedFaceIds??[normalized.Region.ExactBrepFaceId!]).Where(id=>faces.All(known=>known.ExactBrepFaceId!=id)))
                        faces.Add(normalized.Region with{Path=path,ExactBrepFaceId=face,RecognizedFaceIds=null,RegionName=path});
                    continue;
                }
                Unnamed(path,normalized.Region,provenance);
                if(faces.All(f=>(f.ExactBrepFaceId??f.Path)!=(normalized.Region.ExactBrepFaceId??normalized.Region.Path)))
                    faces.Add(named.Name is null?normalized.Region:normalized.Region with{RegionName=named.Name});
            }
            return faces.Count==1?[(faces[0],condition,null)]
                :faces.Select((f,i)=>(f,$"{condition}[{f.Path[(f.Path.IndexOf('.')+1)..]}{(faces.Count(o=>o.Path==f.Path)>1?"#"+(faces.Take(i).Count(o=>o.Path==f.Path)+1):"")}]",(string?)condition)).ToArray();
        }
        string? BearingProblem(IReadOnlyList<string> ids,Vector3D vector)
        {
            var all=importedFaces??=ImportedFaceMeasurement.All((importedBody??builtBody)!);
            var walls=ids.Select(id=>all.First(f=>f.Face.Value.ToString(CultureInfo.InvariantCulture)==id)).ToArray();
            if(walls.FirstOrDefault(w=>w.Kind!="Cylindrical") is { } other)return $"a Bearing presses on the wall of a round bore, and this includes a {other.Kind} face.";
            var first=walls[0];var axis=first.Axis!.Value;
            if(walls.Any(w=>double.Abs(w.Radius!.Value-first.Radius!.Value)>1e-3||w.Axis!.Value.Cross(axis).Length>1e-6||(w.Center!.Value-first.Center!.Value).Cross(axis).Length>1e-3))return "its faces are not one bore. Give each bore its own Bearing.";
            if(!(vector.Length>0)||double.Abs(vector.Dot(axis))>1e-6*vector.Length)return "a Bearing pushes across its bore, not along it. Use a nonzero vector at right angles to the axis, and a Force for the thrust.";
            return null;
        }
        // A Force is a total, so each face takes the share its exact area has of the whole. Traction and Pressure are per area already.
        IReadOnlyList<double>? AreaShares(IReadOnlyList<SemanticRegionBinding> faces)
        {
            if(faces.Count==1)return[1];
            var areas=faces.Select(f=>region is IPlanarBoundaryDomainCapability planar&&planar.TryResolvePlanarBoundary(f.Path,f.ExactBrepFaceId,out var domain)?domain.ExactArea
                :region is ICurvedBoundaryCapability curved&&curved.TryResolveCurvedBoundary(f.Path,f.ExactBrepFaceId,out var wall)?wall.Area:0).ToArray();
            return areas.All(area=>area>0)?areas.Select(area=>area/areas.Sum()).ToArray():null;
        }
        (SemanticRegionBinding? Region,AnalysisDiagnostic? Diagnostic) NormalizeSelector(string path,AnalysisProvenance provenance)
        {
            if(midsurfacePatchGraph is not null)
            {
                var prefix=bodyId+".";var relative=path.StartsWith(prefix,StringComparison.Ordinal)?path[prefix.Length..]:path;
                var split=relative.LastIndexOf('.');
                if(split>0&&midsurfacePatchGraph.Patches.Any(x=>x.Identity.Equals(relative[..split],StringComparison.Ordinal))&&TryPatchEdge(relative[(split+1)..],out _))
                    return(new(bodyId,path,Provenance:provenance,SemanticStableId:relative,CapabilityEvidence:["NativeSheetMetal","ExactPatchEdge"],ExactBindingKind:"MidsurfacePatchEdge"),null);
                return(null,new("thinwall-sheetmetal-boundary-unknown",AnalysisDiagnosticSeverity.Error,$"Native SheetMetal boundary '{path}' must identify an exact patch edge as '<Body>.<Patch>.r-min|r-max|s-min|s-max'.",provenance));
            }
            if(namedRegions.TryGetValue(path,out var semantic))
            {
                var span=new SemanticSourceSpan(provenance.Source,provenance.Start,provenance.Length);var normalized=AnalysisSemanticRegionNormalizer.Normalize(new(semantic,[new(path,span)],span));
                return normalized.Diagnostic is null?(normalized.Region,null):(null,new(normalized.Diagnostic.Code,AnalysisDiagnosticSeverity.Error,normalized.Diagnostic.Message,provenance));
            }
            return FirmamentAnalysisSemanticProducer.Normalize(path,bodyId,semanticFaceIds,provenance,sourceKind);
        }
        var constraints=ReadRestraints(block,open,sourcePath,Faces,diagnostics);
        if(vibration)
        {
            var settings=VibrationReader.Read(block,binding,sourcePath??"<memory>",diagnostics);
            if(material.DensityKilogramsPerCubicMeter is null or <=0)diagnostics.Add(Error("vibration-density-missing","A tone depends on the mass. Give the material a density, such as 2700kg/m3.",sourcePath));
            var place=new AnalysisProvenance(sourcePath??"<memory>",declaration.Span.Start,declaration.Span.Length,"body "+bodyId,ExactBrepFaceId:brepBodyId);
            var vibrationIr=new LinearElasticAnalysisIr(declaration.Name!.Text,AnalysisKind.Vibration,new(bodyId,sourceKind,region!,brepBodyId,resourceHash,place){Openings=openings},[material],constraints,[],
                new HashSet<AnalysisResultField>(),AdaptiveRefinement.StartingLattice(region!),analysisSpan,mode){Vibration=settings};
            diagnostics.AddRange(block.CompleteTree().Select(d=>new AnalysisDiagnostic(d.Code,AnalysisDiagnosticSeverity.Error,d.Message,
                new(sourcePath??"<memory>",d.SourceSpan?.Start??0,d.SourceSpan?.Length??0,d.Target??"analysis binding"))));
            // Everything the static checks say of a material and a restraint holds here too. That there is no load, and nothing holding the part, does not.
            diagnostics.AddRange(AnalysisIrValidator.Validate(vibrationIr).Where(d=>d.Code is not ("fea-rigid-body-mode" or "fea-missing-load" or "fea-empty-loads")));
            return Done(vibrationIr,diagnostics,started);
        }
        var loads=new List<BoundaryLoadIr>();
        foreach(var nested in NestedAll(block,"Bearing"))
        {
            var path=Scalar(nested.Body,"region")??"";
            var prov=new AnalysisProvenance(sourcePath??"<memory>",nested.Start,nested.Length,"Bearing "+nested.Name);
            var vector=Vector(Scalar(nested.Body,"vector"),true);
            var named=NamedSelectors(path,prov);if(named.Diagnostic is not null){diagnostics.Add(named.Diagnostic);continue;}
            // A plate's own openings have a load of their own. Elsewhere the wall is faces of the solid.
            if(region is ICurvedBoundaryCapability && !named.Paths.Any(p=>openings.Any(o=>p==bodyId+"."+o.Name)))
            {
                var walls=Faces(nested.Name,path,prov);if(walls.Count==0)continue;
                if(BearingProblem(walls.Select(w=>w.Region.ExactBrepFaceId!).ToArray(),vector) is { } problem){diagnostics.Add(new("fea-bearing-invalid",AnalysisDiagnosticSeverity.Error,$"'{nested.Name}': {problem}",prov));continue;}
                loads.Add(new(nested.Name,BoundaryLoadKind.Bearing,walls[0].Region with{RecognizedFaceIds=walls.Select(w=>w.Region.ExactBrepFaceId!).ToArray(),ExactBindingKind=CylinderWall},vector,0,prov,LoadDistributionPolicy.CosineBearing));
                continue;
            }
            if(named.Paths is not [var bore]){diagnostics.Add(new("fea-region-multiple-faces",AnalysisDiagnosticSeverity.Error,$"Region '{path}' has {named.Paths.Count} faces. A Bearing presses on the wall of one shaft; give each its own.",prov));continue;}
            loads.Add(new(nested.Name,BoundaryLoadKind.Bearing,new(bodyId,bore,Provenance:prov,SemanticStableId:bore,ExactBindingKind:"ShaftWall"){RegionName=named.Name},
                vector,0,prov,LoadDistributionPolicy.CosineBearing));
        }
        loads.AddRange(ReadLoads(block,open,sourcePath,Faces,AreaShares,diagnostics));
        var bodyForces=new List<BodyForceIr>();
        foreach(var nested in NestedAll(block,"BodyForce"))
        {
            var prov=new AnalysisProvenance(sourcePath??"<memory>",open+nested.Start,nested.Length,"BodyForce "+nested.Name);
            bodyForces.Add(new(nested.Name,Acceleration(Scalar(nested.Body,"acceleration")),prov));
        }
        var latticeExpression=block.Take("Lattice");var latticeValues=Numbers(latticeExpression);
        if(latticeExpression is not null && latticeValues.Length!=3 ||latticeValues.Any(value=>!double.IsInteger(value)||value<1||value>int.MaxValue)){diagnostics.Add(Error("fea-invalid-lattice-dimensions","Lattice must contain exactly three positive integer dimensions.",sourcePath));return Done(null,diagnostics,started);}
        var lattice=latticeValues.Length==3?new LatticeSpec(region.Bounds,(int)latticeValues[0],(int)latticeValues[1],(int)latticeValues[2]):mode==AnalysisMode.ProductionSolid?AdaptiveRefinement.StartingLattice(region):new LatticeSpec(region.Bounds,12,6,2);
        LayeredPlateSettings? layered=null;
        if(mode==AnalysisMode.LayeredPlate)
        {
            if(latticeExpression!=null)
                diagnostics.Add(Error("layered-grid-conflict","Use MasterGrid: [along, across] for LayeredPlate and remove Lattice.",sourcePath));
            var grid=block.Take("MasterGrid");
            double[] values=grid==null?[40,16]:Numbers(grid);
            if(values.Length!=2 || values.Any(v=>!double.IsInteger(v)||v<1||v>int.MaxValue))
                return Done(null,[Error("layered-grid-invalid","MasterGrid needs two positive integer sizes along and across the span.",sourcePath)],started);
            var thickness=Scalar(block,"thickness");
            var h=thickness==null?region.Bounds.Max.Z-region.Bounds.Min.Z:Length(thickness);
            layered=new(h,(int)values[0],(int)values[1],OptionalInteger(Scalar(block,"order"),5),
                OptionalInteger(Scalar(block,"maxSubdivisionDepth"),3));
            lattice=new LatticeSpec(region.Bounds,layered.Along,layered.Across,1);
        }
        ExperimentalShellSettings? shellSettings=null;
        if(mode==AnalysisMode.ExperimentalShell)
        {
            var thicknessText=Scalar(block,"thickness");
            if(string.IsNullOrWhiteSpace(thicknessText)&&sheetMetalPart is null){diagnostics.Add(Error("thinwall-thickness-missing","ExperimentalShell requires an explicit Thickness for synthetic/native Box geometry in X0.",sourcePath));return Done(null,diagnostics,started);}
            var masterValues=Numbers(block.Take("MasterGrid"));
            if(masterValues.Length!=2||masterValues.Any(value=>!double.IsInteger(value)||value<1||value>int.MaxValue)){diagnostics.Add(Error("thinwall-master-grid-invalid","ExperimentalShell MasterGrid must contain exactly two positive integer dimensions.",sourcePath));return Done(null,diagnostics,started);}
            var orderText=Scalar(block,"order");var order=OptionalInteger(orderText,3);
            var alphaText=Scalar(block,"alphaFictitious");var alpha=string.IsNullOrWhiteSpace(alphaText)?1e-12:ScalarNumber(alphaText);
            var depthText=Scalar(block,"maxSubdivisionDepth");var depth=OptionalInteger(depthText,4);
            var quadratureText=Scalar(block,"quadratureOrder");int? quadrature=string.IsNullOrWhiteSpace(quadratureText)?null:OptionalInteger(quadratureText,int.MinValue);
            var mapText=Scalar(block,"geometryMap")??nameof(ThinWallGeometryMapKind.Flat);
            if((!Enum.TryParse<ThinWallGeometryMapKind>(mapText,true,out var map)||!Enum.IsDefined(map))){diagnostics.Add(Error("thinwall-geometry-unsupported",$"ExperimentalShell geometry map '{mapText}' is unsupported.",sourcePath));return Done(null,diagnostics,started);}
            var radiusText=Scalar(block,"cylinderRadius");var angleText=Scalar(block,"cylinderAngle");
            var resolvedThickness=sheetMetalPart is null?Length(thicknessText):sheetMetalPart.Thickness*.001;
            shellSettings=new ExperimentalShellSettings(resolvedThickness,order,(int)masterValues[0],(int)masterValues[1],alpha,depth,quadrature,map,
                string.IsNullOrWhiteSpace(radiusText)?null:Length(radiusText),string.IsNullOrWhiteSpace(angleText)?null:Angle(angleText));
            lattice=new LatticeSpec(region.Bounds,shellSettings.MasterCellsR,shellSettings.MasterCellsS,1);
            var sourceThickness=sheetMetalPart is null?region.Bounds.Max.Z-region.Bounds.Min.Z:sheetMetalPart.Thickness*.001;
            if(double.IsFinite(shellSettings.ThicknessMeters)&&double.Abs(sourceThickness-shellSettings.ThicknessMeters)>double.Max(1e-12,sourceThickness*1e-9))
                diagnostics.Add(Error("thinwall-thickness-source-mismatch",$"ExperimentalShell Thickness ({shellSettings.ThicknessMeters:R} m) must match the native/synthetic body's semantic thickness ({sourceThickness:R} m) in X0.",sourcePath));
            if(sheetMetalPart is not null&&!string.IsNullOrWhiteSpace(thicknessText)&&double.Abs(Length(thicknessText)-sourceThickness)>double.Max(1e-12,sourceThickness*1e-9))
                diagnostics.Add(Error("thinwall-thickness-source-mismatch",$"Analysis Thickness must not override native SheetMetal thickness {sourceThickness:R} m.",sourcePath));
        }
        var requested=new HashSet<AnalysisResultField>();foreach(var item in (Scalar(block,"results")??"Displacement,Strain,Stress,ReactionForce").Trim('[',']').Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){if(Enum.TryParse<AnalysisResultField>(item,true,out var field)&&Enum.IsDefined(field))requested.Add(field);else diagnostics.Add(Error("fea-invalid-result-request",$"Analysis result '{item}' is unsupported.",sourcePath));}
        if(requested.Count==0){diagnostics.Add(Error("fea-invalid-result-request","Analysis must request at least one supported result field.",sourcePath));return Done(null,diagnostics,started);}
        var bodyProv=new AnalysisProvenance(sourcePath??"<memory>",declaration.Span.Start,declaration.Span.Length,"body "+bodyId,ExactBrepFaceId:brepBodyId);var ir=new LinearElasticAnalysisIr(declaration.Name!.Text,AnalysisKind.LinearStaticElasticity,new(bodyId,sourceKind,region,brepBodyId,resourceHash,bodyProv){Openings=openings},[material],constraints,loads,requested,lattice,analysisSpan,mode,shellSettings,midsurfacePatchGraph,bodyForces,layered);
        diagnostics.AddRange(block.CompleteTree().Select(d=>new AnalysisDiagnostic(d.Code,AnalysisDiagnosticSeverity.Error,d.Message,
            new(sourcePath??"<memory>",d.SourceSpan?.Start??0,d.SourceSpan?.Length??0,d.Target??"analysis binding"))));
        diagnostics.AddRange(AnalysisIrValidator.Validate(ir));return Done(ir,diagnostics,started);
    }

    /// <summary>A Bearing on faces of a solid, rather than on a plate's own opening.</summary>
    internal const string CylinderWall="CylinderWall";
    internal delegate IReadOnlyList<(SemanticRegionBinding Region,string Id,string? Condition)> FaceReader(string condition,string text,AnalysisProvenance provenance);
    // Shared by a part's Analysis and an assembly's: they differ only in what a region name leads to.
    internal static List<DisplacementConstraintIr> ReadRestraints(Scope block,int open,string? sourcePath,FaceReader Faces,List<AnalysisDiagnostic> diagnostics)
    {
        var constraints=new List<DisplacementConstraintIr>();
        foreach(var nested in NestedAll(block,"Fixed"))
        {
            var path=Scalar(nested.Body,"region")??"";var componentText=Scalar(nested.Body,"components");var components=Components(componentText,diagnostics,sourcePath);
            if(componentText is null)components=[DisplacementComponent.X,DisplacementComponent.Y,DisplacementComponent.Z];
            else if(components.Count==0)diagnostics.Add(Error("fea-displacement-component-empty","Fixed components must name at least one of X, Y or Z; omit the field for all three.",sourcePath));var prov=new AnalysisProvenance(sourcePath??"<memory>",open+nested.Start,nested.Length,"fixed "+nested.Name);
            foreach(var face in Faces(nested.Name,path,prov))constraints.Add(new(face.Id,face.Region,components,new(0,0,0),prov){Condition=face.Condition});
        }
        foreach(var nested in NestedAll(block,"Foundation"))
        {
            var path=Scalar(nested.Body,"region")??"";
            var pressure=Stress(Scalar(nested.Body,"pressure"));
            var compression=Length(Scalar(nested.Body,"compression"));
            var prov=new AnalysisProvenance(sourcePath??"<memory>",nested.Start,nested.Length,"Foundation "+nested.Name);
            foreach(var face in Faces(nested.Name,path,prov))constraints.Add(new(face.Id,face.Region,Enum.GetValues<DisplacementComponent>().ToHashSet(),Vector3D.Zero,prov)
                { FoundationPascalPerMeter=pressure>0 && compression>0?pressure/compression:double.NaN, Condition=face.Condition });
        }
        return constraints;
    }

    internal static List<BoundaryLoadIr> ReadLoads(Scope block,int open,string? sourcePath,FaceReader Faces,Func<IReadOnlyList<SemanticRegionBinding>,IReadOnlyList<double>?> AreaShares,List<AnalysisDiagnostic> diagnostics)
    {
        var loads=new List<BoundaryLoadIr>();
        foreach(var nested in NestedAll(block,"Moment"))
        {
            var prov=new AnalysisProvenance(sourcePath??"<memory>",open+nested.Start,nested.Length,"Moment "+nested.Name);
            var faces=Faces(nested.Name,Scalar(nested.Body,"region")??"",prov);var couple=Couple(Scalar(nested.Body,"vector"));
            if(faces.Count>1)diagnostics.Add(new("fea-region-multiple-faces",AnalysisDiagnosticSeverity.Error,$"'{nested.Name}' names {faces.Count} faces. A Moment turns one face about its own centre.",prov));
            else if(faces.Count==1)loads.Add(new(faces[0].Id,BoundaryLoadKind.Moment,faces[0].Region,couple,0,prov,LoadDistributionPolicy.LinearCouple));
        }
        foreach(var keyword in new[]{("Traction",BoundaryLoadKind.Traction),("Force",BoundaryLoadKind.ResultantForce),("Pressure",BoundaryLoadKind.Pressure)})foreach(var nested in NestedAll(block,keyword.Item1))
        {
            var path=Scalar(nested.Body,"region")??"";var prov=new AnalysisProvenance(sourcePath??"<memory>",open+nested.Start,nested.Length,keyword.Item1+" "+nested.Name);var vector=keyword.Item2==BoundaryLoadKind.Pressure?Vector3D.Zero:Vector(Scalar(nested.Body,"vector"),keyword.Item2==BoundaryLoadKind.ResultantForce);var pressure=keyword.Item2==BoundaryLoadKind.Pressure?Stress(Scalar(nested.Body,"value")):0;
            var faces=Faces(nested.Name,path,prov);if(faces.Count==0)continue;
            var shares=keyword.Item2==BoundaryLoadKind.ResultantForce?AreaShares(faces.Select(f=>f.Region).ToArray()):Enumerable.Repeat(1d,faces.Count).ToArray();
            if(shares is null){diagnostics.Add(new("fea-boundary-region-unresolved",AnalysisDiagnosticSeverity.Error,$"Force '{nested.Name}' is split by area, and Region '{path}' has a face whose area is not available.",prov));continue;}
            var distribution=keyword.Item2 switch{BoundaryLoadKind.ResultantForce=>LoadDistributionPolicy.TotalResultantOverSelectedArea,BoundaryLoadKind.Traction=>LoadDistributionPolicy.TractionPerUnitArea,_=>LoadDistributionPolicy.PressureNormalToSurface};
            for(var i=0;i<faces.Count;i++)
                loads.Add(new(faces[i].Id,keyword.Item2,faces[i].Region,shares[i]==1?vector:vector*shares[i],pressure,prov,distribution){Condition=faces[i].Condition});
        }
        return loads;
    }

    internal static double LengthMeters(string text)=>Length(text.Trim());
    internal static LinearElasticMaterialIr AuthoredMaterial(string name,string? young,string? poisson,string? density,AnalysisProvenance at)=>new(name,Stress(young),Number(poisson),Density(density),name,at);

    /// <summary>The solver's material for a catalog reference, or a diagnostic that says why there is none.</summary>
    internal static LinearElasticMaterialIr? CatalogMaterial(string reference,string lookup,string bodyId,AnalysisProvenance materialProv,IMaterialResolver? materialResolver,List<AnalysisDiagnostic> diagnostics)
    {
        var resolution=(materialResolver??new MaterialResolver()).Resolve(lookup);
        if(!resolution.IsSuccess)
        {
            var code=resolution.Error switch{MaterialResolutionError.UnknownMaterial=>"firmament-material-unknown",MaterialResolutionError.AmbiguousMaterial=>"firmament-material-ambiguous",MaterialResolutionError.MissingRequiredStructuralProperty=>"fea-material-missing-structural-properties",_=>"firmament-material-invalid"};
            diagnostics.Add(new(code,AnalysisDiagnosticSeverity.Error,resolution.Message??$"Material '{reference}' could not be resolved.",materialProv));return null;
        }
        var resolved=resolution.Material!;var structural=resolved.Structural;
        if(structural is null){diagnostics.Add(new("fea-material-missing-structural-properties",AnalysisDiagnosticSeverity.Error,$"Material '{reference}' does not provide density, Young's modulus, Poisson ratio, yield strength, and ultimate tensile strength for its reference condition.",materialProv));return null;}
        return new LinearElasticMaterialIr(resolved.Identity.DisplayName,structural.YoungsModulus.SiValue,structural.PoissonsRatio.SiValue,structural.Density.SiValue,bodyId,materialProv,$"{resolved.Identity.CatalogId}:{resolved.Identity.StableId}",resolved.ConstitutiveClass,structural.YieldStrength.SiValue,resolved);
    }

    private sealed record NestedBlock(string Name,Scope Body,int Start,int Length);
    // Explicit compatibility production. It never retries a failed V2 document by scanning text.
    private static bool Face(ExpressionSyntax? expression,string axis) => expression is CallSyntax call
        && FirmamentSyntaxValues.Reference(call.Target)=="face" && call.Arguments.Count==1
        && call.Arguments[0].Name is null && FirmamentSyntaxValues.Reference(call.Arguments[0].Value)==axis;
    private static bool AdmitResourceDocument(FirmamentDomainBinding binding,string source,string? path,DeclarationSyntax analysis,List<AnalysisDiagnostic> diagnostics)
    {
        var document=new DeclarationSyntax(new(new("document",binding.Document.Span),[],binding.Document.Span),null,[],[],null,null,[],null,new(binding.Document.Statements,binding.Document.Span),false,binding.Document.Span);
        var root=new Scope(document,source,path??"<memory>",binding.Nominal,binding.OriginalSpan);
        var models=root.Children("Model").Concat(root.Children("model")).ToArray();
        if(models.Length>1){diagnostics.Add(Error("firmament-analysis-resource-owner-invalid","Use one Model for an imported-resource analysis.",path));return false;}
        foreach(var scope in new[]{root}.Concat(models))
        {
            scope.Take("Units");
            foreach(var item in scope.Declaration.Body?.Statements??[])
                if(ReferenceEquals(item,analysis) || item is DeclarationSyntax data && binding.OwnsData(data))scope.Consume(item);
        }
        diagnostics.AddRange(root.CompleteTree().Select(d=>new AnalysisDiagnostic(d.Code,AnalysisDiagnosticSeverity.Error,d.Message,new(path??"<memory>",d.SourceSpan?.Start??0,d.SourceSpan?.Length??0,"analysis resource document"))));
        return diagnostics.All(d=>d.Severity!=AnalysisDiagnosticSeverity.Error);
    }

    private static bool AdmitLegacyGeometry(DocumentSyntax document,string source,string? path,string body,DeclarationSyntax analysis,List<AnalysisDiagnostic> diagnostics)
    {
        var models=document.Statements.OfType<DeclarationSyntax>().Where(d=>d.Type.Name.Text is "model" or "Model").ToArray();
        if(models.Length!=1 || document.Statements.Count!=1){diagnostics.Add(Error("firmament-analysis-legacy-document-unsupported","Legacy analysis requires one model containing one Box and its bounded through cut.",path));return false;}
        var root=new Scope(models[0],source,path??"<memory>");root.Take("Units");root.Consume(analysis);
        var solids=root.Children("solid");
        if(solids.Count!=1 || solids[0].Name!=body || FirmamentSyntaxValues.Reference(solids[0].Declaration.Annotation)!="Box")
            diagnostics.Add(Error("firmament-analysis-legacy-body-unsupported","Legacy analysis admits exactly one solid body: Box.",path));
        foreach(var solid in solids){solid.AdmitAnnotation();solid.Take("Size");}
        foreach(var modify in root.Children("modify"))
        {
            if(modify.Name!=body)modify.Invalid("target","Modify must target the analysis body.");
            var regions=modify.Children("region");if(regions.Count!=1)modify.Invalid("region","Exactly one face-local through cut is supported.");
            foreach(var region in regions)
            {
                if(region.Declaration.Clauses.Count!=1 || region.Declaration.Clauses[0].Kind!=ClauseKind.On || !Face(region.Declaration.Clauses[0].Value,"+Z"))
                    region.Invalid("on","Legacy analysis region must be on face(+Z).");
                region.AdmitPlacement();
                var cuts=region.Children("cut");if(cuts.Count!=1 || cuts[0].Name!="Cylinder")region.Invalid("cut");
                foreach(var cut in cuts){cut.Take("Radius");if(!Face(cut.Take("Through"),"-Z"))cut.Invalid("Through");}
            }
        }
        diagnostics.AddRange(root.CompleteTree().Select(d=>new AnalysisDiagnostic(d.Code,AnalysisDiagnosticSeverity.Error,d.Message,new(path??"<memory>",d.SourceSpan?.Start??0,d.SourceSpan?.Length??0,"legacy analysis geometry"))));
        return diagnostics.All(d=>d.Severity!=AnalysisDiagnosticSeverity.Error);
    }

    private static IEnumerable<NestedBlock> NestedAll(Scope scope,string keyword)=>scope.Children(keyword,legacyCase:true).Select(s=>new NestedBlock(s.Name,s,s.Start,s.Length));
    private static Scope? Nested(Scope scope,string keyword,out string name,out int start)
    {
        var matches=scope.Children(keyword,legacyCase:true);name=matches.FirstOrDefault()?.Name??"";start=matches.FirstOrDefault()?.Start??0;
        if(matches.Count>1)scope.Invalid(keyword,"Only one nested declaration of this kind is admitted.");
        return matches.Count==1?matches[0]:null;
    }
    private static string? Scalar(Scope scope,string name)=>scope.Raw(name);
    private static double? UnitScale(string unit)=>unit.ToLowerInvariant() switch{"m"=>1,"cm"=>.01,"mm"=>.001,_=>null};
    private static double Number(string? text)=>double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var value)?value:double.NaN;
    private static double ScalarNumber(string? text)=>double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var value)?value:double.NaN;
    private static int OptionalInteger(string? text,int defaultValue){if(string.IsNullOrWhiteSpace(text))return defaultValue;var value=ScalarNumber(text);return double.IsInteger(value)&&value>=int.MinValue&&value<=int.MaxValue?(int)value:int.MinValue;}
    private static double Length(string? text){if(text is null)return double.NaN;var m=Regex.Match(text,@"^(?<v>[-+0-9.eE]+)\s*(?<u>mm|cm|m)$",RegexOptions.IgnoreCase);if(!m.Success)return double.NaN;return Number(m.Groups["v"].Value)*(UnitScale(m.Groups["u"].Value)??double.NaN);}
    private static double Angle(string? text){if(text is null)return double.NaN;var m=Regex.Match(text,@"^(?<v>[-+0-9.eE]+)\s*(?<u>deg|rad)$",RegexOptions.IgnoreCase);if(!m.Success)return double.NaN;var value=Number(m.Groups["v"].Value);return m.Groups["u"].Value.Equals("deg",StringComparison.OrdinalIgnoreCase)?value*double.Pi/180:value;}
    private static double Stress(string? text){if(text is null)return double.NaN;var m=Regex.Match(text,@"^(?<v>[-+0-9.eE]+)\s*(?<u>GPa|MPa|kPa|Pa)$",RegexOptions.IgnoreCase);if(!m.Success)return double.NaN;var v=Number(m.Groups["v"].Value);return v*(m.Groups["u"].Value.ToLowerInvariant() switch{"gpa"=>1e9,"mpa"=>1e6,"kpa"=>1e3,_=>1});}
    private static double? Density(string? text){if(string.IsNullOrWhiteSpace(text))return null;var m=Regex.Match(text,@"^(?<v>[-+0-9.eE]+)\s*kg/m3$",RegexOptions.IgnoreCase);return m.Success?Number(m.Groups["v"].Value):double.NaN;}
    private static double[] Numbers(ExpressionSyntax? value)
    {
        if(value is null)return [];
        return FirmamentSyntaxValues.Vector(value,"",out var values)&&values.All(double.IsFinite)?values:[double.NaN];
    }
    private static Vector3D Vector(string? text,bool force){var parts=(text??"").Trim('[',']').Split(',',StringSplitOptions.TrimEntries);if(parts.Length!=3)return new(double.NaN,double.NaN,double.NaN);double Parse(string p){var m=Regex.Match(p,@"^(?<v>[-+0-9.eE]+)\s*(?<u>N|Pa)$",RegexOptions.IgnoreCase);return m.Success&&((force&&m.Groups["u"].Value.Equals("N",StringComparison.OrdinalIgnoreCase))||(!force&&m.Groups["u"].Value.Equals("Pa",StringComparison.OrdinalIgnoreCase)))?Number(m.Groups["v"].Value):double.NaN;}return new(Parse(parts[0]),Parse(parts[1]),Parse(parts[2]));}
    private static Vector3D Couple(string? text)
    {
        var parts=(text??"").Trim('[',']').Split(',',StringSplitOptions.TrimEntries).Select(part=>
        {
            var m=Regex.Match(part,@"^(?<v>[-+0-9.eE]+)\s*N(?:\*|·)?\s*(?<u>mm|m)$",RegexOptions.CultureInvariant);
            return m.Success?Number(m.Groups["v"].Value)*(m.Groups["u"].Value=="mm"?.001:1):double.NaN;
        }).ToArray();
        return parts.Length==3?new(parts[0],parts[1],parts[2]):new(double.NaN,double.NaN,double.NaN);
    }
    private static Vector3D Acceleration(string? text){var parts=(text??"").Trim('[',']').Split(',',StringSplitOptions.TrimEntries);if(parts.Length!=3)return new(double.NaN,double.NaN,double.NaN);double Parse(string p){var m=Regex.Match(p,@"^(?<v>[-+0-9.eE]+)\s*m/s(?:\^?2|²)$",RegexOptions.IgnoreCase);return m.Success?Number(m.Groups["v"].Value):double.NaN;}return new(Parse(parts[0]),Parse(parts[1]),Parse(parts[2]));}
    private static HashSet<DisplacementComponent> Components(string? text,List<AnalysisDiagnostic> diagnostics,string? source)
    {
        var result=new HashSet<DisplacementComponent>();
        foreach(var item in (text??"").Trim('[',']').Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
            if(Enum.TryParse<DisplacementComponent>(item,true,out var value)&&Enum.IsDefined(value))result.Add(value);
            else diagnostics.Add(Error("fea-displacement-component-unsupported",$"Unknown displacement component '{item}'; use X, Y or Z.",source));
        return result;
    }
    private static bool TryPatchEdge(string token,out MidsurfacePatchEdge edge)=>Enum.TryParse(token.Replace("-minimum","Minimum",StringComparison.OrdinalIgnoreCase).Replace("-maximum","Maximum",StringComparison.OrdinalIgnoreCase).Replace("-min","Minimum",StringComparison.OrdinalIgnoreCase).Replace("-max","Maximum",StringComparison.OrdinalIgnoreCase),true,out edge);
    private static string NativeSheetMetalMaterialReference(string reference)
    {
        if(reference.Contains("5052",StringComparison.OrdinalIgnoreCase)&&reference.Contains("H32",StringComparison.OrdinalIgnoreCase)&&(reference.Contains("Aluminum",StringComparison.OrdinalIgnoreCase)||reference.Contains("Aluminium",StringComparison.OrdinalIgnoreCase)))return "Standard.Materials.Aluminum.5052_H32";
        return reference;
    }
    private static FirmamentAnalysisCompilation Done(LinearElasticAnalysisIr? ir,IReadOnlyList<AnalysisDiagnostic> d,long started)=>new(ir,d,System.Diagnostics.Stopwatch.GetElapsedTime(started));
    private static AnalysisDiagnostic Error(string code,string message,string? source)=>new(code,AnalysisDiagnosticSeverity.Error,message,new(source??"<memory>",0,0,code));
}
