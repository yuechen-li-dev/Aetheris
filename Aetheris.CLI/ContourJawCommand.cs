using System.Security.Cryptography;
using System.Text.Json;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI;

internal static class ContourJawCommand
{
    internal const string Usage="aetheris cnc-jaws part.step --shop shop.firmament --profile Production --output <new-folder> [--stop-diameter mm] [--mount ReviewMount [--turn billet|preform] [--post linuxcnc | --replay-nc file | --reuse-from prior-folder original.step]] [--json]";

    internal static int Run(string[] args,TextWriter stdout,TextWriter stderr)
    {
        bool json=args.Contains("--json");
        if(args is ["--help"] or ["-h"]){stdout.WriteLine(Usage);return 0;}
        var options=args.Where(s=>s!="--json").ToArray();
        string? mount=null,replay=null,turn=null;
        string? prior=null,original=null;
        if(options is [..,"--reuse-from",var package,var originalPath])
        {
            prior=package;
            original=originalPath;
            options=options[..^3];
        }
        bool post=false;
        if(options is [..,"--post","linuxcnc"]) { post=true; options=options[..^2]; }
        else if(options is [..,"--replay-nc",var nc]) { replay=nc; options=options[..^2]; }
        if(options is [..,"--turn","billet" or "preform"]) { turn=options[^1]; options=options[..^2]; }
        if(options is [..,"--mount",var instance]) { mount=instance; options=options[..^2]; }
        else if(post || replay!=null || turn!=null) {stderr.WriteLine(Usage);return 2;}
        if(prior!=null && (turn==null || post || replay!=null))
        {stderr.WriteLine("Use --reuse-from with --mount and --turn for review only.");return 2;}
        double? stopDiameter=null;
        if(options is [..,"--stop-diameter",var value] &&
            double.TryParse(value,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var mm) &&
            double.IsFinite(mm) && mm>0)
        {
            stopDiameter=mm;
            options=options[..^2];
        }
        if(options is not [var path,"--shop",var shop,"--profile",var profile,"--output",var folder])
        {stderr.WriteLine(Usage);return 2;}
        try
        {
            var output=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if(Directory.Exists(output)||File.Exists(output))throw new InvalidDataException("Choose a new output folder to preserve prior jaw revisions.");
            var text=File.ReadAllText(path);
            var input=Step242Importer.ImportBody(text);
            if(!input.IsSuccess)throw new StepAnalysisImportException(path,input.Diagnostics);
            var library=File.ReadAllText(shop);
            var pair=Plan(input.Value,path,library,profile,stopDiameter,out var grip,out var limits);
            var files=new Dictionary<string,string>();
            foreach(var jaw in new[]{pair.Fixed,pair.Moving})
            {
                var model=FirmamentBuildAndExport.CompileSource(jaw.Source);
                if(!model.IsSuccess)throw new InvalidDataException(jaw.Name+" · "+string.Join(" | ",model.Diagnostics.Select(d=>d.Message)));
                files.Add(jaw.Name+".firmament",jaw.Source);
                files.Add(jaw.Name+".step",model.Value.StepText);
                var dir=jaw.Name+"-cam/";
                files.Add(dir+"shop.firmament",library);
                files.Add(dir+"review.firmament",ContourJaws.MachiningJob(library,profile,jaw.Name));
            }
            if(pair.Stop is { } stop)
            {
                var tip=FirmamentBuildAndExport.CompileSource(stop.Source);
                if(!tip.IsSuccess)throw new InvalidDataException(string.Join(" | ",tip.Diagnostics.Select(d=>d.Message)));
                files.Add("LocatorTip.firmament",stop.Source);
                files.Add("LocatorTip.step",tip.Value.StepText);
            }
            FixtureReuse? reuse=null;
            string[] outstanding=[];
            if(mount!=null)
            {
                var mounted=MountedPackage.Add(files,pair,library,mount,Hash(text),post,
                    turn!=null && replay!=null?Path.Combine(replay,"mounted","program.ngc"):replay,prior!=null);
                if(turn!=null)
                {
                    var plan=new ContourTurn(mounted,grip,limits.Bottom,limits.Top,limits.Low,limits.High,library,turn=="preform");
                    outstanding=plan.Outstanding;
                    MountedPackage.Transfer(files,plan,Hash(text),post,replay);
                    if(prior!=null)
                    {
                        string before=File.ReadAllText(original!);
                        var previous=ReadPrevious(prior,original!,before,library,profile,stopDiameter,mount);
                        reuse=FixtureReuse.Review(previous,mounted,plan);
                        static string Key(string data)=>Hash(data.Replace("\r\n","\n").Replace('\r','\n'));
                        var receipt=new {schema="aetheris.fixture-reuse.v1",originalStepSha256=Key(before),
                            stepSha256=Key(text),shopSha256=Hash(library),profile,mount,review=reuse};
                        files.Add("reuse.json",JsonSerializer.Serialize(receipt,CliRunner.JsonOptions));
                        if(!json)stdout.WriteLine(reuse.Decision+" · "+reuse.Reason);
                    }
                    if(!json)
                    {
                        stdout.WriteLine($"OP10 → X180 → OP20 · {plan.Verification.Transfer!.RemainingVolume:0.###} mm³ transferred · see turn/SETUP.md");
                        foreach(var pending in plan.Outstanding)stdout.WriteLine("Outstanding · "+pending);
                    }
                }
            }
            var location=pair.JawsAloneConstrainXYTheta ? "Jaws constrain planar motion." :
                pair.Stop!=null && mount!=null ? "Install the bolted stop rail after removing the preload spacer." :
                pair.Stop!=null ? "Planar location requires the separate stop. Provide and verify its mount." :
                "Underconstrained in plane. Provide a locator or regenerate with --stop-diameter in mm.";
            var report=new {part=Path.GetFileName(path),stepTextSha256=Hash(text),mount,post,turn,outstanding,reuse,shopTextSha256=Hash(library),pair,
                location,scope="Nominal geometry only. Check physical clamping, stock, tolerances and machine clearance independently."};
            files.Add("fit.svg",ContourJawDrawing.Render(grip,pair));
            files.Add("jaws.json",JsonSerializer.Serialize(report,CliRunner.JsonOptions));
            string stage=output+"."+Guid.NewGuid().ToString("N")+".tmp";
            Directory.CreateDirectory(stage);
            try
            {
                foreach(var (file,data) in files)
                {
                    var destination=Path.Combine(stage,file);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.WriteAllText(destination,data);
                }
                CncPackage.PublishDirectory(stage,output);
            }
            finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
            if(json)stdout.WriteLine(JsonSerializer.Serialize(new {command="cnc-jaws",success=true,output,report},CliRunner.JsonOptions));
            else
            {
                stdout.WriteLine($"{profile} · opening {pair.Opening:0.###} mm · nominal contacts {pair.Fixed.ContactArea:0.##} / {pair.Moving.ContactArea:0.##} mm² · {pair.CirChecks} CIR checks");
                if(mount!=null)
                {
                    string status=post?"posted and replayed":replay!=null?"replay checked":"plan checked";
                    stdout.WriteLine($"Mounted · {mount} · {status} · software review only · see mounted/SETUP.md");
                }
                stdout.WriteLine($"{location}\n{report.scope}\n{output}");
            }
            return 0;
        }
        catch(Exception e) when(e is IOException or InvalidOperationException or ArgumentException or InvalidDataException or UnauthorizedAccessException or FormatException or JsonException or KeyNotFoundException)
        {
            if(json)stdout.WriteLine(JsonSerializer.Serialize(new {command="cnc-jaws",success=false,message=e.Message},CliRunner.JsonOptions));
            else stderr.WriteLine(e.Message);
            return 1;
        }
    }

