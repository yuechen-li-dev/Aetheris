using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.EditableV8.Tests;

public sealed class EngineContactTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public void TheEngineDeclaresEveryContactThatGeometryFinds()
    {
        var result = new AssemblyM1Pipeline().CompileProject(new EngineAuthor(new()).Engine(8).Snapshot);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var survey = AssemblyContactFinder.Find(result);
        Assert.Empty(survey.Undeclared);
        Assert.Equal(182, survey.Contacts.Count);
        Assert.Equal(81, survey.Contacts.Count(c => c.Status == AssemblyContactStatus.Touching));
        // Cam lobes on valves and coils on their seats are free-form: counted, never passed over in silence.
        Assert.True(survey.NotAnalysed.Values.Sum() > 1000);

        // The two more that are declared are valves off their seats at this crank angle.
        Assert.Equal(184, result.Ir!.Contacts.Count);
        var open = result.Ir.Contacts.Where(c => c.Status == AssemblyContactStatus.Open).ToArray();
        Assert.Equal(["EditableV8.Cylinders.C3.Cylinder.IntakeSeat", "EditableV8.Cylinders.C8.Cylinder.ExhaustSeat"], open.Select(c => c.Name).Order());
        Assert.All(open, c => Assert.Contains("9 mm apart", c.Note));

        // Round faces are short by the display chord error only.
        double Area(string name) => result.Ir.Contacts.Single(c => c.Name == name).AreaMm2;
        Assert.Equal(double.Pi * 22 * 22, Area("EditableV8.Crankshaft.FrontWebsToPins[Crankshaft.CrankWeb1A.TopFace, Crankshaft.Crankpin1.BottomFace]"), double.Pi * 22 * 22 * 2e-3);
    }
}
