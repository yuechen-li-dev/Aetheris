using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Web.Runtime;

public static partial class Program
{
    private static string StudySource(WebRequest request) =>
        request.Source is { Length: > 0 and <= 1_000_000 } source ? source
            : throw new WebRuntimeException("fea-source", "Use a self-contained Firmament study under one million characters.");

    // Return an editable copy. Never modify the CAD document or guess the subject of a multi-body study.
    private static object DraftFea(WebRequest request)
    {
        var source = StudySource(request);
        if (AssemblyAnalysisCompiler.IsAssemblyAnalysis(source)) throw new WebRuntimeException("fea-assembly","This study is of an assembly. Run aetheris fea in the CLI for it.");
        if (FirmamentAnalysisCompiler.IsAnalysisSource(source)) return new { source, generated = false };
        var document = FirmamentSyntaxParser.Parse(source).Document;
        var models = document.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Model").ToArray();
        if (models is not [{ Body: { } block }] ||
            block.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text is "Box" or "Compose")
                .ToArray() is not [{ Name: { } body }])
            throw new WebRuntimeException("fea-body","Choose a single Box or rectangular Compose plate with through openings, or open a study example.");
        var end = block.Span.Start + block.Span.Length - 1;
        if (end < 0 || end >= source.Length || source[end] != '}')
            throw new WebRuntimeException("fea-source","Finish the model declaration before preparing a study.");
        var study = $$"""

              Analysis LinearElastic LoadCase {
                body: {{body.Text}}
                material: Standard.Materials.Aluminum.6061_T6
                Fixed Root { region: {{body.Text}}.face(-X); components: [X, Y, Z] }
                Force Tip { region: {{body.Text}}.face(+X); vector: [0N, 0N, -10N] }
                results: [Displacement, Stress, ReactionForce]
                lattice: [16, 8, 3]
              }

            """;
        return new { source = source.Insert(end,study), generated = true };
    }

    private static object SolveFea(WebRequest request)
    {
        var source = StudySource(request);
        if (AssemblyAnalysisCompiler.IsAssemblyAnalysis(source)) throw new WebRuntimeException("fea-assembly","This study is of an assembly. Run aetheris fea in the CLI for it.");
        var compiled = FirmamentAnalysisCompiler.Compile(source, "study.firmament",
            resources: new Dictionary<string,FirmamentAnalysisResource>());
        if (compiled.Analysis?.Vibration is not null) throw new WebRuntimeException("fea-vibration","This is a Vibration. Use ring.");
        if (!compiled.IsSuccess || compiled.Analysis is not { } a)
            throw new WebRuntimeException("fea-setup",string.Join("\n",compiled.Diagnostics.Select(d=>d.Message).Distinct().Take(8)));
        if (a.Body.GeometrySource != AnalysisGeometrySourceKind.FirmamentNative ||
            a.Mode is not (AnalysisMode.ProductionSolid or AnalysisMode.LayeredPlate) ||
            FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document).Any(d => d.Type.Name.Text == "solid"))
            throw new WebRuntimeException("fea-geometry","Use a native Box or rectangular Compose plate. Use the CLI for STEP, legacy solids and shell studies.");
        if (a.Body.ContinuumRegion is Aetheris.FEA.Geometry.ImportedBrepAnalysisRegion)
            throw new WebRuntimeException("fea-geometry","The contour view draws boxes and plates with through openings. Run aetheris fea in the CLI for this solid.");
        var solid = a.Mode == AnalysisMode.ProductionSolid;
        // A solid study starts from a grid of its own. A Lattice in the source is the CLI's single-solve grid.
        if (solid) a = a with { Lattice = AdaptiveRefinement.StartingLattice(a.Body.ContinuumRegion, 100) };
        var grid = a.Lattice;
        if ((double)grid.CountX * grid.CountY * grid.CountZ > 4096 || a.Body.Openings.Count > 32)
            throw new WebRuntimeException("fea-size","Reduce the grid to 4096 cells or fewer and use at most 32 openings. Run larger studies in the CLI.");
        if (!a.RequestedFields.Contains(AnalysisResultField.Displacement) && !a.RequestedFields.Contains(AnalysisResultField.Stress))
            throw new WebRuntimeException("fea-field","Request Displacement or Stress in results to display a contour.");
        var layered = a.Mode == AnalysisMode.LayeredPlate;
        // One browser thread: fewer unknowns than the CLI allows, and a study that runs out of them says so.
        var study = solid ? AdaptiveRefinement.Run(a,new MechanicsSolveOptions(CellOrder:SolidCellOrder.Quadratic),new(MaximumCycles:4,DegreeOfFreedomBudget:9_000)) : null;
        var result = study?.Final ?? LinearElasticSolver.Solve(a,new MechanicsSolveOptions(CutCellQuadraturePerAxis:6,
            RelativeResidualTolerance:layered ? 1e-8 : 1e-9, MaximumIterations:layered ? 15000 : null));
        var peak = result.PeakClearOfSupports ?? result.RecoveredPeakStress;
        var messages = compiled.Diagnostics.Concat(result.Diagnostics).Where(d=>d.Severity!=AnalysisDiagnosticSeverity.Info)
            .Select(d=>d.Message).Distinct().ToArray();
        if (!result.IsSuccess || !result.Solver.Converged)
            throw new WebRuntimeException("fea-solve",messages.Length > 0 ? string.Join("\n",messages) :
                "The solve did not converge. Check supports, loading and grid resolution.");
        var b = a.Body.ContinuumRegion.Bounds;
        double[] Position(Point3D p) => [(p.X-b.Min.X)*1000,(p.Y-b.Min.Y)*1000,(p.Z-b.Min.Z)*1000];
        static double[] Vector(Vector3D v) => [v.X,v.Y,v.Z];
        return new
        {
            analysis = a.Id, body = a.Body.Id, mode = a.Mode.ToString(), material = a.Materials[0].Id,
            size = Position(b.Max), grid = new[] { grid.CountX, grid.CountY, grid.CountZ },
            supports = a.Constraints.Select(c=>c.Region.Path).ToArray(),
            loads = a.Loads.Select(l=>l.Region.Path).ToArray(),
            applied = Vector(result.Equilibrium.AppliedForceNewton), reaction = Vector(result.Equilibrium.ReactionForceNewton),
            residualN = result.Equilibrium.ResidualNewton.Length, result.Solver.Iterations, messages,
            study = study is null ? null : new { study.Status, study.StopReason, error = study.PeakErrorEstimate, cycles = study.Cycles.Count,
                unknowns = result.System.DegreesOfFreedom },
            peak = peak is null ? null : new { mpa = peak.VonMisesPascal/1e6, at = Position(peak.Position),
                supportsMpa = result.RecoveredPeakStress is { } any && any.VonMisesPascal > peak.VonMisesPascal ? any.VonMisesPascal/1e6 : (double?)null,
                clearance = study is null ? 0 : 1000*AdaptiveRefinement.SupportClearance(a) },
            maximumDisplacement = 1000*result.MaximumDisplacementMeters,
            openings = a.Body.Openings.Select(o => new { center = Position(o.Center), radius = 1000*o.Radius,
                spine = new[] { 1000*o.HalfSpine.X, 1000*o.HalfSpine.Y } }).ToArray(),
            // Coordinates and translations in mm. Keep solver sites separate: never pair nodes with cell numbers.
            displacement = result.Displacements.Where(n => !solid || a.Body.ContinuumRegion.Contains(n.Position)).Select(n => (double[])[..Position(n.Position),
                n.DisplacementMeters.X*1000,n.DisplacementMeters.Y*1000,n.DisplacementMeters.Z*1000]).ToArray(),
            // Cell centres never reach a surface, where the stress is largest, so the resolved peak is a site of its own.
            stress = (result.StressFields ?? []).Select(c => (double[])[..Position(c.Position),c.VonMisesPascal/1e6])
                .Concat(peak is null || study is null ? [] : [[..Position(peak.Position),peak.VonMisesPascal/1e6]]).ToArray()
        };
    }
}
