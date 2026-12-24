using System.Diagnostics;
using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Boundaries;
using Aetheris.Continuum.Lattice;
using Aetheris.Continuum.Regions.Analytic;
using Aetheris.FEA.Analysis;
using Aetheris.FEA.Geometry;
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
    bool IncompatibleModes = true,
    IReadOnlyList<RefinementBox>? Refinement = null,
    SolidCellOrder CellOrder = SolidCellOrder.Linear)
{
    internal IReadOnlyList<DisplacementProbe> Probes { get; init; } = [];
    /// <summary>Shared by the solves of one adaptive study; null for a single solve.</summary>
    internal RefinementCache? Cache { get; init; }
    internal bool ShiftPlateGrid { get; init; }

    /// <summary>How far from a rigid restraint a stress must be, in metres, to count towards
    /// <see cref="LinearElasticAnalysisResult.PeakClearOfSupports"/>. Zero leaves no zone.</summary>
    public double SupportClearance { get; init; }

    /// <summary>Off while a study refines: it checks the peak it ends with.</summary>
    internal bool CheckYield { get; init; } = true;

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
        var cache = options.Cache ?? new RefinementCache();
        var grid = cache.Grid is { } known && cache.GridLattice == lattice ? known : ContinuumGridClassifier.Classify(region, lattice, 2);
        cache.Grid = grid; cache.GridLattice = lattice;
        var basis = CellBasis.Of(options.CellOrder);
        var mesh = options.Refinement is { Count: > 0 } boxes ? LeafMesh.Build(region, lattice, grid, boxes, cache, basis) : LeafMesh.Uniform(lattice, grid, basis);
        var domainTime = Stopwatch.GetElapsedTime(domainStart);

        var quadratureStart = Stopwatch.GetTimestamp();
        // Cells are independent and regions are read-only during classification, so the plans are built in
        // parallel into fixed slots and admitted in lattice order: the result does not depend on scheduling.
        var candidates = mesh.Leaves.Where(item => item.Classification != CellClassification.Outside).ToArray();
        var plans = new MechanicsQuadraturePlan[candidates.Length];
        Parallel.For(0, candidates.Length, index =>
        {
            var cell = candidates[index];
            MechanicsQuadraturePlan Build()
            {
                var plan = CreateQuadrature(region, cell, options.CutCellQuadraturePerAxis, options.CellOrder);
                if(plan.MaterialPoints.Count==0&&cell.Classification==CellClassification.Cut&&options.RetryEmptyCutCells)
                {
                    for(var order=Math.Max(options.CutCellQuadraturePerAxis+1,8);order<=32&&plan.MaterialPoints.Count==0;order*=2)plan=CreateQuadrature(region,cell,order,options.CellOrder);
                }
                return plan;
            }
            // A cached plan is reused only for cut leaves; its points are rebuilt from the same leaf, so positions match.
            plans[index] = cell.Classification == CellClassification.Cut
                ? cache.Plans.GetOrAdd((mesh.KeyOf(cell.Index), options.CutCellQuadraturePerAxis), _ => Build()) : Build();
        });
        var active = new List<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)>(candidates.Length);
        for (var index = 0; index < candidates.Length; index++)
            // Stiffness comes from the fitted rule, so a sliver whose sample grid misses it still carries its material.
            if (plans[index].IntegratedVolume > 0) active.Add((candidates[index], plans[index]));
        var quadratureTime = Stopwatch.GetElapsedTime(quadratureStart);
        if (active.Count == 0)
        {
            diagnostics.Add(new("fea-empty-domain", AnalysisDiagnosticSeverity.Error, "Continuum discretization admitted no occupied mechanics cells.", analysis.Provenance));
            return Failure(analysis, diagnostics);
        }

        var nodeKeys = active.SelectMany(item => mesh.Keys(item.Cell.Index)).Distinct().OrderBy(item => item.K).ThenBy(item => item.J).ThenBy(item => item.I).ToArray();
        var nodeId = new NodeTable(mesh, nodeKeys.Select((key, id) => (key, id)).ToDictionary(item => item.key, item => item.id));
        var nodes = nodeKeys.Select((key, id) => new MechanicsNode(id, NodePosition(mesh.NodeLattice, key))).ToArray();
        var authorityStart=Stopwatch.GetTimestamp();
        var hangingKeys = mesh.HangingNodes(nodeKeys, active.Select(item => item.Cell.Index).ToHashSet(), out var hangingWeights);
        var hanging = hangingKeys.ToDictionary(pair => nodeId[pair.Key], pair => (Parents: pair.Value.Select(key => nodeId[key]).ToArray(), Weights: hangingWeights[pair.Key]));
        var basisPlan=ImmersedNumericalLowering.PlanBasis(active,nodeId,nodes,hanging);
        var authorityTime=Stopwatch.GetElapsedTime(authorityStart);
        var rawDofs = checked(nodes.Length * 3);
        var dofs = checked(basisPlan.EffectiveNodeCount * 3);
        var matrix = new SparseSymmetricMatrix(dofs);
        var load = new double[dofs];
        var assemblyStart = Stopwatch.GetTimestamp();
        var constitutive = Constitutive(material.YoungsModulusPascal, material.PoissonRatio);
        var strains = new ElementStrains(constitutive, basis);
        // Each cell's matrix is its own work; full cells of one size share one. They are added in lattice order, so the
        // sums do not depend on scheduling.
        var cellMatrices = new double[active.Count][,];
        // Quadratic cells bend without extra modes.
        var elementStrains = options.IncompatibleModes && basis.Order == 1 ? strains : null;
        var fullCells = new Dictionary<(double, double, double), int>();
        var source = new int[active.Count];
        for (var index = 0; index < active.Count; index++)
        {
            var (cell, _) = active[index];
            var size = cell.Bounds.Max - cell.Bounds.Min;
            source[index] = index;
            if (cell.Classification != CellClassification.Inside) continue;
            var key = (Digits(size.X), Digits(size.Y), Digits(size.Z));
            if (!fullCells.TryAdd(key, index)) source[index] = fullCells[key];
        }
        Parallel.For(0, active.Count, index =>
        {
            if (source[index] == index)
            {
                double[,] Build() => CellStiffness(active[index].Cell.Bounds, active[index].Plan, constitutive, elementStrains, active[index].Cell.Index, basis);
                cellMatrices[index] = elementStrains is null && active[index].Cell.Classification == CellClassification.Cut ? cache.Stiffness.GetOrAdd(mesh.KeyOf(active[index].Cell.Index), _ => Build()) : Build();
            }
        });
        for (var index = 0; index < active.Count; index++)
        {
            var cell = active[index].Cell.Index;
            if (source[index] != index) elementStrains?.Share(active[source[index]].Cell.Index, cell);
            AddTransformedMatrix(matrix, nodeId.CellKeys(cell).Select(key => nodeId[key]).ToArray(), cellMatrices[source[index]], basisPlan.NodeMappings);
        }
        // Edges of equal cells differ in their last bits.
        static double Digits(double edge) => double.Round(edge / double.Pow(10, double.Floor(double.Log10(edge))), 11) * double.Pow(10, double.Floor(double.Log10(edge)));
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
            if(!resolved&&region is ICurvedBoundaryCapability walls&&walls.TryResolveCurvedBoundary(binding.Path,binding.ExactBrepFaceId,out var wall))
            {
                var planStart=Stopwatch.GetTimestamp();
                try{return boundaryPlans[key]=MechanicsBoundaryQuadrature.Create(wall,binding,mesh,active.Select(item=>item.Cell.Index).ToHashSet());}
                catch(MechanicsBoundaryLoweringException exception){diagnostics.Add(new(exception.Code,AnalysisDiagnosticSeverity.Error,exception.Message,binding.Provenance));return null;}
                finally{boundaryPlanTime+=Stopwatch.GetElapsedTime(planStart);}
            }
            if(!resolved){diagnostics.Add(new("fea-boundary-region-unresolved",AnalysisDiagnosticSeverity.Error,$"Semantic region '{binding.Path}' did not resolve to a flat, cylindrical, conical, spherical or toroidal face.",binding.Provenance));return null;}
            if(!domain.TryOrientFromMaterialSide(region,out domain)){diagnostics.Add(new("fea-material-side-ambiguity",AnalysisDiagnosticSeverity.Error,$"Semantic region '{binding.Path}' did not provide an unambiguous CIR material side.",binding.Provenance));return null;}
            try{var planStart=Stopwatch.GetTimestamp();var created=MechanicsBoundaryQuadrature.Create(domain,binding,active.Select(item=>item.Cell).ToArray(),basis);boundaryPlanTime+=Stopwatch.GetElapsedTime(planStart);boundaryPlans[key]=created;return created;}
            catch(MechanicsBoundaryLoweringException exception){diagnostics.Add(new(exception.Code,AnalysisDiagnosticSeverity.Error,exception.Message,binding.Provenance));return null;}
        }
        var loadAssemblyStart=Stopwatch.GetTimestamp();
        foreach (var boundaryLoad in analysis.Loads)
        {
            bool bearing=boundaryLoad.Kind==BoundaryLoadKind.Bearing;
            var plan=bearing?null:Plan(boundaryLoad.Region);
            if(!bearing && plan==null) continue;
            var contributions=bearing
                ?IntegrateBearing(analysis,boundaryLoad,nodeId,nodes,active.Select(item=>item.Cell.Index).ToHashSet(),diagnostics)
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
        foreach(var partial in analysis.Constraints.Where(c=>c.Components.Count<3&&constraintPlans[c.Id] is {Curved:true}))
            diagnostics.Add(new("fea-curved-partial-restraint",AnalysisDiagnosticSeverity.Error,$"'{partial.Id}' holds only {string.Join(", ",partial.Components.Order())} on a curved face. Fix all three components there, or put the restraint on a flat face.",partial.Provenance));
        if(diagnostics.Any(d=>d.Severity==AnalysisDiagnosticSeverity.Error)) return Failure(analysis,diagnostics);
        var boundaryChoices=SelectBoundaryEnforcement(analysis,constraintPlans,nodeId,nodes,basisPlan,active);
        var prescribed = ResolveConstraints(analysis,constraintPlans,nodeId,nodes,basisPlan,boundaryChoices,diagnostics,out var constrainedNodes);
        foreach(var constraint in analysis.Constraints)
        {
            var choice=boundaryChoices[constraint.Id];var plan=constraintPlans[constraint.Id];
            if(constraint.FoundationPascalPerMeter is double stiffness && plan!=null)
                AddFoundation(matrix,plan,nodeId,basisPlan.NodeMappings,stiffness);
            else if(choice.Kind==BoundaryEnforcementKind.SymmetricNitsche&&plan is not null)
                AddSymmetricNitsche(matrix,load,constraint,plan,nodeId,active,basisPlan.NodeMappings,constitutive,material.YoungsModulusPascal,choice.PenaltyScale);
        }
        var effectiveNodes=nodes.Where(n=>basisPlan.IsRetained(n.Id)).Select(n=>n.Position).ToArray();
        var rank=new SupportRank(effectiveNodes.Length);
        IEnumerable<int> Effective(CellIndex index)=>nodeId.CellKeys(index).SelectMany(key=>basisPlan.NodeMappings[nodeId[key]])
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
        var factorStart = Stopwatch.GetTimestamp();
        var csr = matrix.ToCsr();
        // Default: an exact sparse factor, with PCG verifying the residual. Jacobi PCG when the factor is refused
        // (too large or not positive definite) or Jacobi is asked for.
        var direct = options.ExperimentalPreconditioner is null or ExperimentalPreconditionerKind.SparseCholesky
            ? SparseCholeskyPreconditioner.TryCreate(csr, out _, nodes: effectiveNodes) : null;
        var factorTime = Stopwatch.GetElapsedTime(factorStart);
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
        IRecoveredStress recovered = basis.Order == 1 ? PatchRecovery.Recover(active, nodeId, expandedSolution, constitutive, strains, hanging)
            : new AveragedStress(active, nodeId, expandedSolution, strains);
        var supports = SupportZone.Of(analysis, constraintPlans, options.SupportClearance);
        var (recoveredPeak, clearPeak) = recovered.Peak(region, active, cache, supports);
        var farthest = FarthestInMaterial(region, active, nodeId, expandedSolution, cache);
        var leafEvidence = recovered.Indicators(active, nodeId, expandedSolution, constitutive, strains, material.YoungsModulusPascal, material.PoissonRatio);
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
        reactions=ReactionResult.ByCondition(analysis,reactions);
        var reaction = reactions.Aggregate(Vector3D.Zero, (sum, value) => sum + value.ForceNewton);
        double span=(region.Bounds.Max-region.Bounds.Min).Length;
        var equilibrium=AnalysisChecks.Balance(analysis,reaction,torque,loadEvidence,[],span,diagnostics);
        AnalysisChecks.CheckRange(analysis,farthest.DisplacementMeters.Length,span,
            (clearPeak??recoveredPeak)?.VonMisesPascal??fields.Max(f=>f.VonMisesPascal),diagnostics,options.CheckYield);
        var recoveryTime = Stopwatch.GetElapsedTime(recoveryStart);
        var fractions = active.Select(item => item.Plan.IntegratedVolume / CellVolume(item.Cell.Bounds)).Order().ToArray();
        var tiny = new TinyCellDiagnostics(fractions[0], fractions.Count(x => x < .01), fractions.Count(x => x < .05), fractions.Count(x => x < .10), fractions);
        var declared = loadEvidence.Sum(item=>item.ExpectedResultant.Length);
        var actual = loadEvidence.Sum(item=>item.IntegratedResultant.Length);
        var conditioning=rawMatrix.ConditioningProxy();
        var system = new SparseSystemMetrics(dofs, rawMatrix.Nonzeros, rawMatrix.MaximumAsymmetry(), rawMatrix.IsFinite(), true, actual, declared == 0 ? 0 : double.Abs(actual - declared),mesh.CutLeafCount,spd,rawDofs,prescribed.Count,basisPlan.Extensions.Count*3,conditioning.MinimumDiagonal,conditioning.MaximumDiagonal,conditioning.DiagonalRatio,conditioning.MinimumRowNorm,conditioning.MaximumRowNorm,conditioning.RowNormRatio);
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
            new(domainTime,quadratureTime,assemblyTime,boundaryTime,convergence.Runtime,recoveryTime,sparseBytes,resultBytes,semanticFaceTime,boundaryPlanTime,loadAssemblyTime,constraintTime){Factorization=factorTime,FactorNonzeros=direct?.FactorNonzeros??0},diagnostics,loadEvidence,lowering,energy,reportedStressProbes,strainFields,stressFields)
            {
                RecoveredPeakStress=wantsStress?recoveredPeak:null,
                PeakClearOfSupports=wantsStress?clearPeak:null,
                LargestDisplacement=analysis.RequestedFields.Contains(AnalysisResultField.Displacement)?farthest:null,
                Leaves=supports.IsEmpty?leafEvidence:leafEvidence.Select(leaf=>supports.Reaches(leaf.Bounds)?leaf with{NearSupport=true}:leaf).ToArray(),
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
                var shape=basis.Shape(x,y,z);
                double value=0;
                int j=0;
                foreach(var key in nodeId.CellKeys(cell.Index))
                    value+=shape[j++]*expandedSolution[3*nodeId[key]+(int)probe.Axis];
                return value;
            }
            return null;
        }
    }

    /// <summary>
    /// Integration over one lattice cell. A full cell uses 2x2x2 Gauss. A cut cell gets a moment-fitted rule: the 27
    /// Gauss–Legendre nodes of the whole cell, weighted so that every triquadratic polynomial integrates as it does over
    /// the occupied part. Every stiffness integrand of the cell (products of trilinear and incompatible-mode gradients)
    /// is triquadratic, so the cell stiffness is exact up to the moments, and constant strain is reproduced exactly on
    /// a cut cell. The moments come from adaptive bisection toward the surface (<see cref="FittedCutRule"/>). The
    /// occupied midpoints of a <paramref name="cutSamplesPerAxis"/> grid are kept as material sample points.
    /// </summary>
    public static MechanicsQuadraturePlan CreateQuadrature(IContinuumRegion region, ContinuumCell cell, int cutSamplesPerAxis, SolidCellOrder order = SolidCellOrder.Linear)
    {
        var basis = CellBasis.Of(order);
        var volume = CellVolume(cell.Bounds);
        if (cell.Classification == CellClassification.Inside)
        {
            if (order != SolidCellOrder.Linear)
            {
                var gauss = CellBasis.Gauss(basis.FullCellPoints);
                var full = (from z in gauss from y in gauss from x in gauss
                    select new MechanicsQuadraturePoint(ToPhysical(cell.Bounds, x.X, y.X, z.X), volume * x.W * y.W * z.W / 8, x.X, y.X, z.X)).ToArray();
                return new("Q2-3x3x3-Gauss-full-cell", full, volume, true);
            }
            var g = 1 / double.Sqrt(3);
            var points = new List<MechanicsQuadraturePoint>(8);
            foreach (var z in new[] {-g,g}) foreach (var y in new[] {-g,g}) foreach (var x in new[] {-g,g})
                points.Add(new(ToPhysical(cell.Bounds, x,y,z), volume/8, x,y,z));
            return new("Q1-2x2x2-Gauss-full-cell-cached-pattern", points, volume, true);
        }
        if (cutSamplesPerAxis < 2) throw new ArgumentOutOfRangeException(nameof(cutSamplesPerAxis));
        var material = new List<MechanicsQuadraturePoint>();
        var n = cutSamplesPerAxis;
        var weight = volume/(n*n*n);
        for (var k=0;k<n;k++) for(var j=0;j<n;j++) for(var i=0;i<n;i++)
        {
            var xi=-1+(2d*(i+.5)/n); var eta=-1+(2d*(j+.5)/n); var zeta=-1+(2d*(k+.5)/n);
            var point=ToPhysical(cell.Bounds,xi,eta,zeta);
            if(region.Classify(point)!=ContinuumPointClassification.Outside) material.Add(new(point,weight,xi,eta,zeta));
        }
        var (fitted,occupied)=FittedCutRule.Create(region,cell.Bounds,basis.CutCellPoints);
        if(!(occupied>0)) return new($"Q1-occupied-subcell-midpoint-{n}x{n}x{n}",material,material.Count*weight,false);
        return new($"Q{2*basis.Order}-moment-fitted-{fitted.Count}-point-cut-cell(depth {FittedCutRule.Depth}); samples {n}x{n}x{n}",fitted,occupied,false){MaterialPoints=material};
    }

    /// <summary>
    /// Moment-fitted 27-point rule for the occupied part of a cut cell. The occupied region is resolved by boxes that
    /// bisect toward the surface, with classifications cached on a fixed lattice:
    /// <list type="bullet">
    /// <item>A box whose 27 lattice points agree is wholly inside or outside; Simpson's rule is exact there for every triquadratic.</item>
    /// <item>A mixed box whose surface crossings (bisected along its lattice edges) are coplanar, with every lattice label on the
    /// matching side, is clipped by that plane and integrated with Gauss rules along the plane's dominant axis, up to
    /// a quadratic surface through the same crossings when they are not flat. A curved or planar surface needs few levels.</item>
    /// <item>Any other mixed box (an edge, corner or thin wall) splits, and at the finest depth contributes its occupied lattice points.</item>
    /// </list>
    /// The fitted weight of Gauss node i is the integral of its Lagrange polynomial over the occupied region.
    /// </summary>
    internal static class FittedCutRule
    {
        public const int Depth = 4;
        private const int MinimumSplitDepth = 1;
        /// <summary>Bisections of a surface crossing before the flatness test: enough to accept or refuse a plane.</summary>
        private const int CrossingBisections = 7;
        /// <summary>Bisections of an accepted flat crossing. The plane is then placed to about 1e-6 of a cell, near the
        /// regions' own 1e-9 m boundary band; the seven above would leave a volume error of about 1e-3.</summary>
        private const int FlatCrossingBisections = 17;
        /// <summary>How far inside its cell a boundary point is relabelled, as a fraction of the half edge and in metres.
        /// It must clear the regions' boundary band.</summary>
        private const double InteriorNudge = 1e-5, MinimumInteriorNudgeMeters = 4e-9;
        private const double PlanarTolerance = .02;
        /// <summary>A quadratic correction larger than this many plane misfits where the surface crosses the box is an extrapolation, not a fit.</summary>
        private const double BendLimit = 3;
        private static readonly double[] Simpson = [1d / 3, 4d / 3, 1d / 3];
        private static readonly (double X, double W)[] Gauss2 = CellBasis.Gauss(2), Gauss3 = CellBasis.Gauss(3), Gauss7 = CellBasis.Gauss(7);
        // The linear cell's three-point rule keeps its historical digits.
        private static readonly double[] Three = [-double.Sqrt(.6), 0, double.Sqrt(.6)];
        private static readonly (double X, double W)[] Gauss4 = GaussLegendre(4);
        private static readonly (double X, double W)[] Gauss5 = GaussLegendre(5);

        private static (double, double)[] GaussLegendre(int n)
        {
            var result = new (double, double)[n];
            for (int i = 0; i < n; i++)
            {
                double x = Math.Cos(Math.PI * (i + .75) / (n + .5)), dp = 0;
                for (int it = 0; it < 100; it++)
                {
                    double p0 = 1, p1 = x;
                    for (int k = 2; k <= n; k++) (p0, p1) = (p1, ((2 * k - 1) * x * p1 - (k - 1) * p0) / k);
                    dp = n * (x * p1 - p0) / (x * x - 1);
                    var dx = p1 / dp; x -= dx;
                    if (Math.Abs(dx) < 1e-15) break;
                }
                result[i] = (x, 2 / ((1 - x * x) * dp * dp));
            }
            return result;
        }

        private static double Lagrange(double[] nodes, int k, double t)
        {
            double value = 1;
            for (int m = 0; m < nodes.Length; m++) if (m != k) value *= (t - nodes[m]) / (nodes[k] - nodes[m]);
            return value;
        }

        public static (List<MechanicsQuadraturePoint> Rule, double Volume) Create(IContinuumRegion region, BoundingBox3D bounds, int count = 3)
        {
            // `count` nodes per axis fit every polynomial of degree count - 1 in each coordinate.
            var nodes = count == 3 ? Three : CellBasis.Gauss(count).Select(g => g.X).ToArray();
            bool higher = count > 3;
            int span = 1 << (Depth + 1);
            double Coordinate(int i) => -1 + 2d * i / span;
            bool At(double xi, double eta, double zeta) => region.Classify(ToPhysical(bounds, xi, eta, zeta)) != ContinuumPointClassification.Outside;
            // Lattice labels: +1 inside, -1 outside, 0 on the boundary. A surface that only touches a box at its
            // lattice points does not make it mixed. A boundary point on the cell's own boundary is relabelled from just
            // inside the cell: a body face lying on a cell face bounds the cell, it does not cut it, and leaving it 0
            // would put the face's points on the wrong side of any plane that does.
            double nudgeX = Nudge(bounds.Max.X - bounds.Min.X), nudgeY = Nudge(bounds.Max.Y - bounds.Min.Y), nudgeZ = Nudge(bounds.Max.Z - bounds.Min.Z);
            static double Nudge(double edge) => double.Max(InteriorNudge, 2 * MinimumInteriorNudgeMeters / edge);
            double Inward(int i, double nudge) => i == 0 ? -1 + nudge : i == span ? 1 - nudge : Coordinate(i);
            var cache = new Dictionary<int, sbyte>();
            sbyte Label(int i, int j, int k)
            {
                int key = (k * (span + 1) + j) * (span + 1) + i;
                if (!cache.TryGetValue(key, out var known))
                    cache[key] = known = region.Classify(ToPhysical(bounds, Coordinate(i), Coordinate(j), Coordinate(k))) switch
                    {
                        ContinuumPointClassification.Inside => (sbyte)1,
                        ContinuumPointClassification.Outside => (sbyte)-1,
                        _ => i % span != 0 && j % span != 0 && k % span != 0 ? (sbyte)0
                            : region.Classify(ToPhysical(bounds, Inward(i, nudgeX), Inward(j, nudgeY), Inward(k, nudgeZ))) switch
                            {
                                ContinuumPointClassification.Inside => (sbyte)1,
                                ContinuumPointClassification.Outside => (sbyte)-1,
                                _ => (sbyte)0,
                            },
                    };
                return known;
            }
            var weights = new double[count * count * count];
            double[] lx = new double[count], ly = new double[count], lz = new double[count];
            double volume = 0;
            void Accumulate(double xi, double eta, double zeta, double w)
            {
                volume += w;
                for (int q = 0; q < count; q++) { lx[q] = Lagrange(nodes, q, xi); ly[q] = Lagrange(nodes, q, eta); lz[q] = Lagrange(nodes, q, zeta); }
                for (int c = 0; c < count; c++) { var lc = lz[c] * w;
                    for (int b = 0; b < count; b++) { var lb = ly[b] * lc;
                        for (int a = 0; a < count; a++) weights[(c * count + b) * count + a] += lx[a] * lb; } }
            }
            ((double X, double Y, double Z) Inside, (double X, double Y, double Z) Outside) Bisect(
                ((double X, double Y, double Z) Inside, (double X, double Y, double Z) Outside) bracket, int steps)
            {
                for (int step = 0; step < steps; step++)
                {
                    var mid = Middle(bracket);
                    if (At(mid.X, mid.Y, mid.Z)) bracket.Inside = mid; else bracket.Outside = mid;
                }
                return bracket;
            }
            static (double X, double Y, double Z) Middle(((double X, double Y, double Z) Inside, (double X, double Y, double Z) Outside) b) =>
                ((b.Inside.X + b.Outside.X) / 2, (b.Inside.Y + b.Outside.Y) / 2, (b.Inside.Z + b.Outside.Z) / 2);
            var coarse = new Dictionary<int, ((double X, double Y, double Z) Inside, (double X, double Y, double Z) Outside)>();
            var fine = new Dictionary<int, (double X, double Y, double Z)>();
            bool TryPlanar(int i0, int j0, int k0, int size, sbyte[] labels)
            {
                int half = size / 2;
                var brackets = new List<(int Key, ((double X, double Y, double Z) Inside, (double X, double Y, double Z) Outside) Bracket)>();
                for (int c = 0; c < 3; c++) for (int b = 0; b < 3; b++) for (int a = 0; a < 3; a++)
                    for (int axis = 0; axis < 3; axis++)
                    {
                        int a2 = a + (axis == 0 ? 1 : 0), b2 = b + (axis == 1 ? 1 : 0), c2 = c + (axis == 2 ? 1 : 0);
                        if (a2 > 2 || b2 > 2 || c2 > 2) continue;
                        sbyte lp = labels[(c * 3 + b) * 3 + a], lq = labels[(c2 * 3 + b2) * 3 + a2];
                        if (lp * lq >= 0) continue;
                        bool p = lp > 0;
                        (double X, double Y, double Z) inside = (Coordinate(i0 + a * half), Coordinate(j0 + b * half), Coordinate(k0 + c * half));
                        (double X, double Y, double Z) outside = (Coordinate(i0 + a2 * half), Coordinate(j0 + b2 * half), Coordinate(k0 + c2 * half));
                        if (!p) (inside, outside) = (outside, inside);
                        // Neighbouring boxes of one size share edges; each crossing is found once.
                        int edge = ((((k0 + c * half) * (span + 1) + j0 + b * half) * (span + 1) + i0 + a * half) * 3 + axis) * (span + 1) + half;
                        if (!coarse.TryGetValue(edge, out var bracket)) coarse[edge] = bracket = Bisect((inside, outside), CrossingBisections);
                        brackets.Add((edge, bracket));
                    }
                var crossings = brackets.Select(item => Middle(item.Bracket)).ToList();
                for (int c = 0; c < 3; c++) for (int b = 0; b < 3; b++) for (int a = 0; a < 3; a++)
                    if (labels[(c * 3 + b) * 3 + a] == 0) crossings.Add((Coordinate(i0 + a * half), Coordinate(j0 + b * half), Coordinate(k0 + c * half)));
                if (crossings.Count < 3) return false;
                double extent = 2d * size / span, tolerance = PlanarTolerance * extent;
                var (cx, cy, cz, normal, misfit) = FitPlane(crossings);
                if (misfit > tolerance) return false;
                // Accepted as nearly flat: place the crossings precisely.
                for (int b = 0; b < brackets.Count; b++)
                {
                    if (!fine.TryGetValue(brackets[b].Key, out var middle))
                        fine[brackets[b].Key] = middle = Middle(Bisect(brackets[b].Bracket, FlatCrossingBisections - CrossingBisections));
                    crossings[b] = middle;
                }
                (cx, cy, cz, normal, misfit) = FitPlane(crossings);
                if (misfit > tolerance) return false;
                // Orient the normal outward from the material, and require every lattice label to agree with the plane.
                double Side(double x, double y, double z) => normal[0] * (x - cx) + normal[1] * (y - cy) + normal[2] * (z - cz);
                double insideSum = 0;
                for (int c = 0; c < 3; c++) for (int b = 0; b < 3; b++) for (int a = 0; a < 3; a++)
                    insideSum += labels[(c * 3 + b) * 3 + a] * Side(Coordinate(i0 + a * half), Coordinate(j0 + b * half), Coordinate(k0 + c * half));
                if (insideSum > 0) for (int r = 0; r < 3; r++) normal[r] = -normal[r];
                for (int c = 0; c < 3; c++) for (int b = 0; b < 3; b++) for (int a = 0; a < 3; a++)
                {
                    var side = Side(Coordinate(i0 + a * half), Coordinate(j0 + b * half), Coordinate(k0 + c * half));
                    var label = labels[(c * 3 + b) * 3 + a];
                    if (label == 0 ? Math.Abs(side) > tolerance : Math.Abs(side) > tolerance && (side < 0) != (label > 0)) return false;
                }
                // Integrate the box on the material side of the plane exactly. Over the transverse face the clipped
                // column is either full or partial; each part is a convex polygon, fanned into triangles and
                // integrated with collapsed Gauss rules (degree 7 where the column ends on the plane), with exact
                // 2-point Gauss along the column.
                int main = Math.Abs(normal[0]) >= Math.Abs(normal[1]) && Math.Abs(normal[0]) >= Math.Abs(normal[2]) ? 0 : Math.Abs(normal[1]) >= Math.Abs(normal[2]) ? 1 : 2;
                int u = (main + 1) % 3, v = (main + 2) % 3;
                double[] lo = [Coordinate(i0), Coordinate(j0), Coordinate(k0)], hi = [Coordinate(i0 + size), Coordinate(j0 + size), Coordinate(k0 + size)];
                double[] center = [cx, cy, cz];
                // cut(u,v) = c0 + cu u + cv v; material is w < cut when normal[main] > 0, else w > cut.
                double cu = -normal[u] / normal[main], cv = -normal[v] / normal[main];
                double c0 = center[main] - cu * center[u] - cv * center[v];
                bool below = normal[main] > 0;
                // A chord always errs to one side of an arc, so a curved surface is followed to second order: the same
                // crossings, as a height over the transverse face, correct the plane by a quadratic.
                double uc = (lo[u] + hi[u]) / 2, vc = (lo[v] + hi[v]) / 2, reach = extent / 2;
                double[] At3((double X, double Y, double Z) p) => [p.X, p.Y, p.Z];
                var bend = misfit <= 1e-5 * extent ? null : FitBend(crossings.Select(At3).Select(p =>
                    ((p[u] - uc) / reach, (p[v] - vc) / reach, p[main] - (c0 + cu * p[u] + cv * p[v]))).ToList());
                double Bend(double pu, double pv)
                {
                    if (bend is null) return 0;
                    double a = (pu - uc) / reach, b = (pv - vc) / reach;
                    return bend[0] + bend[1] * a + bend[2] * b + bend[3] * a * a + bend[4] * a * b + bend[5] * b * b;
                }
                var square = new List<(double U, double V)> { (lo[u], lo[v]), (hi[u], lo[v]), (hi[u], hi[v]), (lo[u], hi[v]) };
                // Half-planes in (u,v): cut > lo[main] and cut < hi[main].
                var aboveLow = Clip(square, c0 - lo[main], cu, cv);
                var partial = Clip(aboveLow, hi[main] - c0, -cu, -cv);
                var full = below ? Clip(square, c0 - hi[main], cu, cv) : Clip(square, lo[main] - c0, -cu, -cv);
                var point = new double[3];
                void Column(double pu, double pv, double area, bool clipped)
                {
                    double a0 = lo[main], a1 = hi[main];
                    if (clipped) { var cut = Math.Clamp(c0 + cu * pu + cv * pv + Bend(pu, pv), a0, a1); if (below) a1 = cut; else a0 = cut; }
                    double hw = (a1 - a0) / 2;
                    if (!(hw > 0)) return;
                    point[u] = pu; point[v] = pv;
                    foreach (var (at, share) in higher ? Gauss3 : Gauss2)
                    {
                        point[main] = a0 + (at + 1) * hw;
                        Accumulate(point[0], point[1], point[2], area * hw * share);
                    }
                }
                // Trust the quadratic only if it stays near the plane wherever the surface crosses the box.
                if (partial.Any(p => Math.Abs(Bend(p.U, p.V)) > BendLimit * misfit / Math.Abs(normal[main]))) bend = null;
                Polygon(full, higher ? 5 : 4, (pu, pv, w) => Column(pu, pv, w, false));
                Polygon(partial, higher ? 7 : 5, (pu, pv, w) => Column(pu, pv, w, true));
                return true;
            }
            void Box(int i0, int j0, int k0, int size, int depth)
            {
                int half = size / 2, inside = 0, outside = 0;
                var labels = new sbyte[27];
                for (int c = 0; c < 3; c++) for (int b = 0; b < 3; b++) for (int a = 0; a < 3; a++)
                {
                    var label = labels[(c * 3 + b) * 3 + a] = Label(i0 + a * half, j0 + b * half, k0 + c * half);
                    if (label > 0) inside++; else if (label < 0) outside++;
                }
                bool uniform = inside == 0 || outside == 0;
                if (uniform && depth >= MinimumSplitDepth)
                {
                    if (inside == 0) return;
                    for (int q = 0; q < 27; q++) labels[q] = 1;
                }
                else
                {
                    if (!uniform && depth >= MinimumSplitDepth && TryPlanar(i0, j0, k0, size, labels)) return;
                    if (depth < Depth)
                    {
                        for (int c = 0; c < 2; c++) for (int b = 0; b < 2; b++) for (int a = 0; a < 2; a++)
                            Box(i0 + a * half, j0 + b * half, k0 + c * half, half, depth + 1);
                        return;
                    }
                }
                double r = (double)size / span;
                if (higher && (inside == 0 || outside == 0))
                {
                    // Wholly inside: Simpson's rule stops at cubics.
                    double x0 = Coordinate(i0) + r, y0 = Coordinate(j0) + r, z0 = Coordinate(k0) + r;
                    foreach (var (z, wz) in Gauss3) foreach (var (y, wy) in Gauss3) foreach (var (x, wx) in Gauss3)
                        Accumulate(x0 + r * x, y0 + r * y, z0 + r * z, wx * wy * wz * r * r * r);
                    return;
                }
                for (int c = 0; c < 3; c++) for (int b = 0; b < 3; b++) for (int a = 0; a < 3; a++)
                    if (labels[(c * 3 + b) * 3 + a] >= 0)
                        Accumulate(Coordinate(i0 + a * half), Coordinate(j0 + b * half), Coordinate(k0 + c * half), (labels[(c * 3 + b) * 3 + a] > 0 ? 1 : .5) * Simpson[a] * Simpson[b] * Simpson[c] * r * r * r);
            }
            Box(0, 0, 0, span, 0);
            var scale = CellVolume(bounds) / 8;
            var rule = new List<MechanicsQuadraturePoint>(27);
            for (int c = 0; c < count; c++) for (int b = 0; b < count; b++) for (int a = 0; a < count; a++)
                rule.Add(new(ToPhysical(bounds, nodes[a], nodes[b], nodes[c]), weights[(c * count + b) * count + a] * scale, nodes[a], nodes[b], nodes[c]));
            return (rule, volume * scale);
        }

        /// <summary>Least-squares plane through points: centroid, unit normal, and the largest distance of any point from it.</summary>
        private static (double X, double Y, double Z, double[] Normal, double Misfit) FitPlane(List<(double X, double Y, double Z)> points)
        {
            double cx = points.Average(p => p.X), cy = points.Average(p => p.Y), cz = points.Average(p => p.Z);
            var m = new double[3, 3];
            foreach (var (x, y, z) in points)
            {
                double[] d = [x - cx, y - cy, z - cz];
                for (int r = 0; r < 3; r++) for (int q = 0; q < 3; q++) m[r, q] += d[r] * d[q];
            }
            var normal = SmallestEigenvector(m);
            return (cx, cy, cz, normal, points.Max(p => Math.Abs(normal[0] * (p.X - cx) + normal[1] * (p.Y - cy) + normal[2] * (p.Z - cz))));
        }

        /// <summary>Least-squares quadratic (1, a, b, a², ab, b²) through height samples over [-1, 1]², or null for too few samples.
        /// A small ridge leaves undetermined directions flat.</summary>
        private static double[]? FitBend(List<(double A, double B, double Height)> samples)
        {
            if (samples.Count < 6) return null;
            var m = new double[6, 7];
            foreach (var (a, b, height) in samples)
            {
                double[] row = [1, a, b, a * a, a * b, b * b];
                for (int r = 0; r < 6; r++) { for (int q = 0; q < 6; q++) m[r, q] += row[r] * row[q]; m[r, 6] += row[r] * height; }
            }
            for (int r = 0; r < 6; r++) m[r, r] += 1e-7 * samples.Count;
            // The matrix is positive definite, so elimination needs no pivoting.
            for (int c = 0; c < 6; c++) for (int r = c + 1; r < 6; r++)
            {
                double f = m[r, c] / m[c, c];
                for (int q = c; q < 7; q++) m[r, q] -= f * m[c, q];
            }
            var x = new double[6];
            for (int r = 5; r >= 0; r--) { x[r] = m[r, 6]; for (int q = r + 1; q < 6; q++) x[r] -= m[r, q] * x[q]; x[r] /= m[r, r]; }
            return x;
        }

        /// <summary>Sutherland–Hodgman: the part of a convex polygon where a + b u + c v >= 0.</summary>
        private static List<(double U, double V)> Clip(List<(double U, double V)> polygon, double a, double b, double c)
        {
            var result = new List<(double, double)>(polygon.Count + 1);
            for (int i = 0; i < polygon.Count; i++)
            {
                var p = polygon[i]; var q = polygon[(i + 1) % polygon.Count];
                double fp = a + b * p.U + c * p.V, fq = a + b * q.U + c * q.V;
                if (fp >= 0) result.Add(p);
                if ((fp >= 0) != (fq >= 0)) { var t = fp / (fp - fq); result.Add((p.U + t * (q.U - p.U), p.V + t * (q.V - p.V))); }
            }
            return result;
        }

        /// <summary>Collapsed n x n Gauss over a convex polygon fanned into triangles; exact to polynomial degree 2n-2.</summary>
        private static void Polygon(List<(double U, double V)> polygon, int n, Action<double, double, double> visit)
        {
            if (polygon.Count < 3) return;
            var rule = n switch { 4 => Gauss4, 5 => Gauss5, _ => Gauss7 };
            var origin = polygon[0];
            for (int t = 1; t + 1 < polygon.Count; t++)
            {
                var p1 = polygon[t]; var p2 = polygon[t + 1];
                double e1u = p1.U - origin.U, e1v = p1.V - origin.V, e2u = p2.U - origin.U, e2v = p2.V - origin.V;
                double area2 = Math.Abs(e1u * e2v - e1v * e2u);
                if (area2 == 0) continue;
                foreach (var (ga, wa) in rule) foreach (var (gb, wb) in rule)
                {
                    // Duffy: a, b in [0,1]; s = a, r = b (1 - a); Jacobian (1 - a).
                    double a = (ga + 1) / 2, b = (gb + 1) / 2, s = a, r = b * (1 - a);
                    visit(origin.U + s * e1u + r * e2u, origin.V + s * e1v + r * e2v, wa * wb / 4 * (1 - a) * area2);
                }
            }
        }

        /// <summary>Unit eigenvector of the smallest eigenvalue of a symmetric 3x3 matrix (cyclic Jacobi).</summary>
        private static double[] SmallestEigenvector(double[,] a)
        {
            var m = (double[,])a.Clone();
            var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            for (int sweep = 0; sweep < 32; sweep++)
            {
                double off = Math.Abs(m[0, 1]) + Math.Abs(m[0, 2]) + Math.Abs(m[1, 2]);
                if (off < 1e-30) break;
                for (int p = 0; p < 2; p++) for (int q = p + 1; q < 3; q++)
                {
                    if (Math.Abs(m[p, q]) < 1e-300) continue;
                    double theta = (m[q, q] - m[p, p]) / (2 * m[p, q]);
                    double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1)); if (theta == 0) t = 1;
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < 3; k++) { double mkp = m[k, p], mkq = m[k, q]; m[k, p] = c * mkp - s * mkq; m[k, q] = s * mkp + c * mkq; }
                    for (int k = 0; k < 3; k++) { double mpk = m[p, k], mqk = m[q, k]; m[p, k] = c * mpk - s * mqk; m[q, k] = s * mpk + c * mqk; }
                    for (int k = 0; k < 3; k++) { double vkp = v[k, p], vkq = v[k, q]; v[k, p] = c * vkp - s * vkq; v[k, q] = s * vkp + c * vkq; }
                }
            }
            int min = m[0, 0] <= m[1, 1] && m[0, 0] <= m[2, 2] ? 0 : m[1, 1] <= m[2, 2] ? 1 : 2;
            double[] result = [v[0, min], v[1, min], v[2, min]];
            var length = Math.Sqrt(result.Sum(x => x * x));
            for (int k = 0; k < 3; k++) result[k] /= length;
            return result;
        }
    }

    private static void AddTransformedMatrix(SparseSymmetricMatrix matrix,IReadOnlyList<int> rawNodeIds,double[,] local,IReadOnlyDictionary<int,IReadOnlyList<(int EffectiveNode,double Weight)>> mappings)
    {
        // Combine the cell's nodes into the unknowns they follow before touching the sparse rows: an aggregated node
        // follows a whole cell of others, and adding every product on its own costs more than the solve.
        int nodes=rawNodeIds.Count;
        var unknowns=new SortedSet<int>();
        foreach(var id in rawNodeIds)foreach(var (target,_) in mappings[id])unknowns.Add(target);
        var order=unknowns.ToArray();int size=3*order.Length;
        var combined=local;
        if(!(order.Length==nodes&&order.SequenceEqual(rawNodeIds.Select(id=>mappings[id].Count==1&&mappings[id][0].Weight==1?mappings[id][0].EffectiveNode:-1))))
        {
            var maps=rawNodeIds.Select(id=>mappings[id].Select(m=>(At:3*Array.BinarySearch(order,m.EffectiveNode),m.Weight)).ToArray()).ToArray();
            var half=new double[3*nodes,size];
            for(var a=0;a<3*nodes;a++)for(var b=0;b<3*nodes;b++){var value=local[a,b];if(value!=0)foreach(var (at,weight) in maps[b/3])half[a,at+b%3]+=value*weight;}
            combined=new double[size,size];
            for(var a=0;a<3*nodes;a++)foreach(var (at,weight) in maps[a/3])for(var b=0;b<size;b++)combined[at+a%3,b]+=weight*half[a,b];
        }
        for(var a=0;a<size;a++)for(var b=0;b<size;b++)matrix.Add(3*order[a/3]+a%3,3*order[b/3]+b%3,combined[a,b]);
    }

    private static void AddTransformedLoad(double[] load,IReadOnlyList<int> rawNodeIds,IReadOnlyList<double> local,IReadOnlyDictionary<int,IReadOnlyList<(int EffectiveNode,double Weight)>> mappings)
    {for(var a=0;a<local.Count;a++)foreach(var mapped in mappings[rawNodeIds[a/3]])load[3*mapped.EffectiveNode+a%3]+=mapped.Weight*local[a];}

    private static double[] ExpandSolution(IReadOnlyList<double> effective,int rawNodes,IReadOnlyDictionary<int,IReadOnlyList<(int EffectiveNode,double Weight)>> mappings)
    {
        var raw=new double[rawNodes*3];
        for(var node=0;node<rawNodes;node++)foreach(var mapped in mappings[node])for(var component=0;component<3;component++)raw[3*node+component]+=mapped.Weight*effective[3*mapped.EffectiveNode+component];
        return raw;
    }

    private static (double X,double Y,double Z) Natural(BoundingBox3D bounds,Point3D point)=>(2*(point.X-bounds.Min.X)/(bounds.Max.X-bounds.Min.X)-1,2*(point.Y-bounds.Min.Y)/(bounds.Max.Y-bounds.Min.Y)-1,2*(point.Z-bounds.Min.Z)/(bounds.Max.Z-bounds.Min.Z)-1);
    private static double Component(Vector3D vector,int component)=>component switch{0=>vector.X,1=>vector.Y,_=>vector.Z};
    private static double Dot(IReadOnlyList<double> left,IReadOnlyList<double> right){var value=0d;for(var i=0;i<left.Count;i++)value+=left[i]*right[i];return value;}

    private static double IntegratedStrainEnergy(IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,NodeTable nodeId,IReadOnlyList<double> solution,double[,] d,ElementStrains strains)
    {
        var total=0d;
        foreach(var item in active)
        {
            var ids=nodeId.CellKeys(item.Cell.Index).Select(key=>nodeId[key]).ToArray();
            foreach(var point in item.Plan.Points)
            {
                var strain=strains.Strain(item.Cell.Index,item.Cell.Bounds,point.Xi,point.Eta,point.Zeta,Local(ids,solution));var stress=new double[6];for(var i=0;i<6;i++)for(var j=0;j<6;j++)stress[i]+=d[i,j]*strain[j];
                total+=.5*strain.Select((value,index)=>value*stress[index]).Sum()*point.Weight;
            }
        }
        return total;
    }

    private static IReadOnlyList<ExactStressProbe> CreateValidationStressProbes(LinearElasticAnalysisIr analysis,Transform3D? transform,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,NodeTable nodeId,IReadOnlyList<double> solution,double[,] d,IReadOnlyList<BoundaryLoadEvidence> loads,ElementStrains strains)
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

    private static SymmetricTensor? StressAt(Point3D point,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,NodeTable nodeId,IReadOnlyList<double> solution,double[,] d,ElementStrains strains)
    {
        const double tolerance=1e-12;var item=active.Where(x=>point.X>=x.Cell.Bounds.Min.X-tolerance&&point.X<=x.Cell.Bounds.Max.X+tolerance&&point.Y>=x.Cell.Bounds.Min.Y-tolerance&&point.Y<=x.Cell.Bounds.Max.Y+tolerance&&point.Z>=x.Cell.Bounds.Min.Z-tolerance&&point.Z<=x.Cell.Bounds.Max.Z+tolerance).OrderBy(x=>x.Cell.Index.K).ThenBy(x=>x.Cell.Index.J).ThenBy(x=>x.Cell.Index.I).Cast<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)?>().FirstOrDefault();
        if(item is null)return null;var cell=item.Value.Cell;var natural=Natural(cell.Bounds,point);var ids=nodeId.CellKeys(cell.Index).Select(key=>nodeId[key]).ToArray();var strain=strains.Strain(cell.Index,cell.Bounds,natural.X,natural.Y,natural.Z,Local(ids,solution));var stress=new double[6];for(var i=0;i<6;i++)for(var j=0;j<6;j++)stress[i]+=d[i,j]*strain[j];return new(stress[0],stress[1],stress[2],stress[3],stress[4],stress[5]);
    }

    private static double[] Local(int[] ids, IReadOnlyList<double> solution)
    {
        var local = new double[3 * ids.Length];
        for (var i = 0; i < local.Length; i++) local[i] = solution[3 * ids[i / 3] + i % 3];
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
    internal static double[,] CellStiffness(BoundingBox3D bounds, MechanicsQuadraturePlan plan, double[,] d, ElementStrains? strains = null, CellIndex index = default, CellBasis? basis = null)
    {
        if (basis is { Order: > 1 }) return CellStiffness(bounds, plan, d, basis);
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

    private static double[,] CellStiffness(BoundingBox3D bounds, MechanicsQuadraturePlan plan, double[,] d, CellBasis basis)
    {
        int count = basis.DegreesOfFreedom;
        var k = new double[count, count];
        var flat = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref k[0, 0], count * count);
        Span<double> stress = stackalloc double[6];
        foreach (var point in plan.Points)
        {
            var b = basis.StrainMatrix(bounds, point.Xi, point.Eta, point.Zeta);
            var strain = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref b[0, 0], 6 * count);
            for (int i = 0; i < count; i++)
            {
                for (int r = 0; r < 6; r++)
                {
                    double sum = 0;
                    for (int m = 0; m < 6; m++) sum += d[r, m] * strain[m * count + i];
                    stress[r] = sum * point.Weight;
                }
                // The lower triangle, a whole row at a time.
                for (int r = 0; r < 6; r++)
                    if (stress[r] != 0) AddScaled(strain.Slice(r * count, i + 1), stress[r], flat.Slice(i * count, i + 1));
            }
        }
        for (int i = 0; i < count; i++) for (int j = 0; j < i; j++) k[j, i] = k[i, j];
        return k;

        static void AddScaled(ReadOnlySpan<double> x, double scale, Span<double> y)
        {
            int width = System.Numerics.Vector<double>.Count, i = 0;
            var factor = new System.Numerics.Vector<double>(scale);
            for (; i <= x.Length - width; i += width)
                (new System.Numerics.Vector<double>(y.Slice(i, width)) + factor * new System.Numerics.Vector<double>(x.Slice(i, width))).CopyTo(y[i..]);
            for (; i < x.Length; i++) y[i] += scale * x[i];
        }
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
    private sealed class PatchRecovery : IRecoveredStress
    {
        private const double MinimumSampleFraction=.2;
        private const int SurfaceSubdivisions=4;
        private readonly Dictionary<(int I,int J,int K),double[]> nodal=[];
        private readonly LeafMesh mesh;
        /// <summary>Largest recovered von Mises stress per leaf over the peak search's candidate points.</summary>
        public Dictionary<CellIndex,double> LeafPeaks { get; } = [];
        private PatchRecovery(LeafMesh mesh)=>this.mesh=mesh;

        public static PatchRecovery Recover(IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,NodeTable nodeId,double[] solution,double[,] d,ElementStrains strains,IReadOnlyDictionary<int,(int[] Parents,double[] Weights)> hanging)
        {
            var mesh=nodeId.Mesh;
            var result=new PatchRecovery(mesh);
            var samples=new Dictionary<CellIndex,(Point3D Position,double Weight,double[] Stress)[]>(active.Count);
            foreach(var (cell,plan) in active)
            {
                if(!(plan.IntegratedVolume>=MinimumSampleFraction*CellVolume(cell.Bounds)))continue;
                var local=Local(nodeId.CellKeys(cell.Index).Select(key=>nodeId[key]).ToArray(),solution);
                var cellSamples=new (Point3D,double,double[])[plan.MaterialPoints.Count];
                for(int p=0;p<plan.MaterialPoints.Count;p++)
                {
                    var point=plan.MaterialPoints[p];
                    var strain=strains.Strain(cell.Index,cell.Bounds,point.Xi,point.Eta,point.Zeta,local);
                    var stress=new double[6];for(int i=0;i<6;i++)for(int j=0;j<6;j++)stress[i]+=d[i,j]*strain[j];
                    cellSamples[p]=(point.Position,point.Weight,stress);
                }
                samples[cell.Index]=cellSamples;
            }
            var uniformH=double.Cbrt(CellVolume(active[0].Cell.Bounds));
            var patch=new List<(Point3D Position,double Weight,double[] Stress)>(512);
            // The cells sharing a node; for an empty patch, the cells sharing any corner of those.
            SortedSet<(int K,int J,int I)> Around((int I,int J,int K) key)
            {
                var found=new SortedSet<(int,int,int)>();var f=mesh.Fine;
                for(int dz=-1;dz<=0;dz++)for(int dy=-1;dy<=0;dy++)for(int dx=-1;dx<=0;dx++)
                {
                    int i=key.I+dx,j=key.J+dy,k=key.K+dz;
                    if(!mesh.IsRefined){found.Add((k,j,i));continue;}
                    if(i<0||j<0||k<0||i>=f.CountX||j>=f.CountY||k>=f.CountZ)continue;
                    if(mesh.Locate(new Point3D(f.Bounds.Min.X+(i+.5)*f.CellSize.X,f.Bounds.Min.Y+(j+.5)*f.CellSize.Y,f.Bounds.Min.Z+(k+.5)*f.CellSize.Z)) is { } leaf)found.Add((leaf.K,leaf.J,leaf.I));
                }
                return found;
            }
            foreach(var key in nodeId.Keys)
            {
                var ring=Around(key);
                foreach(var (k,j,i) in ring)if(samples.TryGetValue(new(i,j,k),out var cellSamples))patch.AddRange(cellSamples);
                if(patch.Count==0)
                {
                    var wider=new SortedSet<(int K,int J,int I)>();
                    foreach(var (k,j,i) in ring)foreach(var corner in mesh.Keys(new CellIndex(i,j,k)))foreach(var cell in Around(corner))wider.Add(cell);
                    foreach(var (k,j,i) in wider)if(samples.TryGetValue(new(i,j,k),out var cellSamples))patch.AddRange(cellSamples);
                }
                var h=mesh.IsRefined?ring.Min(c=>(double)mesh.SizeOf(new CellIndex(c.I,c.J,c.K)))*double.Cbrt(CellVolume(mesh.Fine.CellBounds(new CellIndex(0,0,0)))):uniformH;
                if(patch.Count>0)result.nodal[key]=Fit(patch,NodePosition(mesh.Fine,key),h);
                patch.Clear();
            }
            // A hanging node takes the larger leaf's interpolated value, so the recovered field is continuous across it.
            var keyOf=nodeId.ToDictionary(pair=>pair.Value,pair=>pair.Key);
            double[]? Constrained(int id,int depth)
            {
                var key=keyOf[id];
                if(!hanging.TryGetValue(id,out var h)||depth>64)return result.nodal.GetValueOrDefault(key);
                var value=new double[6];
                for(int n=0;n<h.Parents.Length;n++){var parent=Constrained(h.Parents[n],depth+1);if(parent is null)return result.nodal.GetValueOrDefault(key);for(int q=0;q<6;q++)value[q]+=h.Weights[n]*parent[q];}
                return value;
            }
            foreach(var id in hanging.Keys.Order().ToArray())if(Constrained(id,0) is { } value)result.nodal[keyOf[id]]=value;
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
            foreach(var key in mesh.Keys(cell.Index))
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
        /// Per-leaf error evidence for refinement: the Zienkiewicz–Zhu indicator, the energy norm of recovered minus
        /// element stress over the leaf's material points, and the leaf's largest recovered von Mises stress.
        /// </summary>
        public IReadOnlyList<LeafErrorEvidence> Indicators(IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,NodeTable nodeId,double[] solution,double[,] d,ElementStrains strains,double young,double poisson)
        {
            var result=new List<LeafErrorEvidence>(active.Count);
            double g=young/(2*(1+poisson));
            foreach(var (cell,plan) in active)
            {
                var local=Local(nodeId.CellKeys(cell.Index).Select(key=>nodeId[key]).ToArray(),solution);
                double error=0,energy=0,peak=0;
                foreach(var point in plan.MaterialPoints)
                {
                    var strain=strains.Strain(cell.Index,cell.Bounds,point.Xi,point.Eta,point.Zeta,local);
                    var raw=new double[6];for(int i=0;i<6;i++)for(int j=0;j<6;j++)raw[i]+=d[i,j]*strain[j];
                    for(int i=0;i<6;i++)energy+=raw[i]*strain[i]*point.Weight;
                    if(Interpolate(cell,point.Position) is not { } recoveredStress)continue;
                    double[] r=[recoveredStress.XX,recoveredStress.YY,recoveredStress.ZZ,recoveredStress.XY,recoveredStress.YZ,recoveredStress.XZ];
                    double[] e=new double[6];for(int i=0;i<6;i++)e[i]=r[i]-raw[i];
                    // Complementary energy density of the difference with the isotropic compliance.
                    var normal=(e[0]*e[0]+e[1]*e[1]+e[2]*e[2]-2*poisson*(e[0]*e[1]+e[1]*e[2]+e[0]*e[2]))/young;
                    var shear=(e[3]*e[3]+e[4]*e[4]+e[5]*e[5])/g;
                    error+=(normal+shear)*point.Weight;
                    peak=Math.Max(peak,recoveredStress.VonMises());
                }
                result.Add(new(cell.Index,cell.Bounds,nodeId.Mesh.LevelOf(cell.Index),Math.Sqrt(Math.Max(error,0)),Math.Sqrt(Math.Max(energy,0)),Math.Max(peak,LeafPeaks.GetValueOrDefault(cell.Index)))
                    {StressErrorPascal=Math.Sqrt(young*Math.Max(error,0)/plan.IntegratedVolume),Volume=plan.IntegratedVolume});
            }
            return result;
        }

        /// <summary>
        /// Largest recovered von Mises stress over material points: nodes inside the body, the occupied quadrature points
        /// of cut cells, and points located on the surface inside cut cells.
        /// </summary>
        public (RecoveredStressPeak? Any,RecoveredStressPeak? Clear) Peak(IContinuumRegion region,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,RefinementCache cache,SupportZone supports)
        {
            RecoveredStressPeak? best=null,clear=null;double leafBest=0;var near=false;
            void Offer(Point3D position,SymmetricTensor? stress)
            {
                if(stress is not { } s)return;var vm=s.VonMises();
                leafBest=Math.Max(leafBest,vm);
                if(best is null||vm>best.VonMisesPascal)best=new(position,s,vm);
                if((clear is null||vm>clear.VonMisesPascal)&&!(near&&supports.Holds(position)))clear=new(position,s,vm);
            }
            foreach(var (cell,plan) in active)
            {
                leafBest=0;near=supports.Reaches(cell.Bounds);
                int n=0;
                foreach(var key in mesh.Keys(cell.Index))
                {
                    var (sx,sy,sz)=NaturalSigns[n++];
                    var corner=ToPhysical(cell.Bounds,sx,sy,sz);
                    if(cell.Classification==CellClassification.Inside||region.Classify(corner)!=ContinuumPointClassification.Outside)
                        Offer(corner,nodal.TryGetValue(key,out var v)?new SymmetricTensor(v[0],v[1],v[2],v[3],v[4],v[5]):null);
                }
                if(cell.Classification!=CellClassification.Inside)
                {
                    foreach(var point in plan.MaterialPoints)Offer(point.Position,Interpolate(cell,point.Position));
                    var surfacePoints=cache.SurfacePoints.GetOrAdd(mesh.KeyOf(cell.Index),_=>SurfacePoints(region,cell.Bounds,SurfaceSubdivisions));
                    foreach(var (xi,eta,zeta) in surfacePoints)
                    {
                        var surface=ToPhysical(cell.Bounds,xi,eta,zeta);
                        Offer(surface,Interpolate(cell,surface));
                    }
                }
                LeafPeaks[cell.Index]=leafBest;
            }
            return (best,clear);
        }
    }

    /// <summary>Strain at a point of a cell, including the condensed incompatible modes where the cell has them.</summary>
    internal sealed class ElementStrains(double[,] constitutive, CellBasis? basis = null)
    {
        private readonly CellBasis basis = basis ?? CellBasis.Linear;
        private readonly Dictionary<CellIndex, (double[,] Mean, double[,] Condense)> cells = [];
        public double[,] Constitutive { get; } = constitutive;

        public void Add(CellIndex index, double[,] mean, double[,] condense) { lock (cells) cells[index] = (mean, condense); }
        /// <summary>A cell equal to one that has its modes uses the same ones.</summary>
        public void Share(CellIndex from, CellIndex to) { if (cells.TryGetValue(from, out var modes)) cells[to] = modes; }

        public double[] Strain(CellIndex index, BoundingBox3D bounds, double xi, double eta, double zeta, double[] local)
        {
            var b = basis.Order == 1 ? BMatrix(bounds, xi, eta, zeta) : basis.StrainMatrix(bounds, xi, eta, zeta);
            var strain = new double[6];
            for (int i = 0; i < 6; i++) for (int j = 0; j < local.Length; j++) strain[i] += b[i, j] * local[j];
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
    private static LoadIntegration IntegrateLoad(BoundaryLoadIr load,MechanicsBoundaryQuadraturePlan plan,NodeTable nodeId,IReadOnlyList<MechanicsNode> nodes,Transform3D? orientation)
    {
        var declared=orientation is { } transform?transform.Apply(load.VectorSi):load.VectorSi;
        var nodal=new Dictionary<int,Vector3D>();
        var points=plan.Fragments.SelectMany(f=>f.Points);
        var turn=load.Kind==BoundaryLoadKind.Moment?CoupleRate(points,plan.ExactCentroid,declared):Vector3D.Zero;
        foreach(var fragment in plan.Fragments)
        {
            var ids=nodeId.CellKeys(fragment.Cell).Select(key=>nodeId[key]).ToArray();
            foreach(var point in fragment.Points)
            {
                var traction=load.Kind switch {BoundaryLoadKind.Moment=>turn.Cross(point.Position-plan.ExactCentroid),BoundaryLoadKind.ResultantForce=>declared/plan.ExactSelectedArea,BoundaryLoadKind.Pressure=>point.OutwardNormal*(-load.PressurePascal),_=>declared};
                var force=traction*point.AreaWeight;
                for(var n=0;n<ids.Length;n++)if(double.Abs(point.ShapeFunctions[n])>1e-15)nodal[ids[n]]=nodal.GetValueOrDefault(ids[n])+force*point.ShapeFunctions[n];
            }
        }
        var resultant=nodal.Values.Aggregate(Vector3D.Zero,(sum,value)=>sum+value);var moment=Vector3D.Zero;
        foreach(var pair in nodal)moment+=new Vector3D(nodes[pair.Key].Position.X,nodes[pair.Key].Position.Y,nodes[pair.Key].Position.Z).Cross(pair.Value);
        var expected=load.Kind switch{BoundaryLoadKind.Moment=>Vector3D.Zero,BoundaryLoadKind.ResultantForce=>declared,BoundaryLoadKind.Pressure=>plan.Fragments.SelectMany(f=>f.Points).Aggregate(Vector3D.Zero,(sum,p)=>sum+p.OutwardNormal*(-load.PressurePascal*p.AreaWeight)),_=>declared*plan.ExactSelectedArea};
        var centroid=new Vector3D(plan.ExactCentroid.X,plan.ExactCentroid.Y,plan.ExactCentroid.Z);var expectedMoment=load.Kind==BoundaryLoadKind.Moment?declared:centroid.Cross(expected);
        // Pressure on a curved face acts along its own normals, so its moment is not its resultant's about the centre.
        if(plan.Curved&&load.Kind==BoundaryLoadKind.Pressure)
            expectedMoment=points.Aggregate(Vector3D.Zero,(sum,p)=>sum+AnalysisChecks.Arm(p.Position).Cross(p.OutwardNormal*(-load.PressurePascal*p.AreaWeight)));
        var evidence=new BoundaryLoadEvidence(load.Id,load.Region.Path,plan.BoundaryId,plan.ExactBrepFaceId,plan.ExactSelectedArea,plan.IntegratedArea,expected,resultant,expectedMoment,moment,(expected-resultant).Length,(expectedMoment-moment).Length,plan.Fragments.Count,plan.QuadraturePointCount,plan.MaterialSideEvidence);
        return new(nodal,resultant,plan.IntegratedArea,evidence);
    }

    /// <summary>
    /// The w for which tractions w x r, with r from the face's centre, add up to a couple. About the axis of a round
    /// face this is the exact torsion stress; about a line in a flat face it is the exact bending stress.
    /// </summary>
    private static Vector3D CoupleRate(IEnumerable<MechanicsBoundaryQuadraturePoint> points,Point3D centre,Vector3D couple)
    {
        double xx=0,yy=0,zz=0,xy=0,yz=0,xz=0;
        foreach(var p in points)
        {
            var r=p.Position-centre;var w=p.AreaWeight;
            xx+=w*(r.Y*r.Y+r.Z*r.Z);yy+=w*(r.X*r.X+r.Z*r.Z);zz+=w*(r.X*r.X+r.Y*r.Y);
            xy-=w*r.X*r.Y;yz-=w*r.Y*r.Z;xz-=w*r.X*r.Z;
        }
        Vector3D a=new(xx,xy,xz),b=new(xy,yy,yz),c=new(xz,yz,zz);var determinant=a.Dot(b.Cross(c));
        return (b.Cross(c)*couple.X+c.Cross(a)*couple.Y+a.Cross(b)*couple.Z)*(1/determinant);
    }

    /// <summary>
    /// The largest displacement in the material. Nodes of cut cells can lie outside it, where the field is only the
    /// continuation of what happens inside: at the corners round a twisted bar it is up to 1.4 times too large.
    /// </summary>
    private static LargestDisplacement FarthestInMaterial(IContinuumRegion region,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,NodeTable nodeId,double[] solution,RefinementCache cache)
    {
        var mesh=nodeId.Mesh;var found=new LargestDisplacement[active.Count];
        Parallel.For(0,active.Count,n=>
        {
            var (cell,plan)=active[n];var ids=nodeId.CellKeys(cell.Index).Select(key=>(Key:key,Id:nodeId[key])).ToArray();
            var best=new LargestDisplacement(cell.Bounds.Min,Vector3D.Zero);
            void Offer(Point3D at,Vector3D u){if(u.LengthSquared>best.DisplacementMeters.LengthSquared)best=new(at,u);}
            Vector3D At(int id)=>new(solution[3*id],solution[3*id+1],solution[3*id+2]);
            foreach(var (key,id) in ids)
                if(NodePosition(mesh.NodeLattice,key) is var at&&(cell.Classification==CellClassification.Inside||region.Classify(at)!=ContinuumPointClassification.Outside))Offer(at,At(id));
            if(cell.Classification!=CellClassification.Inside)
            {
                void Inside(Point3D at,double x,double y,double z)
                {
                    var shape=mesh.Basis.Shape(x,y,z);var u=Vector3D.Zero;
                    for(var i=0;i<ids.Length;i++)u+=At(ids[i].Id)*shape[i];
                    Offer(at,u);
                }
                foreach(var point in plan.MaterialPoints){var (x,y,z)=Natural(cell.Bounds,point.Position);Inside(point.Position,x,y,z);}
                foreach(var (x,y,z) in cache.SurfacePoints.GetOrAdd(mesh.KeyOf(cell.Index),_=>PatchRecovery.SurfacePoints(region,cell.Bounds,4)))Inside(ToPhysical(cell.Bounds,x,y,z),x,y,z);
            }
            found[n]=best;
        });
        return found.MaxBy(f=>f.DisplacementMeters.LengthSquared)!;
    }

    private sealed record BoundaryChoice(BoundaryEnforcementKind Kind,double Utility,double MaximumNormalizedOffset,double PenaltyScale,int SelectedNodes,IReadOnlyList<string> Rejections,IReadOnlyDictionary<string,double> CandidateUtilities);
    private sealed record BoundaryContext(bool CompleteVectorConstraint,double MaximumNormalizedOffset,bool HasExactQuadrature,double MinimumTraceCellFraction);

    private static Dictionary<string,BoundaryChoice> SelectBoundaryEnforcement(LinearElasticAnalysisIr analysis,IReadOnlyDictionary<string,MechanicsBoundaryQuadraturePlan?> plans,NodeTable nodeId,IReadOnlyList<MechanicsNode> nodes,BasisLoweringPlan basis,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active)
    {
        // Offsets are measured against the smallest leaf edge, which is the analysis cell edge without refinement.
        var minimumSize=nodeId.Mesh.IsRefined?active.Min(item=>nodeId.Mesh.SizeOf(item.Cell.Index)):1;
        var result=new Dictionary<string,BoundaryChoice>(StringComparer.Ordinal);var cellSize=nodeId.Mesh.Fine.CellSize*minimumSize;var h=double.Min(cellSize.X,double.Min(cellSize.Y,cellSize.Z));
        var fractions=active.ToDictionary(item=>item.Cell.Index,item=>item.Plan.IntegratedVolume/CellVolume(item.Cell.Bounds));var engine=new JudgmentEngine<BoundaryContext>();
        foreach(var constraint in analysis.Constraints)
        {
            var plan=plans.GetValueOrDefault(constraint.Id);var selected=plan is null or {Curved:true}?new HashSet<int>():NearestBoundaryNodes(plan,nodeId,nodes);
            var offset=plan is null||selected.Count==0?1:selected.Max(id=>double.Abs((nodes[id].Position-plan.Frame.Origin).Dot(plan.Frame.Normal)))/h;
            if(constraint.FoundationPascalPerMeter!=null)
            {
                result[constraint.Id]=new(BoundaryEnforcementKind.ElasticFoundation,1,offset,0,selected.Count,[],new Dictionary<string,double>());
                continue;
            }
            // Stability of the Nitsche trace depends on the cells that carry it; slivers elsewhere are aggregation's concern.
            var traceFraction=plan is null||plan.Fragments.Count==0?0:plan.Fragments.Min(fragment=>fractions[fragment.Cell]);var context=new BoundaryContext(constraint.Components.Count==3,offset,plan is not null&&plan.QuadraturePointCount>0,traceFraction);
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

    private static HashSet<int> NearestBoundaryNodes(MechanicsBoundaryQuadraturePlan plan,NodeTable nodeId,IReadOnlyList<MechanicsNode> nodes)
    {
        var selected=new HashSet<int>();
        foreach(var fragment in plan.Fragments)
        {
            var ids=nodeId.CellKeys(fragment.Cell).Where(nodeId.ContainsKey).Select(key=>nodeId[key]).ToArray();
            var distances=ids.Select(id=>double.Abs((nodes[id].Position-plan.Frame.Origin).Dot(plan.Frame.Normal))).ToArray();var minimum=distances.Min();
            for(var i=0;i<ids.Length;i++)if(distances[i]<=minimum+1e-12)selected.Add(ids[i]);
        }
        return selected;
    }

    private static void AddSymmetricNitsche(SparseSymmetricMatrix matrix,double[] load,DisplacementConstraintIr constraint,MechanicsBoundaryQuadraturePlan plan,NodeTable nodeId,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,IReadOnlyDictionary<int,IReadOnlyList<(int EffectiveNode,double Weight)>> mappings,double[,] d,double young,double gamma)
    {
        var cells=active.ToDictionary(item=>item.Cell.Index,item=>item.Cell.Bounds);var h=cells.Values.Min(b=>double.Min(b.Max.X-b.Min.X,double.Min(b.Max.Y-b.Min.Y,b.Max.Z-b.Min.Z)));
        foreach(var fragment in plan.Fragments)
        {
            var bounds=cells[fragment.Cell];var penalty=gamma*young/NitscheLength(nodeId.Mesh,bounds,h);var ids=nodeId.CellKeys(fragment.Cell).Select(key=>nodeId[key]).ToArray();int count=3*ids.Length;var local=new double[count,count];var localLoad=new double[count];
            foreach(var point in fragment.Points)
            {
                var natural=Natural(bounds,point.Position);var b=nodeId.Mesh.Basis.StrainMatrix(bounds,natural.X,natural.Y,natural.Z);var tractions=TractionColumns(b,d,point.OutwardNormal);
                for(var i=0;i<count;i++)
                {
                    var ni=point.ShapeFunctions[i/3];var ci=i%3;var consistencyI=tractions[i].Dot(constraint.ValueMeters);
                    localLoad[i]+=(-consistencyI+penalty*ni*Component(constraint.ValueMeters,ci))*point.AreaWeight;
                    for(var j=0;j<count;j++)
                    {
                        var nj=point.ShapeFunctions[j/3];var cj=j%3;
                        local[i,j]+=(-ni*Component(tractions[j],ci)-nj*Component(tractions[i],cj)+(ci==cj?penalty*ni*nj:0))*point.AreaWeight;
                    }
                }
            }
            AddTransformedMatrix(matrix,ids,local,mappings);AddTransformedLoad(load,ids,localLoad,mappings);
        }
    }

    /// <summary>Penalty length for a Nitsche trace: the global smallest cell edge on one level, the carrying leaf's own edge with refinement.</summary>
    private static double NitscheLength(LeafMesh mesh,BoundingBox3D cell,double smallest)=>
        mesh.IsRefined?double.Min(cell.Max.X-cell.Min.X,double.Min(cell.Max.Y-cell.Min.Y,cell.Max.Z-cell.Min.Z)):smallest;

    private static Vector3D[] TractionColumns(double[,] b,double[,] d,Vector3D normal)
    {
        var result=new Vector3D[b.GetLength(1)];
        for(var column=0;column<result.Length;column++)
        {
            var s=new double[6];for(var i=0;i<6;i++)for(var j=0;j<6;j++)s[i]+=d[i,j]*b[j,column];
            result[column]=new(s[0]*normal.X+s[3]*normal.Y+s[5]*normal.Z,s[3]*normal.X+s[1]*normal.Y+s[4]*normal.Z,s[5]*normal.X+s[4]*normal.Y+s[2]*normal.Z);
        }
        return result;
    }

    private static Vector3D IntegrateBoundaryReaction(MechanicsBoundaryQuadraturePlan plan,NodeTable nodeId,IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,IReadOnlyList<double> solution,double[,] d,Vector3D prescribed,double young,double gamma,ref Vector3D torque)
    {
        var cells=active.ToDictionary(item=>item.Cell.Index,item=>item.Cell.Bounds);var h=cells.Values.Min(b=>double.Min(b.Max.X-b.Min.X,double.Min(b.Max.Y-b.Min.Y,b.Max.Z-b.Min.Z)));var total=Vector3D.Zero;
        foreach(var fragment in plan.Fragments)
        {
            var bounds=cells[fragment.Cell];var penalty=gamma*young/NitscheLength(nodeId.Mesh,bounds,h);var ids=nodeId.CellKeys(fragment.Cell).Select(key=>nodeId[key]).ToArray();
            foreach(var point in fragment.Points)
            {
                var natural=Natural(bounds,point.Position);var b=nodeId.Mesh.Basis.StrainMatrix(bounds,natural.X,natural.Y,natural.Z);var strain=new double[6];
                for(var i=0;i<6;i++)for(var j=0;j<3*ids.Length;j++)strain[i]+=b[i,j]*solution[3*ids[j/3]+j%3];
                var stress=new double[6];for(var i=0;i<6;i++)for(var j=0;j<6;j++)stress[i]+=d[i,j]*strain[j];var n=point.OutwardNormal;var value=Vector3D.Zero;
                for(var node=0;node<ids.Length;node++)value+=new Vector3D(solution[3*ids[node]],solution[3*ids[node]+1],solution[3*ids[node]+2])*point.ShapeFunctions[node];
                var physical=new Vector3D(stress[0]*n.X+stress[3]*n.Y+stress[5]*n.Z,stress[3]*n.X+stress[1]*n.Y+stress[4]*n.Z,stress[5]*n.X+stress[4]*n.Y+stress[2]*n.Z);
                var force=(physical-(value-prescribed)*penalty)*point.AreaWeight;
                total+=force;
                torque+=AnalysisChecks.Arm(point.Position).Cross(force);
            }
        }
        return total;
    }

    private static (double,double) BoundaryViolation(MechanicsBoundaryQuadraturePlan plan,NodeTable nodeId,IReadOnlyList<double> solution,Vector3D prescribed)
    {
        var maximum=0d;var weighted=0d;var area=0d;
        foreach(var fragment in plan.Fragments)
        {
            var ids=nodeId.CellKeys(fragment.Cell).Select(key=>nodeId[key]).ToArray();
            foreach(var point in fragment.Points)
            {
                var value=Vector3D.Zero;for(var n=0;n<ids.Length;n++)value+=new Vector3D(solution[3*ids[n]],solution[3*ids[n]+1],solution[3*ids[n]+2])*point.ShapeFunctions[n];var error=(value-prescribed).Length;
                maximum=double.Max(maximum,error);weighted+=error*error*point.AreaWeight;area+=point.AreaWeight;
            }
        }
        // Roundoff can leave a tiny negative weighted sum when oriented triangle weights cancel.
        return (maximum,area==0?0:double.Sqrt(double.Max(0,weighted/area)));
    }

    private static Dictionary<int,double> ResolveConstraints(LinearElasticAnalysisIr analysis,IReadOnlyDictionary<string,MechanicsBoundaryQuadraturePlan?> plans,NodeTable nodeId,IReadOnlyList<MechanicsNode> nodes,BasisLoweringPlan basis,IReadOnlyDictionary<string,BoundaryChoice> choices,List<AnalysisDiagnostic> diagnostics,out Dictionary<string,IReadOnlySet<int>> constrainedNodes)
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

    private static IReadOnlyList<CellFieldResult> RecoverFields(IReadOnlyList<(ContinuumCell Cell,MechanicsQuadraturePlan Plan)> active,NodeTable nodeId,double[] solution,double[,] d,ElementStrains strains)
    {
        var result=new List<CellFieldResult>(active.Count);
        foreach(var item in active)
        {
            var ids=nodeId.CellKeys(item.Cell.Index).Select(key=>nodeId[key]).ToArray(); var local=Local(ids,solution);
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
