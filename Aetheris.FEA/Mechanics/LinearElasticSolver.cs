using System.Diagnostics;
using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Boundaries;
using Aetheris.Continuum.Lattice;
using Aetheris.Continuum.Regions.Analytic;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

public sealed record MechanicsSolveOptions(
    int CutCellQuadraturePerAxis = 4,
    double RelativeResidualTolerance = 1e-9,
    int? MaximumIterations = null,
    Transform3D? DomainTransform = null,
    bool PreserveNominalCellVolumeUnderTransform = false,
    bool RetryEmptyCutCells = true,
    ExperimentalPreconditionerKind? ExperimentalPreconditioner = null,
    bool? ExperimentalSymmetricEquilibration = null,
    bool IncompatibleModes = true)
{
    internal IReadOnlyList<DisplacementProbe> Probes { get; init; } = [];
    internal bool ShiftPlateGrid { get; init; }

    /// <summary>Optional synchronous inspection of the constrained system in solver coordinates.
    /// The vectors are valid for the callback only. Includes unconverged PCG returns.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Action<Aetheris.Sparse.CsrMatrix, ReadOnlySpan<double>, ReadOnlySpan<double>>? ObserveSolve { get; init; }
}

public static partial class LinearElasticSolver
{
    private static readonly (int X, int Y, int Z)[] NodeOffsets =
    [
        (0,0,0),(1,0,0),(1,1,0),(0,1,0),(0,0,1),(1,0,1),(1,1,1),(0,1,1)
    ];
    internal static readonly (double Xi, double Eta, double Zeta)[] NaturalSigns =
    [
        (-1,-1,-1),(1,-1,-1),(1,1,-1),(-1,1,-1),(-1,-1,1),(1,-1,1),(1,1,1),(-1,1,1)
    ];

    public static LinearElasticAnalysisResult Solve(LinearElasticAnalysisIr analysis, MechanicsSolveOptions? options = null)
    {
        if(analysis.Mode==AnalysisMode.LayeredPlate)return Layered.LayeredPlateSolver.Solve(analysis,options);
        if(analysis.Mode==AnalysisMode.ExperimentalShell)return ThinWallFiniteCellSolver.Solve(analysis,options);
        options ??= new MechanicsSolveOptions();
        var diagnostics = AnalysisIrValidator.Validate(analysis).ToList();
        if(options.DomainTransform!=null && analysis.Loads.Any(l=>l.Kind==BoundaryLoadKind.Bearing))
            diagnostics.Add(new("fea-bearing-rotation",AnalysisDiagnosticSeverity.Error,"Remove --rotate to load a bore in the analysis frame.",analysis.Provenance));
        if (diagnostics.Any(item => item.Severity == AnalysisDiagnosticSeverity.Error)) return Failure(analysis, diagnostics);
        var material = analysis.Materials.Single();
        IContinuumRegion region=analysis.Body.ContinuumRegion;
        var sourceBounds=region.Bounds;
        if(options.DomainTransform is { } orientation)region=new TransformedContinuumRegion(region,orientation);
        var counts=(X:analysis.Lattice.CountX,Y:analysis.Lattice.CountY,Z:analysis.Lattice.CountZ);
        if(options.DomainTransform is not null&&options.PreserveNominalCellVolumeUnderTransform)
        {
            var sourceCellVolume=(sourceBounds.Max.X-sourceBounds.Min.X)*(sourceBounds.Max.Y-sourceBounds.Min.Y)*(sourceBounds.Max.Z-sourceBounds.Min.Z)/(counts.X*counts.Y*counts.Z);
            var nominalEdge=double.Cbrt(sourceCellVolume);
            counts=(
                Math.Max(1,(int)Math.Ceiling((region.Bounds.Max.X-region.Bounds.Min.X)/nominalEdge)),
                Math.Max(1,(int)Math.Ceiling((region.Bounds.Max.Y-region.Bounds.Min.Y)/nominalEdge)),
                Math.Max(1,(int)Math.Ceiling((region.Bounds.Max.Z-region.Bounds.Min.Z)/nominalEdge)));
        }
        var lattice=new LatticeSpec(region.Bounds,counts.X,counts.Y,counts.Z);
        var domainStart = Stopwatch.GetTimestamp();
        var grid = ContinuumGridClassifier.Classify(region, lattice, 2);
        var domainTime = Stopwatch.GetElapsedTime(domainStart);

        var quadratureStart = Stopwatch.GetTimestamp();
        var active = new List<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)>();
        foreach (var cell in grid.Cells.Where(item => item.Classification != CellClassification.Outside))
        {
            var plan = CreateQuadrature(region, cell, options.CutCellQuadraturePerAxis);
            if(plan.Points.Count==0&&cell.Classification==CellClassification.Cut&&options.RetryEmptyCutCells)
            {
                for(var order=Math.Max(options.CutCellQuadraturePerAxis+1,8);order<=32&&plan.Points.Count==0;order*=2)plan=CreateQuadrature(region,cell,order);
            }
            if (plan.Points.Count > 0) active.Add((cell, plan));
        }
        var quadratureTime = Stopwatch.GetElapsedTime(quadratureStart);
        if (active.Count == 0)
        {
            diagnostics.Add(new("fea-empty-domain", AnalysisDiagnosticSeverity.Error, "Continuum discretization admitted no occupied mechanics cells.", analysis.Provenance));
            return Failure(analysis, diagnostics);
        }

        var nodeKeys = active.SelectMany(item => CellNodeKeys(item.Cell.Index)).Distinct().OrderBy(item => item.K).ThenBy(item => item.J).ThenBy(item => item.I).ToArray();
        var nodeId = nodeKeys.Select((key, id) => (key, id)).ToDictionary(item => item.key, item => item.id);
        var nodes = nodeKeys.Select((key, id) => new MechanicsNode(id, NodePosition(lattice, key))).ToArray();
        var authorityStart=Stopwatch.GetTimestamp();
        var basisPlan=ImmersedNumericalLowering.PlanBasis(lattice,active,nodeId,nodes,NodeOffsets,NaturalSigns);
        var authorityTime=Stopwatch.GetElapsedTime(authorityStart);
        var rawDofs = checked(nodes.Length * 3);
        var dofs = checked(basisPlan.EffectiveNodeCount * 3);
        var matrix = new SparseSymmetricMatrix(dofs);
        var load = new double[dofs];
        var assemblyStart = Stopwatch.GetTimestamp();
        var constitutive = Constitutive(material.YoungsModulusPascal, material.PoissonRatio);
        var strains = new ElementStrains(constitutive);
        foreach (var item in active)
        {
            var ids = CellNodeKeys(item.Cell.Index).Select(key => nodeId[key]).ToArray();
            var local = CellStiffness(item.Cell.Bounds, item.Plan, constitutive, options.IncompatibleModes ? strains : null, item.Cell.Index);
            AddTransformedMatrix(matrix,ids,local,basisPlan.NodeMappings);
        }
        var assemblyTime = Stopwatch.GetElapsedTime(assemblyStart);
        var volumeMatrix=matrix.Copy();

        var boundaryStart = Stopwatch.GetTimestamp();

