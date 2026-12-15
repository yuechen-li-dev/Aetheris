using System.Security.Cryptography;
using System.Text.Json;
using Aetheris.Firmament.FrictionLab.CamLab;
using Aetheris.Kernel.Firmament.Cnc;
using Aetheris.Kernel.Firmament.Modules;

namespace Aetheris.CLI;

internal static class CncPackage
{
    internal static CncJob Replay(CncJob job,string file)
    {
        if (new FileInfo(file).Length > 64*1024*1024)
            throw new InvalidDataException("LinuxCNC replay exceeds 64 MiB.");
        return ControllerReplay.Review(job,File.ReadAllBytes(file),out _);
    }

    internal static void Review(CncJob job,string directory)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory,"job.json"),JsonSerializer.Serialize(job,CliRunner.JsonOptions));
        File.WriteAllText(Path.Combine(directory,"review.html"),RemovalView.Render(job));
    }

    // Publish the exact file read back by the verifier, together with the inputs
    // and review. A rejected candidate cannot overwrite an earlier accepted run.
    internal static CncJob Publish(CncJob job,string source,string output,byte[] rootBeforeBuild,byte[] lockBeforeBuild)
    {
        var staged = Path.TrimEndingDirectorySeparator(output) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(staged);
        try
        {
            var full = Path.GetFullPath(source);
            var manifest = FirmamentDependencies.InspectFile(full).Manifest
                ?? throw new InvalidDataException("Cannot capture the locked dependency graph.");
            var folder = Path.GetDirectoryName(full)!;
            var root = folder;
            foreach (var c in manifest.Root)
                if (c=='/') root = Path.GetDirectoryName(root)!;
            var inputs = new SortedDictionary<string,string>(StringComparer.Ordinal);
            var lockName = Path.GetRelativePath(root,Path.Combine(folder,FirmamentDependencyLock.FileName)).Replace('\\','/');
            var files = manifest.Dependencies.Select(d => d.Path).Append(manifest.Root).Append(lockName);
            foreach (var name in files)
            {
                if (Path.IsPathRooted(name) || name.Split('/','\\').Contains(".."))
                    throw new InvalidDataException("Input paths must stay within the locked project.");
                var content = File.ReadAllBytes(Path.Combine(root,name));
                if (name == manifest.Root && !rootBeforeBuild.AsSpan().SequenceEqual(content) ||
                    name == lockName && !lockBeforeBuild.AsSpan().SequenceEqual(content))
                    throw new InvalidDataException("Job or lock changed during compilation. Rebuild the current source.");
                var copy = Path.Combine(staged,"inputs",name);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.WriteAllBytes(copy,content);
                inputs.Add(name,Convert.ToHexStringLower(SHA256.HashData(content)));
            }
            if (FirmamentDependencies.VerifyFile(full,true).Count != 0)
                throw new InvalidDataException("Dependencies changed during compilation. Check the lock and rebuild.");
            var path = Path.Combine(staged,"program.ngc");
            File.WriteAllBytes(path,LinuxCncPost.Emit(job));
            var checkedJob = Replay(job,path);
            if (!checkedJob.CanPost) return checkedJob;
            Review(checkedJob,staged);
            File.WriteAllText(Path.Combine(staged,"replay.json"),JsonSerializer.Serialize(new
            {
                manifest.Root, inputs, program = "program.ngc", checkedJob.Controller,
                jobSha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(staged,"job.json"))))
            },CliRunner.JsonOptions));
            Directory.Move(staged,output);
            return checkedJob;
        }
        finally
        {
            if (Directory.Exists(staged)) Directory.Delete(staged,true);
        }
    }
}
