using System.Text;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.Compare;

namespace Aetheris.Web.Runtime;

public static partial class Program
{
    private sealed record WebRevision(string Name, string Step);

    /// <summary>What changed between two STEP files of a part, with a display mesh of each whose face ids the changes name.</summary>
    private static object CompareParts(WebRequest request)
    {
        if (request.Revisions is not [{ } older, { } newer]) throw new WebRuntimeException("compare-sides", "Comparing needs two parts: the older, then the newer.");
        var notes = new List<string>();
        RevisionSide Read(WebRevision side)
        {
            if (string.IsNullOrWhiteSpace(side.Step) || Encoding.UTF8.GetByteCount(side.Step) > LocalWorkspaceLimit)
                throw new WebRuntimeException("compare-size", $"{side.Name}: choose a nonempty STEP file up to 64 MiB.");
            var body = Step242Importer.ImportBody(side.Step);
            if (!body.IsSuccess) throw new WebRuntimeException("compare-import", $"{side.Name}: {string.Join(" ", body.Diagnostics.Take(3).Select(d => d.Message))}");
            var stated = Step242SemanticPmiInspector.Inspect(side.Step);
            if (!stated.Success) notes.Add($"The tolerances of {side.Name} could not be read, so they are not compared.");
            return new(side.Name, body.Value, stated.Success ? stated.Items : []);
        }
        var (before, after) = (Read(older), Read(newer));
        var report = PartRevisionCompare.Compare(before, after)
            ?? throw new WebRuntimeException("compare-unreadable", "One of the parts could not be meshed, so nothing was compared.");
        report = report with { Notes = [.. report.Notes, .. notes] };
        AssemblyDisplayMeshDefinition Mesh(string id, RevisionSide side) => AssemblyDisplayMeshExporter.PreparePartialStepPreview(id, side.Body, TimeSpan.FromSeconds(30));
        static string[] Faces(IReadOnlyList<int> ids) => ids.Select(id => $"face:{id}").ToArray();
        return new
        {
            report.Before, report.After, report.Same, report.UnchangedFaces, report.RetrimmedFaces, report.UnchangedRequirements, report.Shift, report.Tolerance, report.Notes,
            changes = report.Changes.Select(c => new { c.Id, subject = c.Subject.ToString(), kind = c.Kind.ToString(), c.Feature, c.Summary, before = c.Before, after = c.After,
                facesBefore = Faces(c.FacesBefore), facesAfter = Faces(c.FacesAfter), c.At }).ToArray(),
            patch = PartRevisionCompare.Patch(report),
            mesh = new AssemblyDisplayMeshDocument("aetheris/assembly-display-mesh/1", "comparison", "mm", [Mesh("before", before), Mesh("after", after)], [])
        };
    }
}
