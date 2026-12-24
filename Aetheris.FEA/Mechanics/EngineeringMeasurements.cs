using Aetheris.Continuum.Regions.Analytic;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

public sealed record DisplacementProbe(string Name, Point3D PositionMeters, DisplacementComponent Axis);
public sealed record Measurement(string Name, string Unit, double? Value, string Method,
    Point3D? PositionMeters=null, string? Limitation=null, bool Local=false,
    double? RecoveryChange=null, double? TransferChange=null);

internal static class EngineeringMeasurements
{
    internal static IReadOnlyList<Measurement> Read(LinearElasticAnalysisIr a, LinearElasticAnalysisResult r,
        IReadOnlyList<DisplacementProbe> probes)
    {
        var output=new List<Measurement>();
        bool Wants(AnalysisResultField field)=>a.RequestedFields.Contains(field);
        var bounds=a.Body.ContinuumRegion.Bounds;
        var mid=bounds.Min+(bounds.Max-bounds.Min)*.5;
        var single=r.BoundaryLoads is { Count:1 } && !(a.BodyForces?.Any()??false)
            && a.Constraints.All(c=>c.ValueMeters.Length==0 && c.FoundationPascalPerMeter==null);
        var load=single?r.BoundaryLoads![0]:null;
        var force=load?.ExpectedResultant??Vector3D.Zero;
        bool uniform=single && force.Length>0 && a.Loads[0].Kind is not (BoundaryLoadKind.Pressure or BoundaryLoadKind.Bearing or BoundaryLoadKind.Moment);
        if(Wants(AnalysisResultField.Displacement))
        {
            if(r.Displacements.Count>0)
            {
                var node=r.Displacements.MaxBy(d=>d.DisplacementMeters.Length)!;
                var max=r.LargestDisplacement??new LargestDisplacement(node.Position,node.DisplacementMeters);
                output.Add(new("maxDisplacement","m",max.DisplacementMeters.Length,
                    r.LargestDisplacement is null?"Largest reported nodal magnitude. Location can move.":"Largest magnitude in the material. Location can move.",max.Position));
            }
            if(uniform && r.StrainEnergy is { } energy && a.Mode!=AnalysisMode.ExperimentalShell)
            {
                var axis=force/force.Length;
                output.Add(new("meanTravel","m",2*energy.AlgebraicJoule/force.Length,
                    $"Work-conjugate mean along {axis} on {load!.RegionPath}. Single uniform load and zero supports.",
                    Limitation:r.NumericalLowering?.BoundaryEnforcements.Any(e=>e.Enforcement==BoundaryEnforcementKind.SymmetricNitsche)==true
                        ?"Volume energy excludes weak boundary terms. Use a displacement probe.":null));
            }
            if(r.LayeredPlate?.MeanTipDisplacementMeters is double z)
                output.Add(new("tipZ","m",z,"Signed mean Z displacement of the loaded edge."));
        }
        var yieldStrength=a.Materials.Single().YieldStrengthPascal;
        for(int i=0;i<probes.Count;i++)
        {
            var p=probes[i];
            var value=r.ProbeValues.ElementAtOrDefault(i);
            output.Add(new("probe."+p.Name,"m",value,$"Signed {p.Axis} displacement from element shape functions.",
                p.PositionMeters,value.HasValue?null:"Pick material in the solid or the plate midsurface. Shell point interpolation is unavailable."));
            if(a.Mode==AnalysisMode.ProductionSolid && Wants(AnalysisResultField.Stress))
            {
                var tensor=r.ProbeStresses.ElementAtOrDefault(i);
                var sigma=p.Axis switch {DisplacementComponent.X=>tensor?.XX,DisplacementComponent.Y=>tensor?.YY,_=>tensor?.ZZ};
                output.Add(new("normal."+p.Name,"Pa",sigma,$"Signed {p.Axis}{p.Axis} normal stress from the one-sided element gradient.",
                    p.PositionMeters,sigma==null?"No stress sample at this material point.":null,true));
                var vm=tensor?.VonMises();
                output.Add(new("vonMises."+p.Name,"Pa",vm,"Von Mises equivalent of the one-sided element stress.",p.PositionMeters,
                    vm==null?"No stress sample at this material point.":null,true));
                double? ratio=yieldStrength>0 && vm>0?yieldStrength/vm:null;
                output.Add(new("yieldFactor."+p.Name,"1",ratio,
                    "Local catalog yield divided by von Mises stress. Static ductile yielding at this station only. Excludes fatigue and buckling.",
                    p.PositionMeters,ratio==null?"Requires catalog yield and nonzero local stress.":null,true));
            }
        }

        void Components(string name,string unit,Vector3D v,string method,Point3D? at=null)
        {
            output.Add(new(name+".X",unit,v.X,method,at));
            output.Add(new(name+".Y",unit,v.Y,method,at));
            output.Add(new(name+".Z",unit,v.Z,method,at));
        }
        if(Wants(AnalysisResultField.ReactionForce))
        {
            foreach(var support in r.Reactions)
                Components("reaction."+support.ConstraintId,"N",support.ForceNewton,a.Constraints.Any(c=>(c.Condition??c.Id)==support.ConstraintId && c.FoundationPascalPerMeter!=null)
                        ?"Integrated elastic foundation reaction.":"Constrained residual. Shared components belong to the first support.");
            if(r.Equilibrium.Moment is { } torque)
                Components("supportMoment","N m",torque.ReactionNewtonMeters,"Total support moment about the analysis origin.",torque.OriginMeters);
        }
        if(uniform && a.Mode!=AnalysisMode.ExperimentalShell && a.Body.ContinuumRegion is AxisAlignedBoxRegion or BlockWithCylindricalHoleRegion or Geometry.PerforatedStock)
        {
            // Only form a free body if all known external loads lie on one side of this plane.
            foreach(string axis in new[]{"X","Y","Z"})
            foreach(string sign in new[]{"+","-"})
            {
                string opposite=sign=="+"?"-":"+";
                if(load!.RegionPath!=$"{a.Body.Id}.face({sign}{axis})" ||
                    !a.Constraints.All(c=>c.Region.Path==$"{a.Body.Id}.face({opposite}{axis})")) continue;
                var method=$"Midspan cut normal {sign}{axis}. Load transmitted to the supported half by free-body equilibrium, independent of stress recovery.";
                Components("section.force","N",force,method,mid);
                Components("section.moment","N m",load.ExpectedMoment-AnalysisChecks.Arm(mid).Cross(force),method,mid);
            }
        }
        if(Wants(AnalysisResultField.StrainEnergy) && r.StrainEnergy is { } u)
            output.Add(new("energy","J",u.AlgebraicJoule,"Algebraic elastic energy."));
        if(!Wants(AnalysisResultField.Stress)) return output;

        string? resolution=null;
        if(a.Body.ContinuumRegion is BlockWithCylindricalHoleRegion hole)
        {
            var c=hole.HoleCenter;
            double dx=a.Lattice.CellSize.X,dy=a.Lattice.CellSize.Y;
            if(a.LayeredPlate is { } plate)
            {
                bool alongX=LayeredPlateAdmission.Frame(a).X!=0;
                dx=(bounds.Max.X-bounds.Min.X)/(alongX?plate.Along:plate.Across)/(1<<plate.RimSplits);
                dy=(bounds.Max.Y-bounds.Min.Y)/(alongX?plate.Across:plate.Along)/(1<<plate.RimSplits);
            }
            var gx=Math.Min(c.X-bounds.Min.X,bounds.Max.X-c.X)-hole.HoleRadius;
            var gy=Math.Min(c.Y-bounds.Min.Y,bounds.Max.Y-c.Y)-hole.HoleRadius;
            var cells=Math.Min(gx/dx,gy/dy);
            if(cells<2) resolution=$"Only {cells:G3} nominal rim cells across the narrowest ligament. Resolve at least two before evaluating stress.";
        }
        foreach(var recovered in LinearElasticSolver.RecoverBore(a,r))
            output.Add(recovered with { Limitation=recovered.Limitation??resolution });
        foreach(var probe in r.StressProbes??[])
            output.Add(new(probe.Label,"Pa",probe.HoopStressPascal,"Signed tangent stress at mid-thickness, one adjacent element.",
                probe.Position,resolution,true));
        if(r.LayeredPlate is { Rim.Count:>0 } layer)
        {
            var rim=layer.Rim;
            if(a.Body.ContinuumRegion is Geometry.PerforatedStock)
            {
                resolution="Check the individual opening and inter-feature ligament before using this combined rim maximum.";
                foreach(var group in rim.GroupBy(r=>r.Opening))
                {
                    var highest=group.MaxBy(r=>Math.Abs(r.TopHoopPascal))!;
                    output.Add(new("rimPeak."+group.Key,"Pa",Math.Abs(highest.TopHoopPascal),
                        "Maximum absolute tangent stress around "+group.Key+".",Top(highest),
                        "Local resolution of interacting features has not been qualified.",true));
                }
            }
            var peak=rim.MaxBy(p=>Math.Abs(p.TopHoopPascal))!;
            Point3D Top(RimStressSample p)=>new(p.MidpointMeters.X,p.MidpointMeters.Y,bounds.Max.Z);
            output.Add(new("rimPeak","Pa",Math.Abs(peak.TopHoopPascal),"Maximum absolute top tangent stress over sampled rims.",
                Top(peak),resolution,true));
            var station=rim.MaxBy(p=>p.MidpointMeters.Y)!;
            output.Add(new("rimUpper","Pa",station.TopHoopPascal,"Signed top tangent stress at the uppermost sampled Y station.",
                Top(station),resolution,true));
        }
        double? peakValue;Point3D? peakPosition;string peakMethod,factorMethod;string? peakLimitation;
        if(r.RecoveredPeakStress is { } fieldPeak)
        {
            // A continuous recovered field has a definite maximum; refinement decides whether it converges.
            // A maximum that keeps rising under refinement is the signature of a singularity (sharp re-entrant
            // corner, point or edge support), and the study reports it as unresolved.
            (peakValue,peakPosition,peakLimitation)=(fieldPeak.VonMisesPascal,fieldPeak.Position,null);
            peakMethod="Maximum of the patch-recovered stress field over material points.";
            factorMethod="Catalog yield divided by the recovered von Mises maximum. Static ductile yield only. Excludes fatigue and buckling.";
        }
        else
        {
            var sampled=r.StressFields?.MaxBy(s=>s.VonMisesPascal);
            (peakValue,peakPosition,peakLimitation)=(sampled?.VonMisesPascal,sampled?.Position,"The maximum can move between cell centers. Check a fixed physical stress station.");
            peakMethod="Sampled cell maximum.";
            factorMethod="Catalog yield divided by sampled von Mises maximum. Static ductile yield only. Excludes fatigue, buckling and unsampled peaks.";
        }
        output.Add(new("maxVonMises","Pa",peakValue,peakMethod,peakPosition,peakLimitation,true));
        double? factor=yieldStrength>0 && peakValue>0?yieldStrength/peakValue:null;
        output.Add(new("yieldFactor","1",factor,factorMethod,
            peakPosition,factor==null?"Requires catalog yield and nonzero sampled stress.":peakLimitation,true));
        return output;
    }
}
