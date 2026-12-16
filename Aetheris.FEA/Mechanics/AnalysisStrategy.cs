using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Judgment;

namespace Aetheris.FEA.Mechanics;

public sealed record StrategyCandidate(string Mode, double? Utility, string Reason);
public sealed record AnalysisStrategy(string AuthoredMode, string SelectedMode, IReadOnlyList<StrategyCandidate> Candidates)
{
    // A change in kinematics requires explicit consent. Never invent a midsurface or project an off-axis load.
    public static (LinearElasticAnalysisIr Analysis, AnalysisStrategy Decision) Select(LinearElasticAnalysisIr input, bool allowPlate)
    {
        var bounds=input.Body.ContinuumRegion.Bounds;
        var size=bounds.Max-bounds.Min;
        var alternatives=new List<(LinearElasticAnalysisIr Model,StrategyCandidate Info)>();
        void Add(LinearElasticAnalysisIr model,AnalysisMode mode,double score,string reason,string? refusal)
        {
            alternatives.Add((model,new(mode.ToString(),refusal==null?score:null,refusal??reason)));
        }
        Add(input,AnalysisMode.ProductionSolid,.7,"Retain the three-dimensional solid and its boundary conditions.",
            input.Mode==AnalysisMode.ProductionSolid?null:"Do not reinterpret a declared shell or plate as solid stock.");
        Add(input,AnalysisMode.ExperimentalShell,1,"Use the explicitly bound thin-wall map and supports.",
            input.Mode==AnalysisMode.ExperimentalShell?null:"A shell requires an authored map and shell boundary conditions.");

        var plate=input;
        string? reject=null;
        if(input.Mode!=AnalysisMode.LayeredPlate)
        {
            if(input.Mode!=AnalysisMode.ProductionSolid) reject="Keep the declared shell geometry.";
            else if(!allowPlate) reject="Automatic change to plate kinematics was not enabled.";
            else if(size.Z>.1*Math.Min(size.X,size.Y)) reject="Thickness exceeds 10% of the smaller in-plane span.";
            else
            {
                plate=input with {Mode=AnalysisMode.LayeredPlate,LayeredPlate=new(size.Z,20,8,5,2),Lattice=new(bounds,20,8,1)};
                reject=AnalysisIrValidator.Validate(plate).FirstOrDefault(d=>d.Severity==AnalysisDiagnosticSeverity.Error)?.Message;
            }
        }
        Add(plate,AnalysisMode.LayeredPlate,1,input.Mode==AnalysisMode.LayeredPlate?"Use the declared plate.":
            "Thin XY stock, one fully clamped edge and transverse loading on the opposite edge. Plate rotations are clamped.",reject);

        var choices=alternatives.Select(a=>a.Info).ToArray();
        var candidates=choices.Select((c,i)=>new JudgmentCandidate<LinearElasticAnalysisIr>(c.Mode,
            _=>c.Utility.HasValue,_=>c.Utility.GetValueOrDefault(),_=>c.Reason,i)).ToArray();
        var winner=new JudgmentEngine<LinearElasticAnalysisIr>().Evaluate(input,candidates).Selection!.Value.Candidate.Name;
        return (alternatives.Single(x=>x.Info.Mode==winner).Model,new(input.Mode.ToString(),winner,choices));
    }
}