        var loadEvidence=new List<BoundaryLoadEvidence>();
        var boundaryPlans=new Dictionary<string,MechanicsBoundaryQuadraturePlan>(StringComparer.Ordinal);
        var semanticFaceTime=TimeSpan.Zero;var boundaryPlanTime=TimeSpan.Zero;
        if(region is not IPlanarBoundaryDomainCapability planar)
        {
            diagnostics.Add(new("fea-selected-region-not-planar",AnalysisDiagnosticSeverity.Error,"The continuum body exposes no exact planar semantic-boundary contract.",analysis.Provenance));
            return Failure(analysis,diagnostics);
        }
        MechanicsBoundaryQuadraturePlan? Plan(SemanticRegionBinding binding)
        {
            var key=binding.Path+"|"+binding.ExactBrepFaceId;if(boundaryPlans.TryGetValue(key,out var cached))return cached;
            var semanticStart=Stopwatch.GetTimestamp();bool resolved;PlanarBoundaryDomain domain;
            try{resolved=planar.TryResolvePlanarBoundary(binding.Path,binding.ExactBrepFaceId,out domain);}
            catch(NotSupportedException exception){semanticFaceTime+=Stopwatch.GetElapsedTime(semanticStart);diagnostics.Add(new("fea-boundary-geometry-unsupported",AnalysisDiagnosticSeverity.Error,exception.Message,binding.Provenance));return null;}
            semanticFaceTime+=Stopwatch.GetElapsedTime(semanticStart);
            if(!resolved){diagnostics.Add(new("fea-boundary-region-unresolved",AnalysisDiagnosticSeverity.Error,$"Semantic region '{binding.Path}' did not resolve to an exact planar face.",binding.Provenance));return null;}
            if(!domain.TryOrientFromMaterialSide(region,out domain)){diagnostics.Add(new("fea-material-side-ambiguity",AnalysisDiagnosticSeverity.Error,$"Semantic region '{binding.Path}' did not provide an unambiguous CIR material side.",binding.Provenance));return null;}
            try{var planStart=Stopwatch.GetTimestamp();var created=MechanicsBoundaryQuadrature.Create(domain,binding,active.Select(item=>item.Cell).ToArray());boundaryPlanTime+=Stopwatch.GetElapsedTime(planStart);boundaryPlans[key]=created;return created;}
            catch(MechanicsBoundaryLoweringException exception){diagnostics.Add(new(exception.Code,AnalysisDiagnosticSeverity.Error,exception.Message,binding.Provenance));return null;}
        }
        var loadAssemblyStart=Stopwatch.GetTimestamp();
        foreach (var boundaryLoad in analysis.Loads)
        {
            bool bearing=boundaryLoad.Kind==BoundaryLoadKind.Bearing;
            var plan=bearing?null:Plan(boundaryLoad.Region);
            if(!bearing && plan==null) continue;
            var contributions=bearing
                ?IntegrateBearing(analysis,boundaryLoad,lattice,nodeId,nodes,active.Select(item=>item.Cell.Index).ToHashSet(),diagnostics)
                :IntegrateLoad(boundaryLoad,plan!,nodeId,nodes,options.DomainTransform);
            if(contributions==null) continue;
            foreach (var contribution in contributions.Nodal)
            {
                foreach(var mapped in basisPlan.NodeMappings[contribution.Key])
                {
                    load[(3*mapped.EffectiveNode)+0]+=mapped.Weight*contribution.Value.X;
                    load[(3*mapped.EffectiveNode)+1]+=mapped.Weight*contribution.Value.Y;
                    load[(3*mapped.EffectiveNode)+2]+=mapped.Weight*contribution.Value.Z;
                }
            }
            loadEvidence.Add(contributions.Evidence);
            if (contributions.Area <= 0)
                diagnostics.Add(new("fea-empty-region-selection", AnalysisDiagnosticSeverity.Error, $"Region '{boundaryLoad.Region.Path}' selected no exact Continuum boundary fragments.", boundaryLoad.Provenance));
            else if(plan!=null && double.Abs(plan.IntegratedArea-plan.ExactSelectedArea)>double.Max(1,plan.ExactSelectedArea)*1e-9)
                diagnostics.Add(new("fea-boundary-area-mismatch",AnalysisDiagnosticSeverity.Error,$"Owned fragments integrate {plan.IntegratedArea:R} m^2 but exact face area is {plan.ExactSelectedArea:R} m^2.",boundaryLoad.Provenance));
            if(contributions.Evidence.ResultantResidual>double.Max(1,contributions.Evidence.ExpectedResultant.Length)*1e-9)
                diagnostics.Add(new("fea-load-resultant-mismatch",AnalysisDiagnosticSeverity.Error,$"Integrated load resultant residual is {contributions.Evidence.ResultantResidual:R} N.",boundaryLoad.Provenance));
            if(contributions.Evidence.MomentResidual>double.Max(1,contributions.Evidence.ExpectedMoment.Length)*1e-9)
                diagnostics.Add(new("fea-load-moment-mismatch",AnalysisDiagnosticSeverity.Error,$"Integrated load moment residual is {contributions.Evidence.MomentResidual:R} N m.",boundaryLoad.Provenance));
        }
        var loadAssemblyTime=Stopwatch.GetElapsedTime(loadAssemblyStart);
        var constraintStart=Stopwatch.GetTimestamp();
        var constraintPlans=analysis.Constraints.ToDictionary(item=>item.Id,item=>Plan(item.Region),StringComparer.Ordinal);
        if(diagnostics.Any(d=>d.Severity==AnalysisDiagnosticSeverity.Error)) return Failure(analysis,diagnostics);
        var boundaryChoices=SelectBoundaryEnforcement(analysis,constraintPlans,nodeId,nodes,lattice,basisPlan,active);
        var prescribed = ResolveConstraints(analysis,constraintPlans,nodeId,nodes,basisPlan,boundaryChoices,diagnostics,out var constrainedNodes);
        foreach(var constraint in analysis.Constraints)
        {
            var choice=boundaryChoices[constraint.Id];var plan=constraintPlans[constraint.Id];
            if(constraint.FoundationPascalPerMeter is double stiffness && plan!=null)
                AddFoundation(matrix,plan,nodeId,basisPlan.NodeMappings,stiffness);
            else if(choice.Kind==BoundaryEnforcementKind.SymmetricNitsche&&plan is not null)
                AddSymmetricNitsche(matrix,load,constraint,plan,nodeId,active,basisPlan.NodeMappings,constitutive,material.YoungsModulusPascal,choice.PenaltyScale);
        }
        var effectiveNodes=nodes.Where(n=>!basisPlan.Extensions.ContainsKey(n.Id)).Select(n=>n.Position).ToArray();
        var rank=new SupportRank(effectiveNodes.Length);
        IEnumerable<int> Effective(CellIndex index)=>CellNodeKeys(index).SelectMany(key=>basisPlan.NodeMappings[nodeId[key]])
            .Where(m=>m.Weight!=0).Select(m=>m.EffectiveNode);
        foreach(var item in active)
        {
            var indices=Effective(item.Cell.Index).ToArray();
            foreach(var id in indices) rank.Connect(indices[0],id);
        }
        var clamped=analysis.Constraints.Where(c=>boundaryChoices[c.Id].Kind!=BoundaryEnforcementKind.StrongNearestNode)
            .SelectMany(c=>constraintPlans[c.Id]?.Fragments??[]).Select(x=>Effective(x.Cell).First());
        rank.Check(analysis,effectiveNodes.Select((point,i)=>(i,point)),prescribed.Keys,clamped,diagnostics);
        AnalysisChecks.CheckDrive(analysis,load,prescribed,diagnostics);
        var constraintTime=Stopwatch.GetElapsedTime(constraintStart);
        if (prescribed.Count == 0&&boundaryChoices.Values.All(choice=>choice.Kind==BoundaryEnforcementKind.StrongNearestNode))
            diagnostics.Add(new("fea-rigid-body-mode", AnalysisDiagnosticSeverity.Error, "Constraints selected no admitted lattice DOFs.", analysis.Provenance));
        var boundaryTime = Stopwatch.GetElapsedTime(boundaryStart);
        if (diagnostics.Any(item => item.Severity == AnalysisDiagnosticSeverity.Error)) return Failure(analysis, diagnostics);

        var rawMatrix = matrix.Copy();
        var rawLoad = (double[])load.Clone();
        matrix.ApplyDirichlet(prescribed, load);
        bool? spd=dofs<=600?matrix.IsPositiveDefiniteByDenseCholesky():null;
        var csr = matrix.ToCsr();
        // Default: an exact sparse factor, with PCG verifying the residual. Jacobi PCG when the factor is refused
        // (too large or not positive definite) or Jacobi is asked for.
        var direct = options.ExperimentalPreconditioner is null or ExperimentalPreconditionerKind.SparseCholesky
            ? SparseCholeskyPreconditioner.TryCreate(csr, out _) : null;
        var (solution, convergence) = PreconditionedConjugateGradient.Run(csr, load,
            direct is not null ? direct.Apply : new Aetheris.Sparse.Jacobi(csr).Apply, options.RelativeResidualTolerance, options.MaximumIterations);
        convergence = convergence with { Method = direct?.Name ?? "Jacobi" };
        options.ObserveSolve?.Invoke(csr, load, solution);
        if (!convergence.Converged)
        {
            diagnostics.Add(new("fea-solver-non-convergence", AnalysisDiagnosticSeverity.Error, $"PCG did not converge after {convergence.Iterations} iterations; residual {convergence.FinalResidual:R}.", analysis.Provenance));
            return Failure(analysis, diagnostics, convergence);
        }

