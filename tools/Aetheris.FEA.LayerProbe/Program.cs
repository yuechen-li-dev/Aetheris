using System.Diagnostics;
using System.Globalization;
using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Continuum.Lattice;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Contains("--bore-trace")) { BoreTrace.Run(args); return; }
if (args.Contains("--enrich")) { Perforated.EnrichStudy(args); return; }
if (args.Contains("--samples")) { Perforated.SampleStudy(); return; }
if (args.Contains("--section")) { Perforated.SectionStudy(args); return; }
if (args.Contains("--adaptive")) { Perforated.AdaptiveStudy(args); return; }
if (args.Contains("--rim")) { Perforated.RimStudy(args); return; }
if (args.Contains("--perforated")) { Perforated.Run(args); return; }
LayerStrip.Run();
Checks.Run();
if (args.Contains("--checks")) return;
bool full=args.Contains("--full");
var output = "artifacts/local/layer-probe";
Directory.CreateDirectory(output);
int failures=0;
using var log = File.CreateText(Path.Combine(output,full?"full.csv":"quick.csv"));
log.AutoFlush = true;
Emit("ratio,method,dof,iterations,relativeResidual,tip_um,error_vs_EB_pct,median_ms,pcg_ms,cutCells,cutLeaves");
void Emit(string line) { Console.WriteLine(line); log.WriteLine(line); }

LinearElasticAnalysisIr Compile(string name, double mm, double force, bool solid)
{
    var path = Path.GetFullPath($"fixtures/Canonical/FEA/ExperimentalShell/{name}.firmament");
    var src = File.ReadAllText(path).Replace("Thickness: 2mm", $"Thickness: {mm}mm").Replace("20mm, 2mm]", $"20mm, {mm}mm]").Replace("-10N",$"{-force}N");
    if (solid)
    {
        string[] shellSettings = ["Mode:", "Thickness:", "MasterGrid:", "Order:", "AlphaFictitious:", "MaxSubdivisionDepth:"];
        src = string.Join("\n", src.Split('\n').Where(s => !shellSettings.Any(k => s.TrimStart().StartsWith(k))));
    }
    var compiled = FirmamentAnalysisCompiler.Compile(src, path, Path.GetDirectoryName(path));
    if (!compiled.IsSuccess) throw new Exception(string.Join(" / ",compiled.Diagnostics.Select(d=>d.Message)));
    return compiled.Analysis!;
}

void Time(int ratio, string method, double reference, Func<Sample> solve)
{
    var first = solve(); // warm JIT, also keep refusals visible
    if (!first.Success)
    {
        Emit($"{ratio},{method},{first.Dof},{first.Iterations},FAILED,,,,,,");
        failures++;
        return;
    }
    var runs = new List<(double Ms,Sample Result)>();
    for (int i=0; i<3; i++)
    {
        var start = Stopwatch.GetTimestamp();
        var trial = solve();
        runs.Add((Stopwatch.GetElapsedTime(start).TotalMilliseconds,trial));
        if (!trial.Success || !double.IsFinite(trial.W) || trial.W <= 0 ||
            Math.Abs(trial.W/first.W-1)>1e-8) throw new Exception("Invalid or inconsistent replicate");
    }
    var (ms,r) = runs.OrderBy(x=>x.Ms).ElementAt(1);
    Emit($"{ratio},{method},{r.Dof},{r.Iterations},{r.Residual:G4},{r.W*1e6:F6},{100*(r.W/reference-1):F5},{ms:F4},{r.Pcg:F4},{r.Cuts},{r.Leaves}");
}

