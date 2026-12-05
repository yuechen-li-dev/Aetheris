using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class SelectionFinishTrialTests
{
    private const string Source = """
        Model KeyedMounts {
            units: mm
            Record MountSpec { center: Point2 }
            Static sites: Set<MountSpec> {
                left => MountSpec { center: Point2(-15mm, 0mm) }
                right => MountSpec { center: Point2(15mm, 0mm) }
            }
            Feature Drill(spec: MountSpec) -> Hole<Shaft> {
                return Hole<Shaft> { on: +Z; center: spec.center; diameter: 6mm; end: ThroughAll }
            }
            Profile Outline = Rect2 { center: [0mm, 0mm]; size: [60mm, 30mm] }
            Compose Plate {
                Base Stock { profile: Outline; from: 0mm; to: 8mm }
                Pattern mounts over sites { site => Drill(spec: site) }
            }
            Selection leftBore = mounts.left
        }
        """;

    [Fact]
    public void KeyedHoleEntryRoundIsAdmittedByItsTrialBuild()
    {
        var admission = SelectionFinishTrial.Admit(Source, null, null, "Plate", "leftBore.Entry", "Fillet");
        Assert.True(admission.Admitted, admission.Reason);
        Assert.Equal(SingleEdgeFinishTrial.ProbeMm, admission.AdmittedSize);
        var (edited, error) = SelectionFinishTrial.Insert(Source, "Plate", "leftBore.Entry", "Fillet", 0.5);
        Assert.Null(error);
        Assert.Contains("EdgeFinish<Fillet> EntryRound { target: leftBore.Entry; radius: 0.5mm }", edited);
    }

    [Fact]
    public void UnknownSelectionIsRefusedWithTheCompilersReason()
    {
        var admission = SelectionFinishTrial.Admit(Source, null, null, "Plate", "nothing.Entry", "Fillet");
        Assert.False(admission.Admitted);
        Assert.False(string.IsNullOrWhiteSpace(admission.Reason));
        Assert.False(SelectionFinishTrial.Admit(Source, null, null, "Plate", "leftBore.Entry; radius: 9mm", "Fillet").Admitted);
    }

    [Fact]
    public void RangeBoundsTheEntryRoundBelowTheWallBetweenHoleAndEdge()
    {
        var range = Assert.IsType<SingleEdgeFinishRange>(SelectionFinishTrial.Range(Source, null, null, "Plate", "leftBore.Entry", "Fillet",
            SingleEdgeFinishTrial.ProbeMm, resolutionMm: 0.1));
        Assert.True(range.MinimumMm <= 0.1);
        Assert.True(range.MaximumMm is > 0.5 and < 8d, $"max {range.MaximumMm}");
    }
}
