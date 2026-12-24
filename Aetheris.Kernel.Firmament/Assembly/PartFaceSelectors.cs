using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament;

/// <summary>The faces a part's own selectors name on its built and re-imported body.</summary>
public static class PartFaceSelectors
{
    /// <summary>The bodies a source declares, by name.</summary>
    public static IReadOnlyList<string> Bodies(string source) => NamedRegionAuthoring.Bodies(source);

    /// <summary>
    /// Faces of <paramref name="imported"/> that <paramref name="selector"/> names: a side such as <c>Bar.face(+Z)</c>,
    /// a wall such as <c>Bar.Side("profile:Outer:Right")</c>, or a feature such as <c>Bar.Bore</c>. Empty when it names none.
    /// </summary>
    public static IReadOnlyList<FaceId> Resolve(string body, string selector, FirmamentStepExportResult build, BrepBody imported) =>
        AssemblyRegionPorts.Faces(new("", "", body, [selector], null), selector, build, imported);

    /// <summary>A sentence naming the walls the build reports, for a selector that named none.</summary>
    public static string Available(string body, FirmamentStepExportResult build) => AssemblyRegionPorts.Available(new("", "", body, [], null), build);
}
