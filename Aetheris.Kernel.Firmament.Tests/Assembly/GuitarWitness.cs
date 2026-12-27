using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary>The guitar assembly compiled once for the tests that only read it: 56 definitions, a few seconds. A test
/// of the compile itself (edits, project snapshots, reuse) compiles its own.</summary>
internal static class GuitarWitness
{
    public static string Path { get; } = FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/AssemblyInterfaces/GuitarX0/guitar.firmasm");

    private static readonly Lazy<Aetheris.Kernel.Firmament.Assembly.AssemblyM1CompilationResult> Shared = new(() => new AssemblyM1Pipeline().CompileFile(Path));

    public static Aetheris.Kernel.Firmament.Assembly.AssemblyM1CompilationResult Compiled => Shared.Value;
}
