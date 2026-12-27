using System.Text.Json;
using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;
using Inv = System.FormattableString;

namespace Aetheris.CLI;

/// <summary><c>aetheris fea</c> on an Assembly that holds an Analysis: results per part and per contact.</summary>
internal static class AssemblyFeaCommand
{
    public static int Run(AssemblyAnalysisCompilation compiled, bool adapt, SolidCellOrder cells, AdaptiveRefinementOptions limits, string? sourceHash,
        FeaPackage? package, bool json, TextWriter stdout, TextWriter stderr)
    {
        var analysis = compiled.Analysis!;
        var options = new MechanicsSolveOptions(CellOrder: cells, CutCellQuadraturePerAxis: 4, RelativeResidualTolerance: 1e-9);
        var result = AssemblyAnalysisSolver.Solve(analysis, adapt, options, limits);
        var notes = compiled.Diagnostics.Concat(result.Diagnostics).DistinctBy(d => (d.Code, d.Message)).ToArray();
        var diagnostics = notes.Select(d => new { d.Code, d.Message, severity = d.Severity.ToString() }).ToArray();
        if (!result.IsSuccess)
        {
            if (json) stdout.WriteLine(JsonSerializer.Serialize(new { command = "fea", success = false, sourceSha256 = sourceHash, diagnostics }, CliRunner.JsonOptions));
            else foreach (var d in notes) stderr.WriteLine($"{d.Code}: {d.Message}");
            return 1;
        }
        var bodies = analysis.Bodies.Zip(result.Bodies, (body, solved) => new
        {
            body.Name, body.Parts, material = body.Analysis.Materials[0], degreesOfFreedom = solved.System.DegreesOfFreedom,
            lattice = new { body.Analysis.Lattice.CountX, body.Analysis.Lattice.CountY, body.Analysis.Lattice.CountZ },
            maximumDisplacementMeters = analysis.RequestedFields.Contains(AnalysisResultField.Displacement) ? solved.MaximumDisplacementMeters : (double?)null,
            // Beside a rigid restraint or a bonded contact the stress has no finite value.
            peak = analysis.RequestedFields.Contains(AnalysisResultField.Stress) ? solved.PeakClearOfSupports : null,
            peakAnywhere = analysis.RequestedFields.Contains(AnalysisResultField.Stress) ? solved.RecoveredPeakStress : null,
            stressClearanceMeters = AdaptiveRefinement.SupportClearance(body.Analysis), solved.Reactions, solved.Equilibrium,
        }).ToArray();
        var contacts = analysis.Contacts.Select(contact => new { contact.Contact, contact.Kind, contact.A, contact.B, contact.Idealization, contact.Rigid, force = result.Contacts.FirstOrDefault(c => c.Name == contact.Contact) }).ToArray();
        var report = new
        {
            command = "fea", success = true, sourceSha256 = sourceHash, responseStatus = result.Study?.Status ?? "solved-unqualified", diagnostics,
            analysis = new { analysis.Id, kind = "LinearStaticElasticity", mode = "Assembly", pose = analysis.Pose, requestedResults = analysis.RequestedFields.Order().Select(f => f.ToString()) },
            adaptive = result.Study, bodies, contacts, holds = result.Holds, result.Bodies[0].Solver, cells = cells.ToString(),
        };
        if (package is not null)
        {
            package.Write("analysis-ir.json", JsonSerializer.Serialize(new { report.analysis, bodies = analysis.Bodies.Select(b => new { b.Name, b.Parts, b.Analysis.Constraints, b.Analysis.Loads, b.Analysis.Materials }), contacts = analysis.Contacts, holds = analysis.Holds.Select(h => new { h.Name, h.Joint, h.Family, h.Moved, h.Axis }) }, CliRunner.JsonOptions));
            package.Write("native-results.json", JsonSerializer.Serialize(report, CliRunner.JsonOptions));
            package.Complete("Assembly", null, new { cells = cells.ToString(), adapt, limits.MaximumLevel, limits.DegreeOfFreedomBudget });
        }
        if (json) { stdout.WriteLine(JsonSerializer.Serialize(report, CliRunner.JsonOptions)); return 0; }

        foreach (var d in notes) stderr.WriteLine($"{d.Code}: {d.Message}");
        if (analysis.Pose is { } pose) stdout.WriteLine(Inv.Invariant($"The parts stand as at {pose.Seconds:0.######} s of {pose.Motion}."));
        if (result.Study is { } study)
        {
            stdout.WriteLine($"{cells} cells, refined where the stress is least resolved.");
            stdout.WriteLine("cycle  dof      peak von Mises      strain energy  error est.  refined");
            foreach (var c in study.Cycles) stdout.WriteLine(Inv.Invariant($"{c.Cycle,5}  {c.DegreesOfFreedom,7}  {c.PeakVonMisesPascal / 1e6,10:F3} MPa  {c.StrainEnergyJoule,13:E4} J  {c.RelativeErrorEstimate,9:P1}  {c.Refined,7}"));
            stdout.WriteLine($"{study.Status}: {study.StopReason}");
        }
        var wide = Math.Max(4, bodies.Max(b => b.Name.Length));
        stdout.WriteLine(); stdout.WriteLine($"{"part".PadRight(wide)}  peak von Mises  at (mm)                     largest move");
        foreach (var b in bodies)
        {
            var at = b.peak?.Position; var where = at is { } p ? Inv.Invariant($"({p.X * 1000:F1}, {p.Y * 1000:F1}, {p.Z * 1000:F1})") : "-";
            stdout.WriteLine(Inv.Invariant($"{b.Name.PadRight(wide)}  {(b.peak is { } s ? Inv.Invariant($"{s.VonMisesPascal / 1e6:F2} MPa") : "-"),14}  {where,-26}  {(b.maximumDisplacementMeters is { } u ? Inv.Invariant($"{u * 1000:G4} mm") : "-")}")
                + (b.Parts.Count > 1 ? $"  one piece: {string.Join(", ", b.Parts)}" : ""));
        }
        stdout.WriteLine("Peaks leave out one starting cell around rigid restraints and contacts that pass force, where the stress has no finite value.");
        if (contacts.Length > 0)
        {
            wide = Math.Max(7, contacts.Max(c => c.Contact.Length)); stdout.WriteLine(); stdout.WriteLine($"{"contact".PadRight(wide)}  {"kind",-8}  {"taken as",-14}  along       across      moment about its centre");
            foreach (var c in contacts)
                stdout.WriteLine($"{c.Contact.PadRight(wide)}  {c.Kind,-8}  {Said(c.Idealization) + (c.Rigid is null ? "" : ", rigid"),-14}  " + (c.force is { } f ? Inv.Invariant($"{Newton(f.AlongNewton),-10}  {Newton(f.AcrossNewton),-10}  {f.MomentNewtonMeters.Length:0.###} N m") : "no force"));
        }
        foreach (var h in result.Holds)
            stdout.WriteLine($"{h.Name} holds {h.Joint} with " + string.Join(" and ", new[] { h.ForceNewton is { } push ? Inv.Invariant($"{push:0.##} N") : null, h.MomentNewtonMeters is { } turn ? Inv.Invariant($"{turn:0.####} N m") : null }.Where(x => x is not null))
                + Inv.Invariant($" on {h.Moved} {(h.MomentNewtonMeters is null ? "along" : "about")} ({h.Axis.X:0.###}, {h.Axis.Y:0.###}, {h.Axis.Z:0.###})"));
        foreach (var b in bodies) foreach (var r in b.Reactions)
            stdout.WriteLine(Inv.Invariant($"{r.ConstraintId} holds {b.Name} with ({Tidy(r.ForceNewton.X)}, {Tidy(r.ForceNewton.Y)}, {Tidy(r.ForceNewton.Z)}) N"));
        stdout.WriteLine($"{analysis.Id}: {report.responseStatus}" + (result.Study?.PeakErrorEstimate is { } error ? Inv.Invariant($"; estimated error of the peak {error * 100:0.0}%") : ""));
        return 0;

        static string Said(string idealization) => idealization switch { "OnePiece" => "one piece", _ => idealization.ToLowerInvariant() };
        static double Tidy(double n) => Math.Round(n, 2) + 0d;
        static string Newton(double n) => Inv.Invariant($"{(Math.Abs(n) < 5e-3 ? 0 : n):0.##} N");
    }
}
