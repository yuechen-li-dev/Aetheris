using System.Security.Cryptography;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Modules;

internal sealed partial class FirmamentModuleGraph
{
    internal Dictionary<string, FirmamentLockedDependency> NativeSources { get; } = new(StringComparer.Ordinal);
    private IReadOnlyList<FirmamentCadAsset> exchanges = [];

    // The native bytes never enter a text snapshot. Snapshots carry the receipt and its exact AP242.
    // File builds also check the original bytes. Only lock generation can supply fresh translations.
    private string? ResolveNative(Module owner, string locator, string adapter, SemanticSourceSpan origin)
    {
        if (ResolvePath(owner, locator, origin) is not { } source) return null;
        var relative = Relative(source);
        var format = Path.GetExtension(source).TrimStart('.').ToLowerInvariant();
        if (!(adapter switch
            {
                "Parasolid" => format is "x_t" or "x_b",
                "Acis" => format == "sat",
                "ShapeManager" => format == "smt",
                _ => false
            }))
            return Reject("extension-invalid", "Use Parasolid with .x_t or .x_b, Acis with .sat, or ShapeManager with .smt.");

        var previous = Locked?.Dependencies.SingleOrDefault(d => d.Path == relative);
        string? hash = previous?.Sha256;
        if (Project is null)
        {
            if (!File.Exists(source)) return Reject("source-missing", "Restore the original native file.");
            using var stream = File.OpenRead(source);
            hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        var matches = exchanges.Where(e => e.Format == format && e.Sha256 == hash).Distinct().ToArray();
        if (matches.Length > 1) return Reject("ambiguous", "Multiple translations match. Supply just one connector job for these bytes.");
        var candidate = matches.SingleOrDefault();
        if (candidate is null && (previous?.Native is null || previous.Sha256 != hash))
            return Reject(previous is null ? "unlocked" : "stale",
                "Translate this file with " + (adapter == "Parasolid" ? "SOLIDWORKS" : "Fusion") +
                " and run aetheris lock <root> --exchange <job-directory>" + (Locked is null ? "." : " --update."));

        var receipt = candidate?.Receipt ?? previous!.Native!;
        try { receipt.Validate(format); }
        catch (ArgumentException error) { return Reject("receipt-invalid", error.Message); }
        var path = Project is null ? Path.Combine(identityRoot, receipt.FileName)
            : (identityRoot.Length == 0 ? "" : identityRoot + "/") + receipt.FileName;
        if (candidate is not null)
        {
            if (FirmamentDependencyLock.HashText(candidate.Ap242) != receipt.Ap242Sha256)
                return Reject("artifact-invalid", "The qualified AP242 changed. Requalify the connector job.");
            assets[path] = candidate.Ap242;
            assetHashes[path] = receipt.Ap242Sha256;
        }
        else if ((Project is null ? !File.Exists(path) : !Project.TryResolve(path, out _))
            || AssetHash(path) != receipt.Ap242Sha256
            || Locked!.Dependencies.SingleOrDefault(d => d.Path == Relative(path) && d.Format == "step")?.Sha256 != receipt.Ap242Sha256)
            return Reject("artifact-invalid", $"Restore the exact {receipt.FileName} and its lock entry, or requalify the connector job.");

        NativeSources[relative] = new(relative, format, "sha256-bytes", hash!) { Native = receipt };
        return path;

        string? Reject(string code, string message)
        {
            Error("firmament-cad-" + code, $"Native Part '{locator}': {message}", origin);
            return null;
        }
    }
}
