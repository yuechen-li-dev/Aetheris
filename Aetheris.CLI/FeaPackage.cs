using System.Security.Cryptography;
using System.Text.Json;

namespace Aetheris.CLI;

/// <summary>Only a completed manifest names usable artifacts. Replace it atomically last.</summary>
internal sealed class FeaPackage : IDisposable
{
    const string Manifest="fea-run.json";
    const string Format="aetheris.fea.run/1";
    readonly string folder;
    readonly string? inputHash;
    readonly string run=Guid.NewGuid().ToString("N");
    readonly Dictionary<string,string> files=new(StringComparer.Ordinal);
    readonly FileStream writer;
    bool complete;

    // Never treat paths supplied by a manifest as arbitrary filesystem paths.
    static readonly HashSet<string> Names=new(StringComparer.Ordinal)
    {
        "analysis-ir.json","native-results.json","sparse-system-metrics.json","residual-history.json",
        "displacement-stress-summary.json","boundary-quadrature.json","body-force-quadrature.json",
        "numerical-lowering-strategy-map.json","section-fields.json","layered-plate-evidence.json",
        "experimental-shell-evidence.json","midsurface-patch-graph.json","parameter-domain-grid.svg",
        "mapped-deformed-cells.svg","verification.inp"
    };

    internal FeaPackage(string folder,string input,string? inputHash)
    {
        this.folder=folder;
        this.inputHash=inputHash;
        Directory.CreateDirectory(folder);
        writer=new FileStream(Path.Combine(folder,".fea-writer"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        try
        {
            var previous=new Dictionary<string,string>();
            string path=Path.Combine(folder,Manifest);
            if(File.Exists(path))
            {
                using var doc=JsonDocument.Parse(File.ReadAllBytes(path));
                var root=doc.RootElement;
                if(!root.TryGetProperty("format",out var schema) || schema.GetString()!=Format)
                    throw new IOException("Unknown FEA manifest. Choose a new output directory.");
                if(!root.TryGetProperty("files",out var artifacts) || artifacts.ValueKind!=JsonValueKind.Object)
                    throw new IOException("Incomplete FEA manifest.");
                foreach(var entry in artifacts.EnumerateObject())
                    if(entry.Value.ValueKind!=JsonValueKind.String || !previous.TryAdd(entry.Name,entry.Value.GetString()!))
                        throw new IOException("Invalid FEA artifact hash.");
            }
            foreach(var name in Names)
            {
                var target=Path.Combine(folder,name);
                if(!File.Exists(target)) continue;
                if(string.Equals(target,input,StringComparison.OrdinalIgnoreCase) ||
                   !previous.TryGetValue(name,out var hash) || hash!=Hash(target))
                    throw new IOException($"'{name}' is untracked or modified. Choose a fresh FEA output directory.");
            }
            Mark("running");
            foreach(var name in Names.Where(previous.ContainsKey)) File.Delete(Path.Combine(folder,name));
        }
        catch { writer.Dispose(); throw; }
    }

    static string Hash(string path)
    {
        using var stream=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal void Write(string name,string contents)
    {
        if(!Names.Contains(name)) throw new ArgumentException("Unknown analysis artifact.",nameof(name));
        var path=Path.Combine(folder,name);
        var temp=Path.Combine(folder,$".fea-{run}.tmp");
        try
        {
            File.WriteAllText(temp,contents);
            File.Move(temp,path);
            files.Add(name,Hash(path));
        }
        finally { File.Delete(temp); }
    }

    internal void Complete(string mode,string? resourceHash,object settings)
    {
        Mark("complete",mode,resourceHash,settings);
        complete=true;
    }

    void Mark(string status,string? mode=null,string? resourceHash=null,object? settings=null)
    {
        var solver=typeof(Aetheris.FEA.Mechanics.LinearElasticSolver).Assembly;
        var payload=new {format=Format,run,status,sourceSha256=inputHash,resourceHash,mode,settings,
            solverSha256=string.IsNullOrEmpty(solver.Location)?null:Hash(solver.Location),
            solverModule=solver.ManifestModule.ModuleVersionId,files};
        var temp=Path.Combine(folder,$".fea-{run}.tmp");
        File.WriteAllText(temp,JsonSerializer.Serialize(payload,CliRunner.JsonOptions));
        File.Move(temp,Path.Combine(folder,Manifest),true);
    }

    public void Dispose()
    {
        try
        {
            if(!complete)
            {
                foreach(var (name,hash) in files)
                {
                    var path=Path.Combine(folder,name);
                    if(File.Exists(path) && Hash(path)==hash) File.Delete(path);
                }
                files.Clear();
                Mark("failed");
            }
        }
        finally { writer.Dispose(); }
    }
}
