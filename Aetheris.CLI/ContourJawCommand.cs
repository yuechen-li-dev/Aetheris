using System.Text.Json;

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
            var files=ContourReview.Build(path,text,File.ReadAllText(shop),profile,stopDiameter,mount,turn,post,replay,
                prior==null?null:file=>File.ReadAllText(Path.Combine(prior,file)),
                original==null?null:File.ReadAllText(original),json?null:stdout);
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
            if(json)
            {
                using var report=JsonDocument.Parse(files["jaws.json"]);
                stdout.WriteLine(JsonSerializer.Serialize(new {command="cnc-jaws",success=true,output,report=report.RootElement},CliRunner.JsonOptions));
            }
            else stdout.WriteLine(output);
            return 0;
        }
        catch(Exception e) when(e is IOException or InvalidOperationException or ArgumentException or InvalidDataException or UnauthorizedAccessException or FormatException or JsonException or KeyNotFoundException)
        {
            if(json)stdout.WriteLine(JsonSerializer.Serialize(new {command="cnc-jaws",success=false,message=e.Message},CliRunner.JsonOptions));
            else stderr.WriteLine(e.Message);
            return 1;
        }
    }

}
