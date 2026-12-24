using System.Collections.Concurrent;

namespace Aetheris.PlasticShell.Tests;

/// <summary>A mold fixture compiled at most once per run. A compile judges every rib network and gate, several seconds
/// for the larger parts, and its result is read-only.</summary>
internal static class MoldFixtures
{
    private static readonly ConcurrentDictionary<string, Lazy<MoldCompileResult>> Results = new(StringComparer.Ordinal);

    public static MoldCompileResult Compile(string path) =>
        Results.GetOrAdd(path, key => new Lazy<MoldCompileResult>(() => MoldFirmament.CompileFile(key))).Value;
}
