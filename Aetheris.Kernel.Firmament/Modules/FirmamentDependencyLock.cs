using System.Security.Cryptography;
using System.Text;
using Tomlyn;
using Tomlyn.Model;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Modules;

public sealed record FirmamentLockedDependency(string Path, string Format, string HashKind, string Sha256)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NativeCadReceipt? Native { get; init; }
}

/// <summary>Single-solid geometry exchange. No executable or output path is supplied by a document.</summary>
public sealed record NativeCadReceipt(string Provider, string HostVersion, string OcctVersion, double MmPerUnit,
    double MaxSampleGapMm, string Ap242Sha256)
{
    public string FileName => $"cad-{Ap242Sha256}.ap242.step";

    internal void Validate(string format)
    {
        if (Provider != (format is "x_t" or "x_b" ? "solidworks" : "fusion")
            || string.IsNullOrWhiteSpace(HostVersion) || string.IsNullOrWhiteSpace(OcctVersion)
            || !double.IsFinite(MmPerUnit) || MmPerUnit <= 0 || Provider == "solidworks" && MmPerUnit != 1000
            || !double.IsFinite(MaxSampleGapMm) || MaxSampleGapMm is < 0 or > 0.001
            || Ap242Sha256.Length != 64 || !Ap242Sha256.All(char.IsAsciiHexDigitLower))
            throw new ArgumentException("Invalid native CAD qualification. Requalify the connector job.");
    }
}

/// <summary>Input supplied only to explicit lock generation by the exchange host.</summary>
public sealed record FirmamentCadAsset(string Format, string Sha256, NativeCadReceipt Receipt, string Ap242);

/// <summary>Dependency identity, never import policy or geometric admission.</summary>
public sealed record FirmamentDependencyLock(string Root, IReadOnlyList<FirmamentLockedDependency> Dependencies)
{
    public const string FileName = "firmament.lock.toml";
    public static FirmamentDependencyLock Parse(string text)
    {
        try
        {
            var table = TomlSerializer.Deserialize<TomlTable>(text) ?? throw new ArgumentException("Empty lock document.");
            Keys(table, "version", "root", "dependencies");
            if (table["version"] is not long version || version is not (1 or 2)) throw new ArgumentException("Unsupported lock version; expected 1 or 2.");
            var root = FirmamentProjectSnapshot.NormalizePath((string)table["root"]!);
            var items = table["dependencies"] as TomlTableArray;
            if (items is null && table["dependencies"] is TomlArray { Count: 0 }) items = new();
            if (items is null) throw new ArgumentException("Lock dependencies must be an array of tables.");
            var dependencies = new List<FirmamentLockedDependency>();
            foreach (var item in items)
            {
                var native = version == 2 && item.ContainsKey("exchange");
                if (native) Keys(item, "path", "format", "hashKind", "sha256", "exchange");
                else Keys(item, "path", "format", "hashKind", "sha256");
                var path = FirmamentProjectSnapshot.NormalizePath((string)item["path"]!);
                var format = (string)item["format"]!; var kind = (string)item["hashKind"]!; var hash = (string)item["sha256"]!;
                if ((native ? format is not ("sat" or "smt" or "x_t" or "x_b")
                        || !path.EndsWith("." + format, StringComparison.OrdinalIgnoreCase) : format is not ("step" or "firmament"))
                    || kind != (format == "firmament" ? "sha256-utf8" : "sha256-bytes")
                    || hash.Length != 64 || hash.Any(c => !char.IsAsciiHexDigit(c))) throw new ArgumentException("Invalid lock dependency format, hash kind or SHA-256.");
                if (dependencies.Any(d => d.Path == path)) throw new ArgumentException("Duplicate locked dependency: " + path);
                NativeCadReceipt? receipt = null;
                if (native)
                {
                    var e = (TomlTable)item["exchange"]!;
                    Keys(e, "provider", "hostVersion", "occtVersion", "mmPerUnit", "maxSampleGapMm", "ap242Sha256", "scope");
                    if (e["scope"] is not "single-solid-geometry") throw new ArgumentException("Unsupported native exchange scope.");
                    receipt = new((string)e["provider"]!, (string)e["hostVersion"]!, (string)e["occtVersion"]!,
                        (double)e["mmPerUnit"]!, (double)e["maxSampleGapMm"]!, (string)e["ap242Sha256"]!);
                    receipt.Validate(format);
                }
                dependencies.Add(new(path, format, kind, hash.ToLowerInvariant()) { Native = receipt });
            }
            return new(root, dependencies);
        }
        catch (Exception error) when (error is TomlException or InvalidCastException or KeyNotFoundException or NullReferenceException)
        { throw new ArgumentException("Malformed Firmament lock: " + error.Message, error); }
    }

    public string ToToml()
    {
        var items = new TomlTableArray();
        foreach (var dependency in Dependencies.OrderBy(d => d.Path, StringComparer.Ordinal))
        {
            var item = new TomlTable { ["path"] = dependency.Path, ["format"] = dependency.Format,
                ["hashKind"] = dependency.HashKind, ["sha256"] = dependency.Sha256.ToLowerInvariant() };
            if (dependency.Native is { } e)
            {
                e.Validate(dependency.Format);
                item["exchange"] = new TomlTable { ["provider"] = e.Provider, ["hostVersion"] = e.HostVersion,
                    ["occtVersion"] = e.OcctVersion, ["mmPerUnit"] = e.MmPerUnit, ["maxSampleGapMm"] = e.MaxSampleGapMm,
                    ["ap242Sha256"] = e.Ap242Sha256, ["scope"] = "single-solid-geometry" };
            }
            items.Add(item);
        }
        var table = new TomlTable { ["version"] = Dependencies.Any(d => d.Native != null) ? 2L : 1L, ["root"] = Root, ["dependencies"] = items };
        // An empty array of tables has no TOML table declarations to emit.
        // Write an ordinary empty array so the required field remains present.
        if (items.Count == 0) table["dependencies"] = new TomlArray();
        return TomlSerializer.Serialize(table);
    }

    static void Keys(TomlTable table, params string[] names)
    {
        if (table.Keys.Except(names, StringComparer.Ordinal).Any() || names.Any(n => !table.ContainsKey(n)))
            throw new ArgumentException("Lock fields must be exactly: " + string.Join(", ", names));
    }
    internal static FirmamentLockedDependency? StepPin(string? directory, IReadOnlyDictionary<string, string>? resources, string path)
    {
        string? text; string relative;
        if (resources is not null)
        {
            var prefix = string.IsNullOrEmpty(directory) ? "" : directory.Replace('\\', '/') + "/";
            if (!resources.TryGetValue(prefix + FileName, out text) && !resources.TryGetValue(FileName, out text)) return null;
            relative = FirmamentProjectSnapshot.NormalizePath(prefix + path);
        }
        else
        {
            var folder = Path.GetFullPath(directory ?? Directory.GetCurrentDirectory());
            var lockPath = System.IO.Path.Combine(folder, FileName);
            if (!File.Exists(lockPath)) return null;
            text = File.ReadAllText(lockPath);
            var root = AssemblyM0Parser.FindAllowedSourceRoot(System.IO.Path.Combine(folder, "__provided_source.firmament"));
            relative = System.IO.Path.GetRelativePath(root, System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, path))).Replace('\\', '/');
        }
        var manifest = Parse(text);
        var entry = manifest.Dependencies.SingleOrDefault(d => d.Path == relative);
        if (entry is not { Format: "step", HashKind: "sha256-bytes" }) throw new ArgumentException("STEP resource is missing an exact-byte lock entry: " + relative);
        return entry;
    }
    internal static string HashText(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