foreach (var ratio in new[]{10,50,100,200})
{
    double mm = 100.0 / ratio;
    double force = .8 * Math.Pow(mm/2,4); // hold EB deflection at 5% of thickness
    var native = Compile("native-flat-cantilever",mm,force,false);
    var solid = Compile("flat-cantilever",mm,force,true);
    var patch = native.MidsurfacePatchGraph!.Patches.Single();
    var bounds = patch.ParameterDomain.Bounds;
    double length = bounds.Max.X-bounds.Min.X, width = bounds.Max.Y-bounds.Min.Y;
    var material = native.Materials.Single();
    double e = material.YoungsModulusPascal, nu = material.PoissonRatio, h = patch.ThicknessMeters;
    // This runner consumes the pinned rectangular witness only. Never fill a general panel's bounds.
    if (patch.Kind!=MidsurfacePatchKind.PlanarPanel || patch.OpeningCount!=0 ||
        Math.Abs(length-.1)+Math.Abs(width-.02)+Math.Abs(h-mm*.001)>1e-12 ||
        !native.Constraints.Single().Region.Path.EndsWith("r-min") ||
        !native.Loads.Single().Region.Path.EndsWith("r-max") ||
        Math.Abs(patch.SurfaceMap.MaterialNormal.Z-1)>1e-10 ||
        Math.Abs(solid.Body.ContinuumRegion.Bounds.Max.Z-solid.Body.ContinuumRegion.Bounds.Min.Z-h)>1e-12 ||
        Math.Abs(native.Loads.Single().VectorSi.Z+force)>1e-10 ||
        Math.Abs(solid.Loads.Single().VectorSi.Z+force)>1e-10 ||
        solid.Materials.Single().YoungsModulusPascal!=e || solid.Materials.Single().PoissonRatio!=nu)
        throw new Exception("Witness assumptions changed");
    if (ratio==10) Console.WriteLine($"E={e} Pa nu={nu} {patch.SurfaceMap.MaterialNormal}");

    var eb = 4*force*Math.Pow(length,3)/(e*width*Math.Pow(h,3));
    Sample Existing(LinearElasticAnalysisIr ir)
    {
        var r = LinearElasticSolver.Solve(ir,new(RelativeResidualTolerance:1e-8,MaximumIterations:10000));
        if (!r.IsSuccess) Console.Error.WriteLine(string.Join(" ",r.Diagnostics.Select(d=>d.Code)));
        var s = r.Solver;
        return new(r.IsSuccess,r.System.DegreesOfFreedom,s.Iterations,s.FinalResidual/s.InitialResidual,
            2*(r.StrainEnergy?.AlgebraicJoule ?? double.NaN)/force,s.Runtime.TotalMilliseconds,r.ExperimentalShell?.CutCells ?? r.System.CutCells,r.ExperimentalShell?.CutSubcellCount ?? 0);
    }
    foreach (int layers in new[]{1,2,4})
    {
        var ir = solid with { Lattice = new LatticeSpec(solid.Body.ContinuumRegion.Bounds, 12, 3, layers) };
        Time(ratio,$"solid12x3x{layers}",eb,()=>Existing(ir));
    }
    if (full) Time(ratio,"X1-4x1-p3",eb,()=>Existing(native));
    // Same full 3D operator. Depth zero is only an experimental control on this untrimmed rectangle.
    var plain = native with { ExperimentalShell=native.ExperimentalShell! with { MaxSubdivisionDepth=0 } };
    Time(ratio,"X1-depth0",eb,()=>Existing(plain));
    var stack = new[]{Ply.Iso(h,e,nu)};
    foreach (var (n,m,project) in new[]{(12,3,false),(4,1,true),(12,3,true),(24,6,true)})
        Time(ratio,$"{(project?"projected":"raw")}{n}x{m}",eb,
            ()=>Plate.Solve(length,width,n,m,stack,force,project).Sample);
    var split=Enumerable.Repeat(Ply.Iso(h/8,e,nu),8).ToArray();
    Time(ratio,"projected12x3-8ply",eb,()=>Plate.Solve(length,width,12,3,split,force).Sample);
}

if (failures>0) throw new Exception($"{failures} benchmark solves failed; see CSV.");

internal record Sample(bool Success, int Dof, int Iterations, double Residual, double W, double Pcg, int Cuts=0, int Leaves=0);