        var recoveryStart = Stopwatch.GetTimestamp();
        var expandedSolution=ExpandSolution(solution,nodes.Length,basisPlan.NodeMappings);
        var displacements = nodes.Select(node => new NodalDisplacement(node.Id, node.Position, new Vector3D(expandedSolution[3*node.Id], expandedSolution[(3*node.Id)+1], expandedSolution[(3*node.Id)+2]))).ToArray();
        var fields = RecoverFields(active, nodeId, expandedSolution, constitutive, strains);
        var recovered = PatchRecovery.Recover(active, nodeId, expandedSolution, constitutive, strains, lattice);
        var recoveredPeak = recovered.Peak(region, active);
        var stressProbes=CreateValidationStressProbes(analysis,options.DomainTransform,active,nodeId,expandedSolution,constitutive,loadEvidence,strains);
        var algebraicEnergy=.5*Dot(solution,volumeMatrix.Multiply(solution));var integratedEnergy=IntegratedStrainEnergy(active,nodeId,expandedSolution,constitutive,strains);var energyResidual=double.Abs(algebraicEnergy-integratedEnergy);
        var energy=new StrainEnergyConsistency(algebraicEnergy,integratedEnergy,energyResidual,integratedEnergy==0?0:energyResidual/double.Abs(integratedEnergy));
        var residual = rawMatrix.Multiply(solution);
        for (var i = 0; i < residual.Length; i++) residual[i] -= rawLoad[i];
        var reactions = new List<ReactionResult>();
        var boundaryEvidence=new List<BoundaryEnforcementEvidence>();
        var owned=new HashSet<int>();
        var torque=Vector3D.Zero;
        foreach (var constraint in analysis.Constraints)
        {
            var choice=boundaryChoices[constraint.Id];var plan=constraintPlans[constraint.Id];
            var vector=constraint.FoundationPascalPerMeter is double stiffness && plan!=null
                ? FoundationReaction(plan,nodeId,expandedSolution,stiffness,ref torque)
                : choice.Kind==BoundaryEnforcementKind.SymmetricNitsche&&plan is not null
                ? IntegrateBoundaryReaction(plan,nodeId,active,expandedSolution,constitutive,constraint.ValueMeters,material.YoungsModulusPascal,choice.PenaltyScale,ref torque)
                : AnalysisChecks.Reaction(constraint,constrainedNodes[constraint.Id],residual,owned,id=>effectiveNodes[id],ref torque);
            reactions.Add(new(constraint.Id, vector));
            var error=plan is null?(0d,0d):BoundaryViolation(plan,nodeId,expandedSolution,constraint.ValueMeters);
            boundaryEvidence.Add(new(constraint.Id,constraint.Region.Path,plan?.ExactBrepFaceId,choice.Kind,choice.Utility,choice.MaximumNormalizedOffset,choice.PenaltyScale,choice.SelectedNodes,choice.Rejections,error.Item1,error.Item2,vector,choice.CandidateUtilities));
        }
        var reaction = reactions.Aggregate(Vector3D.Zero, (sum, value) => sum + value.ForceNewton);
        double span=(region.Bounds.Max-region.Bounds.Min).Length;
        var equilibrium=AnalysisChecks.Balance(analysis,reaction,torque,loadEvidence,[],span,diagnostics);
        AnalysisChecks.CheckRange(analysis,displacements.Max(n=>n.DisplacementMeters.Length),span,
            recoveredPeak?.VonMisesPascal??fields.Max(f=>f.VonMisesPascal),diagnostics);
        var recoveryTime = Stopwatch.GetElapsedTime(recoveryStart);
        var fractions = active.Select(item => item.Plan.IntegratedVolume / CellVolume(item.Cell.Bounds)).Order().ToArray();
        var tiny = new TinyCellDiagnostics(fractions[0], fractions.Count(x => x < .01), fractions.Count(x => x < .05), fractions.Count(x => x < .10), fractions);
        var declared = loadEvidence.Sum(item=>item.ExpectedResultant.Length);
        var actual = loadEvidence.Sum(item=>item.IntegratedResultant.Length);
        var conditioning=rawMatrix.ConditioningProxy();
        var system = new SparseSystemMetrics(dofs, rawMatrix.Nonzeros, rawMatrix.MaximumAsymmetry(), rawMatrix.IsFinite(), true, actual, declared == 0 ? 0 : double.Abs(actual - declared),grid.CutCellCount,spd,rawDofs,prescribed.Count,basisPlan.Extensions.Count*3,conditioning.MinimumDiagonal,conditioning.MaximumDiagonal,conditioning.DiagonalRatio,conditioning.MinimumRowNorm,conditioning.MaximumRowNorm,conditioning.RowNormRatio);
        var sparseBytes = (long)rawMatrix.Nonzeros * (sizeof(double) + sizeof(int)) + (long)(dofs + 1) * sizeof(int);
        var resultBytes = (long)displacements.Length * (sizeof(int) + 6*sizeof(double)) + (long)fields.Count * 16*sizeof(double);
        var lowering=new NumericalLoweringEvidence("m5c-v1-frozen","Compiler metadata governing independent numerical carriers; never a physical stiffness multiplier.",basisPlan.Supports,basisPlan.Treatments,boundaryEvidence,basisPlan.JudgmentCalls,boundaryChoices.Count,basisPlan.FixedThresholdCount,ImmersedNumericalLowering.Hash(basisPlan,boundaryEvidence),authorityTime,TimeSpan.Zero,constraintTime);
        var reportedDisplacements=analysis.RequestedFields.Contains(AnalysisResultField.Displacement)?displacements:[];
        var wantsStrain=analysis.RequestedFields.Contains(AnalysisResultField.Strain);var wantsStress=analysis.RequestedFields.Contains(AnalysisResultField.Stress);
        var reportedFields=wantsStrain&&wantsStress?fields:[];
        var strainFields=wantsStrain?fields.Select(item=>new CellStrainResult(item.I,item.J,item.K,item.Position,item.Strain)).ToArray():[];
        var stressFields=wantsStress?fields.Select(item=>new CellStressResult(item.I,item.J,item.K,item.Position,item.StressPascal,item.VonMisesPascal)).ToArray():[];
        var reportedReactions=analysis.RequestedFields.Contains(AnalysisResultField.ReactionForce)?reactions:[];
        var reportedStressProbes=analysis.RequestedFields.Contains(AnalysisResultField.Stress)?stressProbes:[];
        return new(analysis.Id, !diagnostics.Any(d=>d.Severity==AnalysisDiagnosticSeverity.Error), convergence, reportedDisplacements, reportedFields, reportedReactions, equilibrium, system, tiny,
            new(domainTime,quadratureTime,assemblyTime,boundaryTime,convergence.Runtime,recoveryTime,sparseBytes,resultBytes,semanticFaceTime,boundaryPlanTime,loadAssemblyTime,constraintTime),diagnostics,loadEvidence,lowering,energy,reportedStressProbes,strainFields,stressFields)
            {
                RecoveredPeakStress=wantsStress?recoveredPeak:null,
                ProbeValues=options.Probes.Select(Probe).ToArray(),
                ProbeStresses=wantsStress?options.Probes.Select(ProbeStress).ToArray():[]
            };

        SymmetricTensor? ProbeStress(DisplacementProbe probe)
        {
            if(!region.Contains(probe.PositionMeters,1e-12)) return null;
            return recovered.At(probe.PositionMeters,active)??StressAt(probe.PositionMeters,active,nodeId,expandedSolution,constitutive,strains);
        }