    // Rebuild from the original part. Never compile source supplied in a saved report.
    static MountedJawPlan ReadPrevious(string prior,string path,string text,string library,string profile,double? stop,string mount)
    {
        string Read(string name)=>File.ReadAllText(Path.Combine(prior,"mounted",name));
        using var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(prior,"jaws.json")));
        var report=manifest.RootElement;
        if(report.GetProperty("mount").GetString()!=mount || report.GetProperty("pair").GetProperty("shop").GetString()!=profile ||
           report.GetProperty("shopTextSha256").GetString()!=Hash(library) || report.GetProperty("stepTextSha256").GetString()!=Hash(text))
            throw new InvalidDataException("Check the original STEP, shop, profile and mount against jaws.json.");
        using var job=JsonDocument.Parse(Read("job.json"));
        var root=job.RootElement;
        if(root.GetProperty("stepTextSha256").GetString()!=Hash(text) || Read("shop.firmament")!=library)
            throw new InvalidDataException("Original STEP or shop differs from the prior mounted package. Supply the original inputs.");
        var input=Step242Importer.ImportBody(text);
        if(!input.IsSuccess)throw new StepAnalysisImportException(path,input.Diagnostics);
        var pair=Plan(input.Value,path,library,profile,stop,out _,out _);
        var previous=MountedJawPlan.Create(pair,library,mount);
        if(!JsonElement.DeepEquals(root.GetProperty("fixture"),JsonSerializer.SerializeToElement(previous.Fixture,CliRunner.JsonOptions)))
            throw new InvalidDataException("The prior fixture placement or hardware has changed. Verify the installed setup against the original job.");
        var inputs=root.GetProperty("inputs");
        foreach(var item in previous.Fixture.Items)
        {
            string file=item.Name+".step",solid=Read(file);
            if(inputs.GetProperty(file).GetString()!=Hash(solid) || solid!=previous.Steps[item.Name] ||
               Read(item.Name+".firmament")!=item.Source)
                throw new InvalidDataException($"{item.Name} differs from the previous mounted design. Recover the original package and verify the installed fixture.");
        }
        return previous;
    }

    static string Hash(string value)=>Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));

    static ContourJawPair Plan(BrepBody body,string path,string library,string profile,double? stopDiameter,out GripSection grip,
        out (double Bottom,double Top,double Low,double High) limits)
    {
        var heights=body.Topology.Vertices.Select(v=>body.TryGetVertexPoint(v.Id,out var p)?p.Z:
            throw new InvalidDataException("Missing vertex position.")).Order().ToArray();
        if(heights.Length<2)throw new InvalidDataException("Supply a plate with parallel XY caps.");
        var bottom=heights[0];
        var top=heights[^1];
        var mid=(bottom+top)/2;
        double low=bottom,high=top;
        foreach(var face in body.Topology.Faces)
        {
            if(!body.TryGetFaceSurfaceGeometry(face.Id,out var s)||s==null)
                throw new InvalidDataException($"Missing surface on face {face.Id.Value}.");
            bool vertical=s.Plane is { } plane && Math.Abs(plane.Normal.ToVector().Z)<1e-9 ||
                s.Cylinder is { } cyl && Math.Abs(cyl.Axis.ToVector().Z)>1-1e-12;
            if(vertical)continue;
            var zs=body.GetEdges(face.Id).SelectMany(e=>body.GetVertices(e)).Select(v=>
                body.TryGetVertexPoint(v,out var p)?p.Z:throw new InvalidDataException("Missing trim point.")).ToArray();
            if(zs.Length==0 || !(s.Plane!=null || s.Cone is { } cone && Math.Abs(cone.Axis.ToVector().Z)>1-1e-12))
                throw new InvalidDataException($"Face {face.Id.Value}: use a plate with vertical line or circular walls and optional edge breaks.");
            var min=zs.Min();var max=zs.Max();
            if(!body.Bindings.TryGetFaceBinding(face.Id,out var binding))
                throw new InvalidDataException("Missing oriented surface.");
            var nz=s.Plane?.Normal.ToVector().Z ?? -Math.Sign((min+max)/2-s.Cone!.Value.Apex.Z);
            if(!binding.Orientation.IsAlignedWithSurface)nz=-nz;
            if(max<mid && nz>=0 || min>mid && nz<=0)
                throw new InvalidDataException($"Face {face.Id.Value}: outward flare can block insertion. Use inward edge breaks.");
            if(max<mid && Math.Abs(min-bottom)<1e-6)low=Math.Max(low,max);
            else if(min>mid && Math.Abs(max-top)<1e-6)high=Math.Min(high,min);
            else throw new InvalidDataException($"Face {face.Id.Value}: choose a single constant gripping band without ledges or draft.");
        }
        // Blended edge breaks may have spline trims. The full control hull
        // must stay outside the prismatic band used for contact.
        foreach(var edge in body.Topology.Edges)
        {
            if(!body.TryGetEdgeCurveGeometry(edge.Id,out var c)||c==null)
                throw new InvalidDataException("Missing edge geometry.");
            if(c.Line3!=null || c.Circle3 is { } ring && Math.Abs(ring.Normal.ToVector().Z)>1-1e-12)continue;
            if(c.BSpline3 is { } spline && (spline.ControlPoints.All(p=>p.Z<=low+1e-6 && p.Z>=bottom-1e-6)
                || spline.ControlPoints.All(p=>p.Z>=high-1e-6 && p.Z<=top+1e-6)))continue;
            throw new InvalidDataException("Use line and horizontal arc trims in the gripping band. Check lateral drillings and slanted rims.");
        }
        GripSection Slice(double z)
        {
            var result=StepAnalyzer.AnalyzeImportedBodySection(body,path,SectionPlaneFamily.XY,z);
            var outer=result.Loops.Where(l=>l.Role=="Outer").ToArray();
            if(outer.Length!=1 || result.Loops.Any(l=>!l.IsClosed) || result.Summary.UnsupportedSegmentCount>0)
                throw new InvalidDataException($"Cannot resolve one closed outline at Z={z:0.###}. Check seams and edge breaks.");
            static MillPoint Point(Point2D p)=>new(p.U,p.V);
            static MillMove Curve(SectionSegment s)=>new(Point(s.Start),Point(s.End),s.Center==null?null:Point(s.Center),s.SweepRadians??0);
            return new(outer[0].Segments.Select(s=>new GripSpan(Curve(s),s.SourceFace??0)).ToArray(),
                result.Loops.Where(l=>l!=outer[0]).Select(l=>l.Segments.Select(Curve).ToArray()).ToArray());
        }
        var section=Slice(mid);
        foreach(var z in new[]{low+(high-low)*.01,high-(high-low)*.01})
        {
            var other=Slice(z);
            if(other.Outline.Length!=section.Outline.Length || other.Holes.Length!=section.Holes.Length ||
                section.Outline.Any(a=>!other.Outline.Any(b=>a.Face==b.Face &&
                    double.Hypot(a.Curve.Start.X-b.Curve.Start.X,a.Curve.Start.Y-b.Curve.Start.Y)<1e-6)))
                throw new InvalidDataException($"Gripping contour changes at Z={z:0.###}. Select a constant section.");
        }
        limits=(bottom,top,low,high);
        grip=section;
        return ContourJaws.Plan(body,section,bottom,top,low,high,library,profile,stopDiameter);
    }
}
