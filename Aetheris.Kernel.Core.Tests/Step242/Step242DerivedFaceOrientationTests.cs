using System.Text.RegularExpressions;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Import;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Core.Tests.Step242;

public sealed class Step242DerivedFaceOrientationTests
{
    [Fact]
    public void ThroughHole_RemovesTheOpeningOnBothCapsBeforeAndAfterReexport()
    {
        // The top rim runs with its outline, the bottom rim against it. Re-export normalizes winding.
        var original = Step242Corpus.Body("testdata/firmament/inline-step/canonical-through-hole.step");
        Check(original);
        var exported = Step242Exporter.ExportBody(original);
        Assert.True(exported.IsSuccess);
        Check(Step242Importer.ImportBody(exported.Value).Value);

        static void Check(BrepBody body)
        {
            const double cap = 10 * 8 - double.Pi;
            Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var mass));
            Assert.Equal(6 * cap, mass.SignedVolume, 9);
            Assert.Equal(2 * cap + 6 * (2 * (10 + 8) + 2 * double.Pi), mass.SurfaceArea, 9);
            Assert.Equal(0, mass.Centroid!.Value.Z, 9);
            Assert.Equal(6 * cap, Assert.Single(body.FaceOrientationReport!.Shells).SignedVolumeAfterGlobalProjection!.Value, 9);
            var caps = body.Topology.Faces.Where(face => face.LoopIds.Count == 2).ToArray();
            Assert.Equal(2, caps.Length);
            foreach (var face in caps)
            {
                Assert.True(BrepBoundaryVolume.TryFaceTerm(body, face.Id, out var term, out var reason), reason);
                Assert.Equal(cap, term.Area, 9);
            }
        }
    }

    [Fact]
    public void CanonicalThroughHole_IsQuietQualifiedAndKeepsItsGeometryAndPmiIdentity()
    {
        var import = Step242Corpus.Import("testdata/firmament/inline-step/canonical-through-hole.step");
        Assert.True(import.IsSuccess);
        Assert.Empty(import.Diagnostics);
        var body = import.Value;
        Assert.Equal(7, body.Topology.Faces.Count());
        Assert.Equal(15, body.Topology.Edges.Count());
        Assert.Equal(10, body.Topology.Vertices.Count()); // Seam shares the two circular boundary vertices.
        Assert.Equal(0, body.FaceOrientationReport!.SourceMismatchCount);
        var qualification = Assert.IsType<BrepImportQualificationReport>(body.ImportQualification);
        Assert.Equal(ImportQualificationStatus.Qualified, qualification.Status);
        Assert.Empty(qualification.Reasons);
        Assert.True(qualification.PcurveEvidence.LoopClosureValid);
        Assert.True(Assert.Single(qualification.Shells).Enclosed);
        var cavity = Assert.Single(body.Bindings.FaceBindings, binding => binding.SourceStepEntityId == 191);
        Assert.False(cavity.Orientation.IsAlignedWithSurface);
        Assert.True(body.TryGetFaceSurfaceGeometry(cavity.FaceId, out var surface));
        Assert.Equal(1d, surface!.Cylinder!.Value.Radius);
        var points = body.Topology.Vertices.Select(vertex =>
        {
            Assert.True(body.TryGetVertexPoint(vertex.Id, out var point));
            return point;
        }).ToArray();
        Assert.Equal((-5d, 5d), (points.Min(point => point.X), points.Max(point => point.X)));
        Assert.Equal((-4d, 4d), (points.Min(point => point.Y), points.Max(point => point.Y)));
        Assert.Equal((-3d, 3d), (points.Min(point => point.Z), points.Max(point => point.Z)));
    }

    [Fact]
    public void ClosedBox_OneHostileSameSenseFlag_DerivesIdenticalCanonicalBodyAndReportsMismatch()
    {
        var trusted = Step242Importer.ImportBody(Step242FixtureCorpus.CanonicalBoxGolden);
        var hostileText = FlipAdvancedFaceSameSense(Step242FixtureCorpus.CanonicalBoxGolden, all: false);
        var hostile = Step242Importer.ImportBody(hostileText);

        Assert.True(trusted.IsSuccess);
        Assert.True(hostile.IsSuccess);
        Assert.Equal(CanonicalOrientations(trusted.Value), CanonicalOrientations(hostile.Value));
        Assert.Equal(
            BrepMassProperties.Evaluate(trusted.Value).SignedVolume,
            BrepMassProperties.Evaluate(hostile.Value).SignedVolume,
            precision: 10);
        Assert.Equal(1, hostile.Value.FaceOrientationReport!.SourceMismatchCount);
        Assert.Contains(hostile.Diagnostics, diagnostic => diagnostic.Source == "Importer.StepOrientation.SourceOrientationMismatch");
    }

    [Fact]
    public void ClosedBox_AllHostileSameSenseFlags_DerivesIdenticalCanonicalBody()
    {
        var trusted = Step242Importer.ImportBody(Step242FixtureCorpus.CanonicalBoxGolden);
        var hostile = Step242Importer.ImportBody(FlipAdvancedFaceSameSense(Step242FixtureCorpus.CanonicalBoxGolden, all: true));

        Assert.True(trusted.IsSuccess);
        Assert.True(hostile.IsSuccess);
        Assert.Equal(CanonicalOrientations(trusted.Value), CanonicalOrientations(hostile.Value));
        Assert.Equal(hostile.Value.Topology.Faces.Count(), hostile.Value.FaceOrientationReport!.SourceMismatchCount);
        Assert.All(hostile.Value.FaceOrientationReport.Shells, shell =>
            Assert.Equal(FaceOrientationQualification.DerivedQualified, shell.Qualification));
    }

    [Fact]
    public void OpenShell_ResolvesLocalOrientationButDoesNotClaimGlobalOutwardness()
    {
        var import = Step242Importer.ImportBody(Step242FixtureCorpus.PlanarFaceWithRectangularHole);

        Assert.True(import.IsSuccess);
        var shell = Assert.Single(import.Value.FaceOrientationReport!.Shells);
        Assert.False(shell.IsClosedManifold);
        Assert.Equal(FaceOrientationQualification.DerivedLocallyConsistentGlobalUnknown, shell.Qualification);
        Assert.Contains(import.Diagnostics, diagnostic => diagnostic.Source == "Importer.StepOrientation.GlobalOrientationUnknown");
    }

    [Fact]
    public void NonManifoldClosedShell_IsRejectedRatherThanGuessed()
    {
        var duplicatedFace = Regex.Replace(
            Step242FixtureCorpus.CanonicalBoxGolden,
            @"(CLOSED_SHELL\([^;]*\()(#[0-9]+)((?:,#[0-9]+)*)(\)\s*\);)",
            match => $"{match.Groups[1].Value}{match.Groups[2].Value}{match.Groups[3].Value},{match.Groups[2].Value}{match.Groups[4].Value}",
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

        var import = Step242Importer.ImportBody(duplicatedFace);

        Assert.False(import.IsSuccess);
        Assert.Contains(import.Diagnostics, diagnostic => diagnostic.Source == "Importer.StepOrientation.NonManifoldOrientation");
    }

    [Fact]
    public void BrepWithVoid_ProjectsOuterPositiveAndInnerNegativeShellOrientation()
    {
        var export = Step242Exporter.ExportBody(Brep.TestStock.Import("sphere-cavity"));
        Assert.True(export.IsSuccess);

        var import = Step242Importer.ImportBody(export.Value);

        Assert.True(import.IsSuccess);
        var report = Assert.IsType<FaceOrientationReport>(import.Value.FaceOrientationReport);
        Assert.Equal(2, report.Shells.Count);
        Assert.All(report.Shells, shell => Assert.Equal(FaceOrientationQualification.DerivedQualified, shell.Qualification));
        Assert.True(report.Shells.Single(shell => !shell.IsInnerVoid).SignedVolumeAfterGlobalProjection > 0d);
        var innerShell = report.Shells.Single(shell => shell.IsInnerVoid);
        Assert.NotEqual(0d, innerShell.SignedVolumeBeforeGlobalProjection);
        Assert.True(innerShell.SignedVolumeAfterGlobalProjection < 0d);
        var innerFaces = import.Value.Topology.GetShell(innerShell.ShellId).FaceIds.ToHashSet();
        Assert.All(report.Faces.Where(face => innerFaces.Contains(face.FaceId)), face =>
            Assert.False(face.Orientation.IsAlignedWithSurface));
    }

    private static IReadOnlyList<bool> CanonicalOrientations(BrepBody body)
        => body.Topology.Faces.OrderBy(face => face.Id.Value)
            .Select(face => body.Bindings.GetFaceBinding(face.Id).Orientation.IsAlignedWithSurface)
            .ToArray();

    private static string FlipAdvancedFaceSameSense(string step, bool all)
    {
        var count = 0;
        return Regex.Replace(
            step,
            @"(?m)(ADVANCED_FACE\([^;]*,)(\.T\.|\.F\.)(\)\s*;)",
            match =>
            {
                if (!all && count++ > 0) return match.Value;
                var flipped = match.Groups[2].Value == ".T." ? ".F." : ".T.";
                return $"{match.Groups[1].Value}{flipped}{match.Groups[3].Value}";
            },
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
    }
}
