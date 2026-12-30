using System.Text.RegularExpressions;
using System.Xml.Linq;
using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Continuum.Tests.Backends.Sdf;

public sealed class FieldProjectBoundaryTests
{
    [Fact]
    public void Native_fields_have_one_owner_without_a_compiler_or_application_dependency()
    {
        var assembly = typeof(SdfNode).Assembly;
        Assert.Equal("Aetheris.Fields", assembly.GetName().Name);
        Assert.Equal(assembly, typeof(CirVisualTsLowerer).Assembly);
        string[] referenced = assembly.GetReferencedAssemblies().Select(item => item.Name!).ToArray();
        Assert.DoesNotContain(referenced, name => name.StartsWith("Copeland.", StringComparison.Ordinal));
        Assert.DoesNotContain("Aetheris.Continuum", referenced);
        Assert.DoesNotContain("Aetheris.Kernel.StandardLibrary", referenced);
        Assert.Contains("Aetheris.Kernel.Core", referenced);
    }

    /// <summary>A library offered under GPLv3 must not depend on one that is AGPL-only, or the offer is empty.</summary>
    [Fact]
    public void Libraries_offered_under_GPLv3_depend_only_on_each_other()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Aetheris.slnx"))) root = root.Parent;
        var projects = Directory.GetDirectories(root.FullName, "Aetheris.*")
            .SelectMany(folder => Directory.GetFiles(folder, "*.csproj"))
            .ToDictionary(path => Path.GetFileNameWithoutExtension(path), XDocument.Load);
        var offered = projects.Where(item => item.Value.Descendants("PackageLicenseExpression")
            .Any(license => license.Value == "GPL-3.0-only OR AGPL-3.0-only")).Select(item => item.Key).ToHashSet();
        var licensing = File.ReadAllText(Path.Combine(root.FullName, "LICENSING.md"));
        var listed = Regex.Matches(licensing, @"^\| `(Aetheris\.[\w.]+)` \|", RegexOptions.Multiline).Select(row => row.Groups[1].Value);
        Assert.Equal(listed.Order(), offered.Order());
        foreach (var name in offered)
            foreach (var reference in projects[name].Descendants("ProjectReference"))
            {
                var dependency = Path.GetFileNameWithoutExtension(reference.Attribute("Include")!.Value.Replace('\\', '/'));
                Assert.True(offered.Contains(dependency), $"{name} is offered under GPLv3 but references AGPL-only {dependency}.");
            }
    }

    [Fact]
    public void Continuum_preserves_existing_assembly_qualified_type_resolution()
    {
        var resolved = Type.GetType("Aetheris.Continuum.Backends.Sdf.SdfSphereNode, Aetheris.Continuum", throwOnError: true);
        Assert.Equal(typeof(SdfSphereNode), resolved);
    }

    [Fact]
    public void Safe_exterior_bound_is_distinct_from_exact_distance()
    {
        var composed = new SdfSubtractNode(new SdfBoxNode(2, 2, 2), new SdfSphereNode(1));
        var result = CirVisualTsLowerer.Lower(composed);
        Assert.True(result.Success);
        Assert.True(result.Program!.ConservativeExteriorStep);
        Assert.Equal("LicenseRef-Aetheris-Output", result.Program.SourceLicense);
        Assert.False(SdfCapabilityAnalyzer.Analyze(composed).HasFlag(SdfFieldCapabilities.ExactEuclideanSignedDistance));
        var scaled = CirVisualTsLowerer.Lower(new SdfTransformNode(composed, Transform3D.CreateScale(.5)));
        Assert.False(scaled.Success);
        Assert.Contains("transform-not-rigid", scaled.FallbackReason);
    }
}
