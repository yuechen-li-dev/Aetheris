using System.Text.Json;
using Aetheris.FreeCad;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Interop;

public static partial class CadExchange
{
    /// <summary>Check native file references and all reopened placements. Optional independent part metrology.</summary>
    public static async Task<AssemblyDelivery> VerifyAssemblyAsync(string directory, bool independent,
        CancellationToken cancellation = default)
    {
        var dir = Path.GetFullPath(directory);
        var request = Path.Combine(dir, "request.json");
        using var locked = File.OpenRead(request);
        var job = AssemblyRequest.Read(dir);
        var defs = job.Definitions;
        var receipt = JsonSerializer.Deserialize<AssemblyReceipt>(
            File.ReadAllBytes(Path.Combine(dir, job.Provider + ".json")), ExchangeFiles.Json);
        var native = Path.Combine(dir, job.Output);
        if (receipt is not { Definitions: not null } || receipt.Schema != job.Schema
            || receipt.RequestSha256 != ExchangeFiles.Digest(request) || string.IsNullOrWhiteSpace(receipt.Version)
            || receipt.Definitions.Length != defs.Length || new FileInfo(native).Length == 0
            || receipt.NativeSha256 != ExchangeFiles.Digest(native))
            throw new InvalidDataException("Missing, changed or mismatched native assembly. Translate a new job.");

        int parts = 0, solids = 0;
        double maxShift = 0, maxRotation = 0;
        var placements = new List<object>();
        for (int i = 0; i < defs.Length; ++i)
        {
            var d = defs[i];
            var actual = receipt.Definitions[i];
            if (actual == null || actual.Name != d.Name || actual.Children?.Length != d.Children.Length
                || (actual.Measured == null) != (d.Sha256 == null))
                throw new InvalidDataException($"Unexpected component or child count at {d.Name}.");
            if (job.Provider == "solidworks" && actual.NativeSha256 != ExchangeFiles.Digest(Path.Combine(dir, d.FileName)))
                throw new InvalidDataException($"Native reference changed: {d.FileName}.");
            if (d.Sha256 != null)
            {
                if (actual.Measured is not { Volume: > 0, Area: > 0, Faces: > 0, Bounds.Length: 6, Centroid.Length: 3 })
                    throw new InvalidDataException($"Incomplete measurements for {d.Name}.");
                ++parts;
            }
        }
        Visit(defs.Length - 1, defs[^1].Name, Transform3D.Identity, Transform3D.Identity);
        var checks = 0;
        if (job.Joints is { } joints)
        {
            if (receipt.Joints?.Length != joints.Length)
                throw new InvalidDataException("Missing reopened native joint checks. Update the host connector.");
            foreach (var (j, actual) in joints.Zip(receipt.Joints))
            {
                if (actual.Name != j.Name || actual.Kind != j.Kind || actual.Observed?.Count != j.Expected?.Count)
                    throw new InvalidDataException($"Missing or incorrect native joint {j.Name}.");
                if (j.Expected == null) continue;
                foreach (var (name, target) in j.Expected)
                {
                    if (!actual.Observed!.TryGetValue(name, out var m)) throw new InvalidDataException($"Missing {j.Name} pose for {name}.");
                    Transform3D.FromRowMajor(m);
                    double shift = Math.Sqrt(Enumerable.Range(12,3).Sum(k => Math.Pow(m[k]-target[k],2)));
                    double rotation = Enumerable.Range(0,12).Max(k => Math.Abs(m[k]-target[k]));
                    if (!(shift <= PositionMm && rotation <= 1e-8))
                        throw new InvalidDataException($"{j.Name} drive misplaced {name} by {shift:G6} mm, rotation matrix error {rotation:G6}.");
                    maxShift = Math.Max(maxShift, shift);
                    maxRotation = Math.Max(maxRotation, rotation);
                }
                checks++;
            }
        }
        using var client = independent ? new FreeCadClient() : null;
        var geometry = new List<object>();
        if (client != null)
        {
            for (int i = 0; i < defs.Length; ++i)
            {
                if (receipt.Definitions[i].Measured is not { } measured) continue;
                var name = defs[i].Name;
                try
                {
                    var shape = await Inspect(client, Path.Combine(dir, name + ".step"), measured, cancellation);
                    geometry.Add(new { name, measured, shape });
                }
                catch (Exception e) when (e is not OperationCanceledException)
                { throw new InvalidDataException($"{name}: {e.Message}", e); }
            }
        }
        var occt = client == null ? null : (await client.QueryAsync(new { op = "version" }, cancellation)).GetProperty("occt").GetString();
        var report = Path.Combine(dir, $"check-{Guid.NewGuid():N}", "report.json");
        var result = new AssemblyDelivery(job.Provider,receipt.Version,new(native,receipt.NativeSha256),parts,
            defs.Length - parts, placements.Count,solids,maxShift,maxRotation,occt,report,job.Joints?.Length ?? 0,checks);
        Directory.CreateDirectory(Path.GetDirectoryName(report)!);
        Write(report, new { schema = "aetheris.assembly-check/1", result, receipt.RequestSha256, placements, geometry, receipt.Joints });
        return result;

        void Visit(int index, string path, Transform3D parent, Transform3D observedParent)
        {
            var d = defs[index];
            if (d.Sha256 != null) { ++solids; return; }
            // Hosts may reorder siblings or assign their own suffixes. Consume each usage exactly once.
            var available = receipt.Definitions[index].Children.ToList();
            foreach (var use in d.Children)
            {
                string childPath = path + "." + use.Name;
                var expected = Transform3D.FromRowMajor(use.Local) * parent;
                var target = expected.ToRowMajor();
                var candidates = available.Where(c => c.Definition == use.Definition).Select(c =>
                {
                    var pose = Transform3D.FromRowMajor(c.Local) * observedParent;
                    var m = pose.ToRowMajor();
                    var shift = Math.Sqrt(Enumerable.Range(12,3).Sum(k => Math.Pow(m[k]-target[k],2)));
                    var rotation = Enumerable.Range(0,12).Max(k => Math.Abs(m[k]-target[k]));
                    return new { c, pose, shift, rotation };
                }).OrderBy(x => Math.Max(x.shift / PositionMm, x.rotation / 1e-8)).FirstOrDefault()
                    ?? throw new InvalidDataException($"{childPath}: missing or substituted component reference.");
                if (candidates.shift > PositionMm || candidates.rotation > 1e-8)
                    throw new InvalidDataException($"{childPath}: placement mismatch, offset {candidates.shift:G6} mm, rotation matrix error {candidates.rotation:G6}.");
                available.Remove(candidates.c);
                maxShift = Math.Max(maxShift, candidates.shift);
                maxRotation = Math.Max(maxRotation, candidates.rotation);
                placements.Add(new { childPath, nativeName = candidates.c.Name, definition = defs[use.Definition].Name,
                    expected = target, actual = candidates.pose.ToRowMajor() });
                Visit(use.Definition,childPath,expected,candidates.pose);
            }
        }
    }
}
