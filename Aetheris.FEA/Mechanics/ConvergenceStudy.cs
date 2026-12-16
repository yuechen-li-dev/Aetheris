using Aetheris.Continuum.Lattice;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

public sealed record StudySettings(IReadOnlyList<DisplacementProbe> Probes, int MaxRefinements=2,
    double GlobalTolerance=.02, double StressTolerance=.05);
public sealed record StudyRun(string Kind, int X, int Y, int Z, int? RimSplits, int Dof, string? Issue,
    IReadOnlyList<Measurement> Measurements);
public sealed record QuantityDecision(string Name, string Unit, double? Value, Point3D? PositionMeters, string Status,
    double Tolerance, double? PreviousChange, double? LastChange, double? Sensitivity, string Reason);
public sealed record ConvergenceStudy(StudySettings Settings, IReadOnlyList<StudyRun> Runs,
    IReadOnlyList<QuantityDecision> Quantities, string StopReason)
{
    public static (LinearElasticAnalysisResult Response,ConvergenceStudy? Study) Solve(
        LinearElasticAnalysisIr analysis, MechanicsSolveOptions options, StudySettings settings)
    {
        if(settings.MaxRefinements is <2 or >4 ||
            !(settings.GlobalTolerance>0 && settings.GlobalTolerance<1 && settings.StressTolerance>0 && settings.StressTolerance<1) ||
            options.DomainTransform!=null || settings.Probes.Any(p=>string.IsNullOrWhiteSpace(p.Name) ||
                !Enum.IsDefined(p.Axis) || !double.IsFinite(AnalysisChecks.Arm(p.PositionMeters).Length)) ||
            settings.Probes.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=settings.Probes.Count)
            throw new ArgumentException("Use distinct finite probes, tolerances between 0 and 1, two to four refinements and the unrotated analysis frame.");
        options=options with {Probes=settings.Probes};
        var basis=LinearElasticSolver.Solve(analysis,options);
        if(!basis.IsSuccess) return (basis,null);
        var runs=new List<StudyRun>();
        var sequence=new List<StudyRun>();
        var first=Record(analysis,basis,"base");
        sequence.Add(first);
        var names=first.Measurements.Select(m=>m.Name).ToHashSet(StringComparer.Ordinal);
        var current=analysis;
        StudyRun? sensitivity=null;
        string stop="Refinement limit reached.";
        for(int level=1;level<=settings.MaxRefinements && sequence[^1].Issue==null;level++)
        {
            var next=Grid(current,false);
            if(next==null) { stop="Grid budget reached. Reduce the starting grid or use a more suitable formulation."; break; }
            var response=LinearElasticSolver.Solve(next,options);
            // If simultaneous local and global growth exceeds the leaf budget, still refine
            // both in-plane axes at the previous rim depth. Never retry a physical refusal.
            bool retainedDepth=false;
            if(current.LayeredPlate is { } old && next.LayeredPlate is { } finer && finer.RimSplits>old.RimSplits &&
                response.Diagnostics.Any(d=>d.Code=="layered-grid-budget"))
            {
                next=next with { LayeredPlate=finer with { RimSplits=old.RimSplits } };
                response=LinearElasticSolver.Solve(next,options);
                retainedDepth=true;
            }
            current=next;
            sensitivity=null;
            var run=Record(current,response,retainedDepth?"refinement (rim depth retained at leaf budget)":"refinement");
            sequence.Add(run);
            if(run.Issue!=null || level<2) continue;
            bool shifted=current.Mode==AnalysisMode.LayeredPlate;
            var check=Grid(current,true);
            if(check==null) { stop="Sensitivity grid exceeds the study budget."; break; }
            sensitivity=Record(check,LinearElasticSolver.Solve(check,options with {ShiftPlateGrid=shifted}),
                shifted?"interior shift (+0.37, -0.29) cells":"alternate grid (+1 cell per axis)");
            if(sensitivity.Issue!=null) break;
            if(Decisions().All(q=>q.Status=="converged" ||
                sequence[^1].Measurements.Any(m=>m.Name==q.Name && m.Limitation!=null && (m.Value==null || m.Name is "maxVonMises" or "yieldFactor"))))
            {
                stop="All testable quantities met the refinement and sensitivity limits.";
                break;
            }
        }
        stop=runs.LastOrDefault(r=>r.Issue!=null)?.Issue??stop;
        return (basis,new(settings,runs,Decisions(),stop));

        StudyRun Record(LinearElasticAnalysisIr a,LinearElasticAnalysisResult result,string kind)
        {
            var grid=a.Lattice;
            var diagnostic=result.Diagnostics.FirstOrDefault(d=>d.Severity==AnalysisDiagnosticSeverity.Error ||
                d.Code is "fea-large-displacement" or "fea-moment-imbalance");
            string? issue=diagnostic!=null?$"{diagnostic.Code} · {diagnostic.Message}":
                !result.IsSuccess || !result.Solver.Converged?"Solve did not converge.":null;
            var measurements=result.IsSuccess?EngineeringMeasurements.Read(a,result,settings.Probes):[];
            if(measurements.Any(m=>m.Name.StartsWith("yieldFactor.",StringComparison.Ordinal) && m.Value<1))
                issue??="A stress probe exceeds catalog yield. Review the load and linear-elastic assumption.";
            var row=new StudyRun(kind,grid.CountX,grid.CountY,grid.CountZ,a.LayeredPlate?.RimSplits,result.System.DegreesOfFreedom,issue,measurements);
            runs.Add(row);
            return row;
        }

        QuantityDecision[] Decisions()
        {
            var issue=runs.FirstOrDefault(r=>r.Issue!=null)?.Issue;
            return names.Order(StringComparer.Ordinal).Select(name=>
            {
                Measurement? Find(StudyRun? run)=>run?.Measurements.SingleOrDefault(m=>m.Name==name);
                var final=Find(sequence[^1]);
                var description=final??Find(first)!;
                double limit=description.Local?settings.StressTolerance:settings.GlobalTolerance;
                double? Change(Measurement? a,Measurement? b)
                {
                    if(a?.Value is not double x || b?.Value is not double y || !double.IsFinite(x+y)) return null;
                    double floor=description.Unit switch { "N"=>1e-5,"N m"=>1e-7,"Pa"=>1e-3,"m"=>1e-12,_=>1e-14 };
                    return Math.Abs(x-y)/Math.Max(Math.Abs(y),floor);
                }
                var prior=sequence.Count>=3?Change(Find(sequence[^3]),Find(sequence[^2])):null;
                var last=sequence.Count>=2?Change(Find(sequence[^2]),final):null;
                var alternate=Change(Find(sensitivity),final);
                string? why=issue??description.Limitation;
                if(name.StartsWith("recovered.",StringComparison.Ordinal))
                {
                    // The global and local discretizations can agree individually
                    // while consuming the same tolerance several times. Screen
                    // their combined variation, not an estimated true error.
                    foreach(var run in sequence.TakeLast(3).Append(sensitivity))
                    {
                        var sample=Find(run);
                        why??=sample?.Limitation;
                        if(sample?.RecoveryChange is not double mesh || sample.TransferChange is not double trace ||
                            !double.IsFinite(mesh+trace) || mesh+trace>limit)
                            why??="Local ring mesh or displacement transfer is unresolved. Refine the solid grid.";
                    }
                    if(prior+last+alternate+final?.RecoveryChange+final?.TransferChange>limit)
                        why??="Combined refinement, grid, ring and transfer changes exceed tolerance. Refine the solid grid.";
                }
                if(description.Local && name!="rimPeak" && final?.PositionMeters is { } p &&
                    sequence.TakeLast(3).Append(sensitivity).Any(r=>Find(r)?.PositionMeters is { } here && (here-p).Length>1e-12))
                    why??="The physical measurement station moved between grids.";
                if(why==null && (prior==null || last==null || alternate==null))
                    why="Need two refinements and an independent grid comparison at this location. "+stop;
                if(why==null && (prior>limit || last>limit || alternate>limit))
                    why="Refinement or grid sensitivity exceeds the limit. Refine this quantity before relying on it.";
                return new QuantityDecision(name,description.Unit,final?.Value,final?.PositionMeters,
                    why==null?"converged":"unresolved",limit,prior,last,alternate,
                    why??"Two successive changes and grid sensitivity are within tolerance for this formulation.");
            }).ToArray();
        }
    }

    static LinearElasticAnalysisIr? Grid(LinearElasticAnalysisIr a,bool alternate)
    {
        if(alternate && a.LayeredPlate!=null) return a;
        var perforated=a.LayeredPlate!=null && a.Body.ContinuumRegion is Aetheris.Continuum.Regions.Analytic.BlockWithCylindricalHoleRegion or Geometry.PerforatedStock;
        long Next(int n)=>alternate?n+1L:perforated?n+(n+3L)/4:n+(n+1L)/2;
        long x=Next(a.Lattice.CountX), y=Next(a.Lattice.CountY), z=a.Mode==AnalysisMode.ProductionSolid?Next(a.Lattice.CountZ):1;
        int limit=a.Mode switch { AnalysisMode.LayeredPlate=>4096, AnalysisMode.ExperimentalShell=>256, _=>32000 };
        if(x>limit || y>limit || z>limit || x*y*z>limit) return null;
        return a with
        {
            Lattice=new LatticeSpec(a.Lattice.Bounds,(int)x,(int)y,(int)z),
            LayeredPlate=a.LayeredPlate is { } plate?plate with {Along=(int)x,Across=(int)y,
                RimSplits=perforated
                    ?Math.Min(plate.RimSplits+1,4):plate.RimSplits}:null,
            ExperimentalShell=a.ExperimentalShell is { } shell?shell with {MasterCellsR=(int)x,MasterCellsS=(int)y}:null
        };
    }
}