        double? Probe(DisplacementProbe probe)
        {
            var p=probe.PositionMeters;
            if(!region.Contains(p,1e-12)) return null;
            foreach(var (cell,_) in active)
            {
                var (x,y,z)=Natural(cell.Bounds,p);
                if(Math.Max(Math.Abs(x),Math.Max(Math.Abs(y),Math.Abs(z)))>1+1e-10) continue;
                double value=0;
                int j=0;
                foreach(var key in CellNodeKeys(cell.Index))
                {
                    var (sx,sy,sz)=NaturalSigns[j++];
                    value+=(1+sx*x)*(1+sy*y)*(1+sz*z)*expandedSolution[3*nodeId[key]+(int)probe.Axis]/8;
                }
                return value;
            }
            return null;
        }
    }

    public static MechanicsQuadraturePlan CreateQuadrature(IContinuumRegion region, ContinuumCell cell, int cutSamplesPerAxis)
    {
        var volume = CellVolume(cell.Bounds);
        if (cell.Classification == CellClassification.Inside)
        {
            var g = 1 / double.Sqrt(3);
            var points = new List<MechanicsQuadraturePoint>(8);
            foreach (var z in new[] {-g,g}) foreach (var y in new[] {-g,g}) foreach (var x in new[] {-g,g})
                points.Add(new(ToPhysical(cell.Bounds, x,y,z), volume/8, x,y,z));
            return new("Q1-2x2x2-Gauss-full-cell-cached-pattern", points, volume, true);
        }
        if (cutSamplesPerAxis < 2) throw new ArgumentOutOfRangeException(nameof(cutSamplesPerAxis));
        var result = new List<MechanicsQuadraturePoint>();
        var n = cutSamplesPerAxis;
        var weight = volume/(n*n*n);
        for (var k=0;k<n;k++) for(var j=0;j<n;j++) for(var i=0;i<n;i++)
        {
            var xi=-1+(2d*(i+.5)/n); var eta=-1+(2d*(j+.5)/n); var zeta=-1+(2d*(k+.5)/n);
            var point=ToPhysical(cell.Bounds,xi,eta,zeta);
            if(region.Classify(point)!=ContinuumPointClassification.Outside) result.Add(new(point,weight,xi,eta,zeta));
        }
        return new($"Q1-occupied-subcell-midpoint-{n}x{n}x{n}",result,result.Count*weight,false);
    }

    private static void AddTransformedMatrix(SparseSymmetricMatrix matrix,IReadOnlyList<int> rawNodeIds,double[,] local,IReadOnlyDictionary<int,IReadOnlyList<(int EffectiveNode,double Weight)>> mappings)
    {
        for(var a=0;a<24;a++)foreach(var ma in mappings[rawNodeIds[a/3]])
        for(var b=0;b<24;b++)foreach(var mb in mappings[rawNodeIds[b/3]])
            matrix.Add(3*ma.EffectiveNode+a%3,3*mb.EffectiveNode+b%3,ma.Weight*local[a,b]*mb.Weight);
    }

    private static void AddTransformedLoad(double[] load,IReadOnlyList<int> rawNodeIds,IReadOnlyList<double> local,IReadOnlyDictionary<int,IReadOnlyList<(int EffectiveNode,double Weight)>> mappings)
    {for(var a=0;a<24;a++)foreach(var mapped in mappings[rawNodeIds[a/3]])load[3*mapped.EffectiveNode+a%3]+=mapped.Weight*local[a];}

    private static double[] ExpandSolution(IReadOnlyList<double> effective,int rawNodes,IReadOnlyDictionary<int,IReadOnlyList<(int EffectiveNode,double Weight)>> mappings)
    {
        var raw=new double[rawNodes*3];
        for(var node=0;node<rawNodes;node++)foreach(var mapped in mappings[node])for(var component=0;component<3;component++)raw[3*node+component]+=mapped.Weight*effective[3*mapped.EffectiveNode+component];
        return raw;
    }

    private static (double X,double Y,double Z) Natural(BoundingBox3D bounds,Point3D point)=>(2*(point.X-bounds.Min.X)/(bounds.Max.X-bounds.Min.X)-1,2*(point.Y-bounds.Min.Y)/(bounds.Max.Y-bounds.Min.Y)-1,2*(point.Z-bounds.Min.Z)/(bounds.Max.Z-bounds.Min.Z)-1);
    private static double Component(Vector3D vector,int component)=>component switch{0=>vector.X,1=>vector.Y,_=>vector.Z};
    private static double Dot(IReadOnlyList<double> left,IReadOnlyList<double> right){var value=0d;for(var i=0;i<left.Count;i++)value+=left[i]*right[i];return value;}

    private static double IntegratedStrainEnergy(IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,IReadOnlyDictionary<(int I,int J,int K),int> nodeId,IReadOnlyList<double> solution,double[,] d,ElementStrains strains)
    {
        var total=0d;
        foreach(var item in active)
        {
            var ids=CellNodeKeys(item.Cell.Index).Select(key=>nodeId[key]).ToArray();
            foreach(var point in item.Plan.Points)
            {
                var strain=strains.Strain(item.Cell.Index,item.Cell.Bounds,point.Xi,point.Eta,point.Zeta,Local(ids,solution));var stress=new double[6];for(var i=0;i<6;i++)for(var j=0;j<6;j++)stress[i]+=d[i,j]*strain[j];
                total+=.5*strain.Select((value,index)=>value*stress[index]).Sum()*point.Weight;
            }
        }
        return total;
    }

    private static IReadOnlyList<ExactStressProbe> CreateValidationStressProbes(LinearElasticAnalysisIr analysis,Transform3D? transform,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,IReadOnlyDictionary<(int I,int J,int K),int> nodeId,IReadOnlyList<double> solution,double[,] d,IReadOnlyList<BoundaryLoadEvidence> loads,ElementStrains strains)
    {
        if(analysis.Body.ContinuumRegion is not BlockWithCylindricalHoleRegion hole||loads.Count==0)return [];
        var map=transform??Transform3D.Identity;var center=hole.HoleCenter;var body=analysis.Body.Id;
        var load=analysis.Loads[0];
        var pull=load.Region.Path==body+".face(+X)" ? 1 : load.Region.Path==body+".face(-X)" ? -1 : 0;
        var opposite=pull==1 ? body+".face(-X)" : body+".face(+X)";
        bool comparable=loads.Count==1 && pull!=0 && analysis.Constraints.All(c=>c.Region.Path==opposite) &&
            load.Kind!=BoundaryLoadKind.Pressure && load.VectorSi.Y==0 && load.VectorSi.Z==0 &&
            Math.Abs(2*center.X-hole.Bounds.Max.X-hole.Bounds.Min.X)<1e-12 &&
            Math.Abs(2*center.Y-hole.Bounds.Max.Y-hole.Bounds.Min.Y)<1e-12;
        double? nominal=comparable ? Math.Sign(pull*load.VectorSi.X)*loads[0].ExpectedResultant.Length/
            (hole.Height*(hole.Bounds.Max.Y-hole.Bounds.Min.Y)) : null;
        var definitions=new[]{("hole-top",new Point3D(center.X,center.Y+hole.HoleRadius,center.Z),new Vector3D(1,0,0),3*nominal),("hole-right",new Point3D(center.X+hole.HoleRadius,center.Y,center.Z),new Vector3D(0,1,0),-nominal)};
        var probes=new List<ExactStressProbe>();
        foreach(var definition in definitions)
        {
            var position=map.Apply(definition.Item2);var tangent=map.Apply(definition.Item3);tangent.TryNormalize(out tangent);var stress=StressAt(position,active,nodeId,solution,d,strains);if(stress is null)continue;var s=stress.Value;
            var hoop=s.XX*tangent.X*tangent.X+s.YY*tangent.Y*tangent.Y+s.ZZ*tangent.Z*tangent.Z+2*s.XY*tangent.X*tangent.Y+2*s.YZ*tangent.Y*tangent.Z+2*s.XZ*tangent.X*tangent.Z;
            probes.Add(new(definition.Item1,position,s,hoop,definition.Item4,definition.Item4 is double reference?Math.Abs(hoop-reference):null,
                comparable?"Infinite plate under remote uniaxial X stress. Finite-width comparison only.":"Kirsch reference unavailable for this setup."));
        }
        return probes;
    }

    private static SymmetricTensor? StressAt(Point3D point,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,IReadOnlyDictionary<(int I,int J,int K),int> nodeId,IReadOnlyList<double> solution,double[,] d,ElementStrains strains)
    {
        const double tolerance=1e-12;var item=active.Where(x=>point.X>=x.Cell.Bounds.Min.X-tolerance&&point.X<=x.Cell.Bounds.Max.X+tolerance&&point.Y>=x.Cell.Bounds.Min.Y-tolerance&&point.Y<=x.Cell.Bounds.Max.Y+tolerance&&point.Z>=x.Cell.Bounds.Min.Z-tolerance&&point.Z<=x.Cell.Bounds.Max.Z+tolerance).OrderBy(x=>x.Cell.Index.K).ThenBy(x=>x.Cell.Index.J).ThenBy(x=>x.Cell.Index.I).Cast<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)?>().FirstOrDefault();
        if(item is null)return null;var cell=item.Value.Cell;var natural=Natural(cell.Bounds,point);var ids=CellNodeKeys(cell.Index).Select(key=>nodeId[key]).ToArray();var strain=strains.Strain(cell.Index,cell.Bounds,natural.X,natural.Y,natural.Z,Local(ids,solution));var stress=new double[6];for(var i=0;i<6;i++)for(var j=0;j<6;j++)stress[i]+=d[i,j]*strain[j];return new(stress[0],stress[1],stress[2],stress[3],stress[4],stress[5]);
    }

    private static double[] Local(int[] ids, IReadOnlyList<double> solution)
    {
        var local = new double[24];
        for (var i = 0; i < 24; i++) local[i] = solution[3 * ids[i / 3] + i % 3];
        return local;
    }

    /// <summary>
    /// Trilinear cell stiffness, enhanced with Wilson's nine incompatible modes (1-xi^2, 1-eta^2, 1-zeta^2 per
    /// displacement component) when <paramref name="strains"/> is given. A brick of linear shape functions cannot bend
    /// without spurious shear and locks; the modes add the missing quadratic displacement inside the cell and are
    /// condensed out, so the global system is unchanged. Taylor's correction subtracts each mode's mean gradient over
    /// the integrated region, so constant strain is still reproduced on cut cells. A cell whose occupied points cannot
    /// support the modes keeps the plain trilinear stiffness.
    /// </summary>
    internal static double[,] CellStiffness(BoundingBox3D bounds, MechanicsQuadraturePlan plan, double[,] d, ElementStrains? strains = null, CellIndex index = default)
    {
        var k = new double[24,24];
        foreach (var point in plan.Points)
        {
            var b = BMatrix(bounds, point.Xi, point.Eta, point.Zeta);
            AccumulateElasticity(k,b,d,point.Weight);
        }
        if (strains is null || plan.Points.Count == 0) return k;

        double totalWeight = 0;
        var mean = new double[6, 9];
        foreach (var point in plan.Points)
        {
            var a = ModeMatrix(bounds, point.Xi, point.Eta, point.Zeta);
            for (int r = 0; r < 6; r++) for (int c = 0; c < 9; c++) mean[r, c] += a[r, c] * point.Weight;
            totalWeight += point.Weight;
        }
        for (int r = 0; r < 6; r++) for (int c = 0; c < 9; c++) mean[r, c] /= totalWeight;
        var kaa = new double[9, 9];
        var kau = new double[9, 24];
        foreach (var point in plan.Points)
        {
            var a = ModeMatrix(bounds, point.Xi, point.Eta, point.Zeta);
            for (int r = 0; r < 6; r++) for (int c = 0; c < 9; c++) a[r, c] -= mean[r, c];
            var b = BMatrix(bounds, point.Xi, point.Eta, point.Zeta);
            var da = new double[6, 9];
            for (int r = 0; r < 6; r++) for (int c = 0; c < 9; c++) { double sum = 0; for (int m = 0; m < 6; m++) sum += d[r, m] * a[m, c]; da[r, c] = sum; }
            for (int i = 0; i < 9; i++)
            {
                for (int j = 0; j < 9; j++) { double sum = 0; for (int r = 0; r < 6; r++) sum += a[r, i] * da[r, j]; kaa[i, j] += sum * point.Weight; }
                for (int j = 0; j < 24; j++) { double sum = 0; for (int r = 0; r < 6; r++) sum += da[r, i] * b[r, j]; kau[i, j] += sum * point.Weight; }
            }
        }
        // Cholesky of Kaa; a cut cell too thin to carry a mode gives a vanishing pivot and keeps the plain element.
        var l = new double[9, 9];
        double scale = 0;
        for (int i = 0; i < 9; i++) scale = Math.Max(scale, kaa[i, i]);
        for (int i = 0; i < 9; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                double sum = kaa[i, j];
                for (int m = 0; m < j; m++) sum -= l[i, m] * l[j, m];
                if (i == j)
                {
                    if (!(sum > scale * 1e-10)) return k;
                    l[i, i] = Math.Sqrt(sum);
                }
                else l[i, j] = sum / l[j, j];
            }
        }
        var condense = new double[9, 24];      // Kaa^-1 Kau, so the modes' amplitudes are -condense * u
        var column = new double[9];
        for (int j = 0; j < 24; j++)
        {
            for (int i = 0; i < 9; i++) { double sum = kau[i, j]; for (int m = 0; m < i; m++) sum -= l[i, m] * column[m]; column[i] = sum / l[i, i]; }
            for (int i = 8; i >= 0; i--) { double sum = column[i]; for (int m = i + 1; m < 9; m++) sum -= l[m, i] * column[m]; column[i] = sum / l[i, i]; }
            for (int i = 0; i < 9; i++) condense[i, j] = column[i];
        }
        for (int i = 0; i < 24; i++) for (int j = 0; j < 24; j++)
        {
            double sum = 0;
            for (int m = 0; m < 9; m++) sum += kau[m, i] * condense[m, j];
            k[i, j] -= sum;
        }
        for (int i = 0; i < 24; i++) for (int j = 0; j < i; j++) k[i, j] = k[j, i] = .5 * (k[i, j] + k[j, i]);
        strains.Add(index, mean, condense);
        return k;
    }

    /// <summary>Strain of the nine incompatible modes at a natural point: gradients of 1-xi^2, 1-eta^2, 1-zeta^2.</summary>
    private static double[,] ModeMatrix(BoundingBox3D bounds, double xi, double eta, double zeta)
    {
        var a = new double[6, 9];
        var sx = 2 / (bounds.Max.X - bounds.Min.X); var sy = 2 / (bounds.Max.Y - bounds.Min.Y); var sz = 2 / (bounds.Max.Z - bounds.Min.Z);
        var gradients = new[] { (-2 * xi * sx, 0d, 0d), (0d, -2 * eta * sy, 0d), (0d, 0d, -2 * zeta * sz) };
        for (int m = 0; m < 3; m++)
        {
            var (dx, dy, dz) = gradients[m];
            int c = 3 * m;
            a[0, c] = dx; a[1, c + 1] = dy; a[2, c + 2] = dz;
            a[3, c] = dy; a[3, c + 1] = dx;
            a[4, c + 1] = dz; a[4, c + 2] = dy;
            a[5, c] = dz; a[5, c + 2] = dx;
        }
        return a;
    }

    /// <summary>
    /// Nodal stress recovered by weighted linear least squares over the cells around each node (superconvergent patch
    /// recovery, adapted to cut cells). Every quadrature point of a neighbouring cell contributes its stress, weighted by
    /// its integration weight, so a cut cell is represented by its occupied part. Cells less than a fifth full are left
    /// out: a sliver's strain is poorly determined, and its neighbours carry the field there. A node with no sampled
    /// neighbour widens its patch to the next ring, and a direction the patch does not span carries no gradient. Values
    /// between nodes are trilinear, so the field is continuous, and a peak read from it is a property of the field
    /// rather than of where the cell centres happen to fall.
    /// </summary>
    private sealed class PatchRecovery
    {
        private const double MinimumSampleFraction=.2;
        private const int SurfaceSubdivisions=4;
        private readonly Dictionary<(int I,int J,int K),double[]> nodal=[];

        public static PatchRecovery Recover(IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,IReadOnlyDictionary<(int I,int J,int K),int> nodeId,double[] solution,double[,] d,ElementStrains strains,LatticeSpec lattice)
        {
            var result=new PatchRecovery();
            var samples=new Dictionary<CellIndex,(Point3D Position,double Weight,double[] Stress)[]>(active.Count);
            foreach(var (cell,plan) in active)
            {
                if(!(plan.IntegratedVolume>=MinimumSampleFraction*CellVolume(cell.Bounds)))continue;
                var local=Local(CellNodeKeys(cell.Index).Select(key=>nodeId[key]).ToArray(),solution);
                var cellSamples=new (Point3D,double,double[])[plan.Points.Count];
                for(int p=0;p<plan.Points.Count;p++)
                {
                    var point=plan.Points[p];
                    var strain=strains.Strain(cell.Index,cell.Bounds,point.Xi,point.Eta,point.Zeta,local);
                    var stress=new double[6];for(int i=0;i<6;i++)for(int j=0;j<6;j++)stress[i]+=d[i,j]*strain[j];
                    cellSamples[p]=(point.Position,point.Weight,stress);
                }
                samples[cell.Index]=cellSamples;
            }
            var h=double.Cbrt(CellVolume(active[0].Cell.Bounds));
            var patch=new List<(Point3D Position,double Weight,double[] Stress)>(512);
            foreach(var key in nodeId.Keys)
            {
                for(int ring=1;ring<=2&&patch.Count==0;ring++)
                    for(int k=key.K-ring;k<key.K+ring;k++)for(int j=key.J-ring;j<key.J+ring;j++)for(int i=key.I-ring;i<key.I+ring;i++)
                        if(samples.TryGetValue(new(i,j,k),out var cellSamples))patch.AddRange(cellSamples);
                if(patch.Count>0)result.nodal[key]=Fit(patch,NodePosition(lattice,key),h);
                patch.Clear();
            }
            return result;
        }

        private static double[] Fit(List<(Point3D Position,double Weight,double[] Stress)> patch,Point3D origin,double h)
        {
            var m=new double[4,4];var r=new double[4,6];double total=0;
            Span<double> phi=stackalloc double[4];
            foreach(var (c,w,s) in patch)
            {
                phi[0]=1;phi[1]=(c.X-origin.X)/h;phi[2]=(c.Y-origin.Y)/h;phi[3]=(c.Z-origin.Z)/h;
                for(int a=0;a<4;a++){for(int b=0;b<4;b++)m[a,b]+=w*phi[a]*phi[b];for(int q=0;q<6;q++)r[a,q]+=w*phi[a]*s[q];}
                total+=w;
            }
            // A small ridge on the gradient terms: a direction the patch does not span gets no gradient.
            for(int a=1;a<4;a++)m[a,a]+=1e-6*total;
            for(int col=0;col<4;col++)
            {
                int pivot=col;for(int row=col+1;row<4;row++)if(Math.Abs(m[row,col])>Math.Abs(m[pivot,col]))pivot=row;
                if(pivot!=col){for(int q=0;q<4;q++)(m[col,q],m[pivot,q])=(m[pivot,q],m[col,q]);for(int q=0;q<6;q++)(r[col,q],r[pivot,q])=(r[pivot,q],r[col,q]);}
                for(int row=col+1;row<4;row++){var f=m[row,col]/m[col,col];if(f==0)continue;for(int q=col;q<4;q++)m[row,q]-=f*m[col,q];for(int q=0;q<6;q++)r[row,q]-=f*r[col,q];}
            }
            var solved=new double[4,6];
            for(int row=3;row>=0;row--)for(int q=0;q<6;q++){var sum=r[row,q];for(int c=row+1;c<4;c++)sum-=m[row,c]*solved[c,q];solved[row,q]=sum/m[row,row];}
            return [solved[0,0],solved[0,1],solved[0,2],solved[0,3],solved[0,4],solved[0,5]];
        }

        private SymmetricTensor? Interpolate(ContinuumCell cell,Point3D point)
        {
            var (x,y,z)=Natural(cell.Bounds,point);var s=new double[6];int n=0;
            foreach(var key in CellNodeKeys(cell.Index))
            {
                var (sx,sy,sz)=NaturalSigns[n++];
                if(!nodal.TryGetValue(key,out var value))return null;
                var shape=(1+sx*x)*(1+sy*y)*(1+sz*z)/8;
                for(int q=0;q<6;q++)s[q]+=shape*value[q];
            }
            return new SymmetricTensor(s[0],s[1],s[2],s[3],s[4],s[5]);
        }

        /// <summary>Recovered stress at a point inside an active cell, or null outside them.</summary>
        public SymmetricTensor? At(Point3D point,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active)
        {
            const double tolerance=1e-12;
            foreach(var (cell,_) in active)
            {
                var b=cell.Bounds;
                if(point.X<b.Min.X-tolerance||point.X>b.Max.X+tolerance||point.Y<b.Min.Y-tolerance||point.Y>b.Max.Y+tolerance||point.Z<b.Min.Z-tolerance||point.Z>b.Max.Z+tolerance)continue;
                return Interpolate(cell,point);
            }
            return null;
        }

        /// <summary>
        /// Points on the body's surface inside a cut cell, in natural coordinates: wherever classification changes
        /// between neighbouring points of an n+1 grid over the cell, the crossing is bisected to the surface. A free
        /// surface is where stress concentrates, and interior samples only approach it.
        /// </summary>
        internal static List<(double Xi,double Eta,double Zeta)> SurfacePoints(IContinuumRegion region,BoundingBox3D bounds,int n)
        {
            var m=n+1;var inside=new bool[m*m*m];
            double At(int i)=>-1+2d*i/n;
            for(int k=0;k<m;k++)for(int j=0;j<m;j++)for(int i=0;i<m;i++)
                inside[(k*m+j)*m+i]=region.Classify(ToPhysical(bounds,At(i),At(j),At(k)))!=ContinuumPointClassification.Outside;
            var result=new List<(double,double,double)>();
            for(int k=0;k<m;k++)for(int j=0;j<m;j++)for(int i=0;i<m;i++)
            {
                var here=inside[(k*m+j)*m+i];
                for(int axis=0;axis<3;axis++)
                {
                    int i2=i+(axis==0?1:0),j2=j+(axis==1?1:0),k2=k+(axis==2?1:0);
                    if(i2>=m||j2>=m||k2>=m||inside[(k2*m+j2)*m+i2]==here)continue;
                    (double X,double Y,double Z) a=(At(i),At(j),At(k)),b=(At(i2),At(j2),At(k2));
                    if(!here)(a,b)=(b,a);
                    for(int step=0;step<20;step++)
                    {
                        var c=((a.X+b.X)/2,(a.Y+b.Y)/2,(a.Z+b.Z)/2);
                        if(region.Classify(ToPhysical(bounds,c.Item1,c.Item2,c.Item3))!=ContinuumPointClassification.Outside)a=c;else b=c;
                    }
                    result.Add(a);
                }
            }
            return result;
        }

        /// <summary>
        /// Largest recovered von Mises stress over material points: nodes inside the body, the occupied quadrature points
        /// of cut cells, and points located on the surface inside cut cells.
        /// </summary>
        public RecoveredStressPeak? Peak(IContinuumRegion region,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active)
        {
            RecoveredStressPeak? best=null;
            void Offer(Point3D position,SymmetricTensor? stress)
            {
                if(stress is not { } s)return;var vm=s.VonMises();
                if(best is null||vm>best.VonMisesPascal)best=new(position,s,vm);
            }
            foreach(var (cell,plan) in active)
            {
                int n=0;
                foreach(var key in CellNodeKeys(cell.Index))
                {
                    var (sx,sy,sz)=NaturalSigns[n++];
                    var corner=ToPhysical(cell.Bounds,sx,sy,sz);
                    if(cell.Classification==CellClassification.Inside||region.Classify(corner)!=ContinuumPointClassification.Outside)
                        Offer(corner,nodal.TryGetValue(key,out var v)?new SymmetricTensor(v[0],v[1],v[2],v[3],v[4],v[5]):null);
                }
                if(cell.Classification==CellClassification.Inside)continue;
                foreach(var point in plan.Points)Offer(point.Position,Interpolate(cell,point.Position));
                foreach(var (xi,eta,zeta) in SurfacePoints(region,cell.Bounds,SurfaceSubdivisions))
                {
                    var surface=ToPhysical(cell.Bounds,xi,eta,zeta);
                    Offer(surface,Interpolate(cell,surface));
                }
            }
            return best;
        }
    }

    /// <summary>Strain at a point of a cell, including the condensed incompatible modes where the cell has them.</summary>
    internal sealed class ElementStrains(double[,] constitutive)
    {
        private readonly Dictionary<CellIndex, (double[,] Mean, double[,] Condense)> cells = [];
        public double[,] Constitutive { get; } = constitutive;

        public void Add(CellIndex index, double[,] mean, double[,] condense) => cells[index] = (mean, condense);

        public double[] Strain(CellIndex index, BoundingBox3D bounds, double xi, double eta, double zeta, double[] local)
        {
            var b = BMatrix(bounds, xi, eta, zeta);
            var strain = new double[6];
            for (int i = 0; i < 6; i++) for (int j = 0; j < 24; j++) strain[i] += b[i, j] * local[j];
            if (!cells.TryGetValue(index, out var modes)) return strain;
            var amplitude = new double[9];
            for (int m = 0; m < 9; m++) { double sum = 0; for (int j = 0; j < 24; j++) sum += modes.Condense[m, j] * local[j]; amplitude[m] = -sum; }
            var a = ModeMatrix(bounds, xi, eta, zeta);
            for (int i = 0; i < 6; i++) for (int m = 0; m < 9; m++) strain[i] += (a[i, m] - modes.Mean[i, m]) * amplitude[m];
            return strain;
        }
    }

    static void AccumulateElasticity(double[,] k,double[,] b,double[,] d,double weight)
    {
        Span<double> db=stackalloc double[6*24];
        for(var a=0;a<6;a++) for(var j=0;j<24;j++)
        {
            var sum=0d;
            for(var c=0;c<6;c++) sum+=d[a,c]*b[c,j];
            db[a*24+j]=sum*weight;
        }
        for(var i=0;i<24;i++) for(var j=0;j<24;j++)
        {
            var sum=0d;
            for(var a=0;a<6;a++) sum+=b[a,i]*db[a*24+j];
            k[i,j]+=sum;
        }
    }

    private static double[,] BMatrix(BoundingBox3D bounds,double xi,double eta,double zeta,double cos=1,double sin=0)
    {
        var b=new double[6,24];
        var sx=2/(bounds.Max.X-bounds.Min.X); var sy=2/(bounds.Max.Y-bounds.Min.Y); var sz=2/(bounds.Max.Z-bounds.Min.Z);
        for(var n=0;n<8;n++)
        {
            var s=NaturalSigns[n];
            var dx=.125*s.Xi*(1+s.Eta*eta)*(1+s.Zeta*zeta)*sx;
            var dy=.125*s.Eta*(1+s.Xi*xi)*(1+s.Zeta*zeta)*sy;
            var dz=.125*s.Zeta*(1+s.Xi*xi)*(1+s.Eta*eta)*sz;
            if(sin!=0 || cos!=1) (dx,dy)=(cos*dx-sin*dy,sin*dx+cos*dy);
            var c=3*n;
            b[0,c]=dx; b[1,c+1]=dy; b[2,c+2]=dz;
            b[3,c]=dy; b[3,c+1]=dx;
            b[4,c+1]=dz; b[4,c+2]=dy;
            b[5,c]=dz; b[5,c+2]=dx;
        }
        return b;
    }

    internal static double[,] Constitutive(double e,double nu)
    {
        var d=new double[6,6]; var factor=e/((1+nu)*(1-2*nu));
        var a=(1-nu)*factor; var b=nu*factor; var g=e/(2*(1+nu));
        d[0,0]=d[1,1]=d[2,2]=a; d[0,1]=d[0,2]=d[1,0]=d[1,2]=d[2,0]=d[2,1]=b; d[3,3]=d[4,4]=d[5,5]=g;
        return d;
    }

    private sealed record LoadIntegration(Dictionary<int,Vector3D> Nodal,Vector3D Resultant,double Area,BoundaryLoadEvidence Evidence);
    private static LoadIntegration IntegrateLoad(BoundaryLoadIr load,MechanicsBoundaryQuadraturePlan plan,IReadOnlyDictionary<(int I,int J,int K),int> nodeId,IReadOnlyList<MechanicsNode> nodes,Transform3D? orientation)
    {
        var declared=orientation is { } transform?transform.Apply(load.VectorSi):load.VectorSi;
        var nodal=new Dictionary<int,Vector3D>();
        foreach(var fragment in plan.Fragments)
        {
            var ids=CellNodeKeys(fragment.Cell).Select(key=>nodeId[key]).ToArray();
            foreach(var point in fragment.Points)
            {
                var traction=load.Kind switch {BoundaryLoadKind.ResultantForce=>declared/plan.ExactSelectedArea,BoundaryLoadKind.Pressure=>point.OutwardNormal*(-load.PressurePascal),_=>declared};
                var force=traction*point.AreaWeight;
                for(var n=0;n<8;n++)if(double.Abs(point.ShapeFunctions[n])>1e-15)nodal[ids[n]]=nodal.GetValueOrDefault(ids[n])+force*point.ShapeFunctions[n];
            }
        }
        var resultant=nodal.Values.Aggregate(Vector3D.Zero,(sum,value)=>sum+value);var moment=Vector3D.Zero;
        foreach(var pair in nodal)moment+=new Vector3D(nodes[pair.Key].Position.X,nodes[pair.Key].Position.Y,nodes[pair.Key].Position.Z).Cross(pair.Value);
        var expected=load.Kind switch{BoundaryLoadKind.ResultantForce=>declared,BoundaryLoadKind.Pressure=>plan.Fragments.SelectMany(f=>f.Points).Aggregate(Vector3D.Zero,(sum,p)=>sum+p.OutwardNormal*(-load.PressurePascal*p.AreaWeight)),_=>declared*plan.ExactSelectedArea};
        var centroid=new Vector3D(plan.ExactCentroid.X,plan.ExactCentroid.Y,plan.ExactCentroid.Z);var expectedMoment=centroid.Cross(expected);
        var evidence=new BoundaryLoadEvidence(load.Id,load.Region.Path,plan.BoundaryId,plan.ExactBrepFaceId,plan.ExactSelectedArea,plan.IntegratedArea,expected,resultant,expectedMoment,moment,(expected-resultant).Length,(expectedMoment-moment).Length,plan.Fragments.Count,plan.QuadraturePointCount,plan.MaterialSideEvidence);
        return new(nodal,resultant,plan.IntegratedArea,evidence);
    }

    private sealed record BoundaryChoice(BoundaryEnforcementKind Kind,double Utility,double MaximumNormalizedOffset,double PenaltyScale,int SelectedNodes,IReadOnlyList<string> Rejections,IReadOnlyDictionary<string,double> CandidateUtilities);
    private sealed record BoundaryContext(bool CompleteVectorConstraint,double MaximumNormalizedOffset,bool HasExactQuadrature,double MinimumTraceCellFraction);

    private static Dictionary<string,BoundaryChoice> SelectBoundaryEnforcement(LinearElasticAnalysisIr analysis,IReadOnlyDictionary<string,MechanicsBoundaryQuadraturePlan?> plans,IReadOnlyDictionary<(int I,int J,int K),int> nodeId,IReadOnlyList<MechanicsNode> nodes,LatticeSpec lattice,BasisLoweringPlan basis,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active)
    {
        var result=new Dictionary<string,BoundaryChoice>(StringComparer.Ordinal);var cellSize=lattice.CellSize;var h=double.Min(cellSize.X,double.Min(cellSize.Y,cellSize.Z));
        var fractions=active.ToDictionary(item=>item.Cell.Index,item=>item.Plan.IntegratedVolume/CellVolume(item.Cell.Bounds));var engine=new JudgmentEngine<BoundaryContext>();
        foreach(var constraint in analysis.Constraints)
        {
            var plan=plans.GetValueOrDefault(constraint.Id);var selected=plan is null?new HashSet<int>():NearestBoundaryNodes(plan,nodeId,nodes);
            var offset=plan is null||selected.Count==0?1:selected.Max(id=>double.Abs((nodes[id].Position-plan.Frame.Origin).Dot(plan.Frame.Normal)))/h;
            if(constraint.FoundationPascalPerMeter!=null)
            {
                result[constraint.Id]=new(BoundaryEnforcementKind.ElasticFoundation,1,offset,0,selected.Count,[],new Dictionary<string,double>());
                continue;
            }
            var traceFraction=plan is null?0:double.Min(plan.Fragments.Min(fragment=>fractions[fragment.Cell]),fractions.Values.Min());var context=new BoundaryContext(constraint.Components.Count==3,offset,plan is not null&&plan.QuadraturePointCount>0,traceFraction);
            var candidates=new[]
            {
                new JudgmentCandidate<BoundaryContext>("StrongNearestNode",c=>selected.Count>0,c=>.55-c.MaximumNormalizedOffset,_=>"No nearest active basis support was selected.",0),
                new JudgmentCandidate<BoundaryContext>("SymmetricNitsche",c=>c.CompleteVectorConstraint&&c.HasExactQuadrature&&c.MinimumTraceCellFraction>=.0001,c=>.64+c.MaximumNormalizedOffset-.10,c=>!c.CompleteVectorConstraint?"The bounded M5C Nitsche path requires all displacement components.":!c.HasExactQuadrature?"Exact boundary quadrature is unavailable.":"Trace inverse bound exceeds the validated penalty tiers for a sub-0.01% cell.",1)
            };
            var judgment=engine.Evaluate(context,candidates);var chosen=judgment.Selection!.Value;var kind=chosen.Candidate.Name=="SymmetricNitsche"?BoundaryEnforcementKind.SymmetricNitsche:BoundaryEnforcementKind.StrongNearestNode;
            // gamma=100 is the nominal prevalidated tier; dimensional scale is gamma E/h.
            var utilities=new SortedDictionary<string,double>();var rejections=new List<string>();if(selected.Count>0)utilities["StrongNearestNode"]=.55-offset;else rejections.Add("StrongNearestNode: No nearest active basis support was selected.");
            if(context.CompleteVectorConstraint&&context.HasExactQuadrature&&context.MinimumTraceCellFraction>=.0001)utilities["SymmetricNitsche"]=.54+offset;else rejections.Add("SymmetricNitsche: "+(!context.CompleteVectorConstraint?"The bounded path requires all displacement components.":!context.HasExactQuadrature?"Exact boundary quadrature is unavailable.":"Trace inverse bound exceeds the validated penalty tiers for a sub-0.01% cell."));
            result[constraint.Id]=new(kind,chosen.Score,offset,kind==BoundaryEnforcementKind.SymmetricNitsche?100:0,selected.Count,rejections,utilities);
        }
        return result;
    }

    private static HashSet<int> NearestBoundaryNodes(MechanicsBoundaryQuadraturePlan plan,IReadOnlyDictionary<(int I,int J,int K),int> nodeId,IReadOnlyList<MechanicsNode> nodes)
    {
        var selected=new HashSet<int>();
        foreach(var fragment in plan.Fragments)
        {
            var ids=CellNodeKeys(fragment.Cell).Where(nodeId.ContainsKey).Select(key=>nodeId[key]).ToArray();
            var distances=ids.Select(id=>double.Abs((nodes[id].Position-plan.Frame.Origin).Dot(plan.Frame.Normal))).ToArray();var minimum=distances.Min();
            for(var i=0;i<ids.Length;i++)if(distances[i]<=minimum+1e-12)selected.Add(ids[i]);
        }
        return selected;
    }

    private static void AddSymmetricNitsche(SparseSymmetricMatrix matrix,double[] load,DisplacementConstraintIr constraint,MechanicsBoundaryQuadraturePlan plan,IReadOnlyDictionary<(int I,int J,int K),int> nodeId,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,IReadOnlyDictionary<int,IReadOnlyList<(int EffectiveNode,double Weight)>> mappings,double[,] d,double young,double gamma)
    {
        var cells=active.ToDictionary(item=>item.Cell.Index,item=>item.Cell.Bounds);var h=cells.Values.Min(b=>double.Min(b.Max.X-b.Min.X,double.Min(b.Max.Y-b.Min.Y,b.Max.Z-b.Min.Z)));
        var penalty=gamma*young/h;
        foreach(var fragment in plan.Fragments)
        {
            var bounds=cells[fragment.Cell];var ids=CellNodeKeys(fragment.Cell).Select(key=>nodeId[key]).ToArray();var local=new double[24,24];var localLoad=new double[24];
            foreach(var point in fragment.Points)
            {
                var natural=Natural(bounds,point.Position);var b=BMatrix(bounds,natural.X,natural.Y,natural.Z);var tractions=TractionColumns(b,d,point.OutwardNormal);
                for(var i=0;i<24;i++)
                {
                    var ni=point.ShapeFunctions[i/3];var ci=i%3;var consistencyI=tractions[i].Dot(constraint.ValueMeters);
                    localLoad[i]+=(-consistencyI+penalty*ni*Component(constraint.ValueMeters,ci))*point.AreaWeight;
                    for(var j=0;j<24;j++)
                    {
                        var nj=point.ShapeFunctions[j/3];var cj=j%3;
                        local[i,j]+=(-ni*Component(tractions[j],ci)-nj*Component(tractions[i],cj)+(ci==cj?penalty*ni*nj:0))*point.AreaWeight;
                    }
                }
            }
            AddTransformedMatrix(matrix,ids,local,mappings);AddTransformedLoad(load,ids,localLoad,mappings);
        }
    }

    private static Vector3D[] TractionColumns(double[,] b,double[,] d,Vector3D normal)
    {
        var result=new Vector3D[24];
        for(var column=0;column<24;column++)
        {
            var s=new double[6];for(var i=0;i<6;i++)for(var j=0;j<6;j++)s[i]+=d[i,j]*b[j,column];
            result[column]=new(s[0]*normal.X+s[3]*normal.Y+s[5]*normal.Z,s[3]*normal.X+s[1]*normal.Y+s[4]*normal.Z,s[5]*normal.X+s[4]*normal.Y+s[2]*normal.Z);
        }
        return result;
    }

    private static Vector3D IntegrateBoundaryReaction(MechanicsBoundaryQuadraturePlan plan,IReadOnlyDictionary<(int I,int J,int K),int> nodeId,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,IReadOnlyList<double> solution,double[,] d,Vector3D prescribed,double young,double gamma,ref Vector3D torque)
    {
        var cells=active.ToDictionary(item=>item.Cell.Index,item=>item.Cell.Bounds);var h=cells.Values.Min(b=>double.Min(b.Max.X-b.Min.X,double.Min(b.Max.Y-b.Min.Y,b.Max.Z-b.Min.Z)));var penalty=gamma*young/h;var total=Vector3D.Zero;
        foreach(var fragment in plan.Fragments)
        {
            var bounds=cells[fragment.Cell];var ids=CellNodeKeys(fragment.Cell).Select(key=>nodeId[key]).ToArray();
            foreach(var point in fragment.Points)
            {
                var natural=Natural(bounds,point.Position);var b=BMatrix(bounds,natural.X,natural.Y,natural.Z);var strain=new double[6];
                for(var i=0;i<6;i++)for(var j=0;j<24;j++)strain[i]+=b[i,j]*solution[3*ids[j/3]+j%3];
                var stress=new double[6];for(var i=0;i<6;i++)for(var j=0;j<6;j++)stress[i]+=d[i,j]*strain[j];var n=point.OutwardNormal;var value=Vector3D.Zero;
                for(var node=0;node<8;node++)value+=new Vector3D(solution[3*ids[node]],solution[3*ids[node]+1],solution[3*ids[node]+2])*point.ShapeFunctions[node];
                var physical=new Vector3D(stress[0]*n.X+stress[3]*n.Y+stress[5]*n.Z,stress[3]*n.X+stress[1]*n.Y+stress[4]*n.Z,stress[5]*n.X+stress[4]*n.Y+stress[2]*n.Z);
                var force=(physical-(value-prescribed)*penalty)*point.AreaWeight;
                total+=force;
                torque+=AnalysisChecks.Arm(point.Position).Cross(force);
            }
        }
        return total;
    }

    private static (double,double) BoundaryViolation(MechanicsBoundaryQuadraturePlan plan,IReadOnlyDictionary<(int I,int J,int K),int> nodeId,IReadOnlyList<double> solution,Vector3D prescribed)
    {
        var maximum=0d;var weighted=0d;var area=0d;
        foreach(var fragment in plan.Fragments)
        {
            var ids=CellNodeKeys(fragment.Cell).Select(key=>nodeId[key]).ToArray();
            foreach(var point in fragment.Points)
            {
                var value=Vector3D.Zero;for(var n=0;n<8;n++)value+=new Vector3D(solution[3*ids[n]],solution[3*ids[n]+1],solution[3*ids[n]+2])*point.ShapeFunctions[n];var error=(value-prescribed).Length;
                maximum=double.Max(maximum,error);weighted+=error*error*point.AreaWeight;area+=point.AreaWeight;
            }
        }
        // Roundoff can leave a tiny negative weighted sum when oriented triangle weights cancel.
        return (maximum,area==0?0:double.Sqrt(double.Max(0,weighted/area)));
    }

    private static Dictionary<int,double> ResolveConstraints(LinearElasticAnalysisIr analysis,IReadOnlyDictionary<string,MechanicsBoundaryQuadraturePlan?> plans,IReadOnlyDictionary<(int I,int J,int K),int> nodeId,IReadOnlyList<MechanicsNode> nodes,BasisLoweringPlan basis,IReadOnlyDictionary<string,BoundaryChoice> choices,List<AnalysisDiagnostic> diagnostics,out Dictionary<string,IReadOnlySet<int>> constrainedNodes)
    {
        var result=new Dictionary<int,double>();constrainedNodes=new(StringComparer.Ordinal);
        foreach(var constraint in analysis.Constraints)
        {
            if(choices[constraint.Id].Kind!=BoundaryEnforcementKind.StrongNearestNode){constrainedNodes[constraint.Id]=new HashSet<int>();continue;}
            var plan=plans.GetValueOrDefault(constraint.Id);var rawSelected=plan is null?new HashSet<int>():NearestBoundaryNodes(plan,nodeId,nodes);var selected=rawSelected.SelectMany(id=>basis.NodeMappings[id].Select(m=>m.EffectiveNode)).ToHashSet();constrainedNodes[constraint.Id]=selected;
            if(selected.Count==0){diagnostics.Add(new("fea-empty-region-selection",AnalysisDiagnosticSeverity.Error,$"Constraint region '{constraint.Region.Path}' selected no basis supports.",constraint.Provenance));continue;}
            foreach(var id in selected) foreach(var component in constraint.Components)
            {
                var index=(3*id)+(int)component; var value=component switch{DisplacementComponent.X=>constraint.ValueMeters.X,DisplacementComponent.Y=>constraint.ValueMeters.Y,_=>constraint.ValueMeters.Z};
                if(result.TryGetValue(index,out var prior)&&double.Abs(prior-value)>1e-15) diagnostics.Add(new("fea-conflicting-constraints",AnalysisDiagnosticSeverity.Error,$"Conflicting values target DOF {index}.",constraint.Provenance)); else result[index]=value;
            }
        }
        return result;
    }

    private static IReadOnlyList<CellFieldResult> RecoverFields(IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,IReadOnlyDictionary<(int I,int J,int K),int> nodeId,double[] solution,double[,] d,ElementStrains strains)
    {
        var result=new List<CellFieldResult>(active.Count);
        foreach(var item in active)
        {
            var ids=CellNodeKeys(item.Cell.Index).Select(key=>nodeId[key]).ToArray(); var local=new double[24]; for(var i=0;i<24;i++)local[i]=solution[(3*ids[i/3])+(i%3)];
            var strain=strains.Strain(item.Cell.Index,item.Cell.Bounds,0,0,0,local); var stress=new double[6];
            for(var i=0;i<6;i++)for(var j=0;j<6;j++)stress[i]+=d[i,j]*strain[j];
            var sigma=new SymmetricTensor(stress[0],stress[1],stress[2],stress[3],stress[4],stress[5]);
            result.Add(new(item.Cell.Index.I,item.Cell.Index.J,item.Cell.Index.K,Center(item.Cell.Bounds),new(strain[0],strain[1],strain[2],strain[3]/2,strain[4]/2,strain[5]/2),sigma,sigma.VonMises()));
        }
        return result;
    }

    internal static LinearElasticAnalysisResult Failure(LinearElasticAnalysisIr analysis,IReadOnlyList<AnalysisDiagnostic> diagnostics,SolverConvergence? convergence=null)=>new(analysis.Id,false,convergence??new(false,0,0,0,[],TimeSpan.Zero),[],[],[],new(Vector3D.Zero,Vector3D.Zero,Vector3D.Zero),new(0,0,0,true,true,0,0),new(0,0,0,0,[]),new(TimeSpan.Zero,TimeSpan.Zero,TimeSpan.Zero,TimeSpan.Zero,TimeSpan.Zero,TimeSpan.Zero,0,0),diagnostics);
    private static IEnumerable<(int I,int J,int K)> CellNodeKeys(CellIndex c){foreach(var o in NodeOffsets)yield return(c.I+o.X,c.J+o.Y,c.K+o.Z);}
    private static Point3D NodePosition(LatticeSpec l,(int I,int J,int K) n)=>new(l.Bounds.Min.X+n.I*l.CellSize.X,l.Bounds.Min.Y+n.J*l.CellSize.Y,l.Bounds.Min.Z+n.K*l.CellSize.Z);
    private static Point3D ToPhysical(BoundingBox3D b,double x,double y,double z)=>new(b.Min.X+(x+1)*(b.Max.X-b.Min.X)/2,b.Min.Y+(y+1)*(b.Max.Y-b.Min.Y)/2,b.Min.Z+(z+1)*(b.Max.Z-b.Min.Z)/2);
    private static Point3D Center(BoundingBox3D b)=>new((b.Min.X+b.Max.X)/2,(b.Min.Y+b.Max.Y)/2,(b.Min.Z+b.Max.Z)/2);
    private static double CellVolume(BoundingBox3D b)=>(b.Max.X-b.Min.X)*(b.Max.Y-b.Min.Y)*(b.Max.Z-b.Min.Z);
}
