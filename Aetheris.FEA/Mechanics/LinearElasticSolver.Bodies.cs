using System.Diagnostics;
using Aetheris.Continuum.Boundaries;
using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.FEA.Analysis;
using Aetheris.FEA.Geometry;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

public static partial class LinearElasticSolver
{
    /// <summary>One body of a solve on its own lattice. A single part is a list of one.</summary>
    private sealed class BodySystem
    {
        public required (LinearElasticAnalysisIr, MechanicsSolveOptions, LinearElasticMaterialIr, IContinuumRegion, LatticeSpec, RefinementCache, CellBasis, LeafMesh,
            List<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)>, NodeTable, MechanicsNode[], Dictionary<int, (int[] Parents, double[] Weights)>, BasisLoweringPlan, double[,], ElementStrains) Parts;
        /// <summary>The body's first unknown node in the shared system.</summary>
        public required int Offset;
        public required TimeSpan DomainTime, QuadratureTime, AuthorityTime;
        public TimeSpan SemanticFaceTime, BoundaryPlanTime, LoadAssemblyTime;
        public readonly List<BoundaryLoadEvidence> LoadEvidence = [];
        public Dictionary<string, MechanicsBoundaryQuadraturePlan?> ConstraintPlans = [];
        public Dictionary<string, BoundaryChoice> Choices = [];
        public Dictionary<string, IReadOnlySet<int>> ConstrainedNodes = [];
        public readonly List<(Point3D Min, Point3D Max)> ContactBoxes = [];
        /// <summary>The stiffness of each active cell; equal cells share one.</summary>
        public double[][,] CellMatrices = [];
        /// <summary>What the body's contacts put on it, and the moment of that about the origin.</summary>
        public Vector3D ContactForce, ContactMoment;
        /// <summary>The same, summed without regard to direction.</summary>
        public double ContactForces, ContactMoments;

        public LinearElasticAnalysisIr Analysis => Parts.Item1;
        public LeafMesh Mesh => Parts.Item8;
        public List<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> Active => Parts.Item9;
        public NodeTable NodeId => Parts.Item10;
        public MechanicsNode[] Nodes => Parts.Item11;
        public BasisLoweringPlan BasisPlan => Parts.Item13;
        public double[,] Constitutive => Parts.Item14;
        private HashSet<CellIndex>? carriers;
        public HashSet<CellIndex> Carriers => carriers ??= Active.Select(item => item.Cell.Index).ToHashSet();
    }

    /// <summary>The bodies' results, in order, and what each contact carries.</summary>
    internal sealed record BodiesResult(IReadOnlyList<LinearElasticAnalysisResult> Bodies, IReadOnlyList<ContactResult> Contacts)
    {
        public bool IsSuccess => Bodies.All(body => body.IsSuccess);
        public IReadOnlyList<AnalysisDiagnostic> Diagnostics => Bodies[0].Diagnostics;
    }

    internal static BodiesResult SolveBodies(IReadOnlyList<LinearElasticAnalysisIr> analyses, IReadOnlyList<MechanicsSolveOptions> optionsOf, IReadOnlyList<ContactCoupling> couplings)
    {
        var first = analyses[0]; var common = optionsOf[0];
        var diagnostics = analyses.Count == 1 && couplings.Count == 0 ? AnalysisIrValidator.Validate(first).ToList() : AnalysisIrValidator.ValidateBodies(analyses).ToList();
        if(common.DomainTransform!=null && analyses.Any(a=>a.Loads.Any(l=>l.Kind==BoundaryLoadKind.Bearing)))
            diagnostics.Add(new("fea-bearing-rotation",AnalysisDiagnosticSeverity.Error,"Remove --rotate to load a bore in the analysis frame.",first.Provenance));
        BodiesResult Fail(SolverConvergence? convergence = null) => new(analyses.Select(a => Failure(a, diagnostics, convergence)).ToArray(), []);
        bool Failed() => diagnostics.Any(item => item.Severity == AnalysisDiagnosticSeverity.Error);
        if (Failed()) return Fail();

        var bodies = new List<BodySystem>();
        var offset = 0;
        for (var index = 0; index < analyses.Count; index++)
        {
            if (Discretize(analyses[index], optionsOf[index], offset, diagnostics) is not { } made) return Fail();
            bodies.Add(made); offset += made.BasisPlan.EffectiveNodeCount;
        }
        var dofs = checked(offset * 3);
        var matrix = new SparseSymmetricMatrix(dofs);
        var load = new double[dofs];
        var assemblyStart = Stopwatch.GetTimestamp();
        foreach (var body in bodies) AddVolume(body, matrix);
        var assemblyTime = Stopwatch.GetElapsedTime(assemblyStart);

        var boundaryStart = Stopwatch.GetTimestamp();
        foreach (var body in bodies) AddLoads(body, load, diagnostics);
        var constraintStart=Stopwatch.GetTimestamp();
        if(Failed()) return Fail();
        var prescribed = new Dictionary<int,double>();
        foreach (var body in bodies) AddConstraints(body, matrix, load, prescribed, diagnostics);
        var contacts = couplings.Select(coupling => ContactTerm.Create(coupling, bodies, diagnostics)).ToArray();
        if(Failed()) return Fail();
        foreach (var contact in contacts) contact!.Add(matrix);

        var effectiveNodes=bodies.SelectMany(body=>body.Nodes.Where(n=>body.BasisPlan.IsRetained(n.Id)).Select(n=>n.Position)).ToArray();
        var rank=new SupportRank(effectiveNodes.Length);
        var clamped=new List<int>();
        foreach(var body in bodies)
        {
            IEnumerable<int> Effective(CellIndex index)=>body.NodeId.CellKeys(index).SelectMany(key=>body.BasisPlan.NodeMappings[body.NodeId[key]])
                .Where(m=>m.Weight!=0).Select(m=>m.EffectiveNode);
            foreach(var item in body.Active)
            {
                var indices=Effective(item.Cell.Index).ToArray();
                foreach(var id in indices) rank.Connect(indices[0],id);
            }
            clamped.AddRange(body.Analysis.Constraints.Where(c=>body.Choices[c.Id].Kind!=BoundaryEnforcementKind.StrongNearestNode)
                .SelectMany(c=>body.ConstraintPlans[c.Id]?.Fragments??[]).Select(x=>Effective(x.Cell).First()));
        }
        foreach(var contact in contacts) contact!.Join(rank,clamped);
        rank.Check(first,effectiveNodes.Select((point,i)=>(i,point)),prescribed.Keys,clamped,diagnostics,id=>bodies.Last(body=>body.Offset<=id).Analysis.Body.Id);
        AnalysisChecks.CheckDrive(first,load,prescribed,diagnostics);
        var constraintTime=Stopwatch.GetElapsedTime(constraintStart);
        if (prescribed.Count == 0&&clamped.Count==0&&diagnostics.All(d=>d.Code!="fea-rigid-body-mode")&&couplings.All(c=>c.Passes is null))
            diagnostics.Add(new("fea-rigid-body-mode", AnalysisDiagnosticSeverity.Error, "Constraints selected no admitted lattice DOFs.", first.Provenance));
        var boundaryTime = Stopwatch.GetElapsedTime(boundaryStart);
        if (Failed()) return Fail();

        // Fixing unknowns changes the matrix. When supports and contacts are all weak there are none to fix.
        var rawMatrix = prescribed.Count == 0 ? matrix : matrix.Copy();
        var rawLoad = (double[])load.Clone();
        matrix.ApplyDirichlet(prescribed, load);
        bool? spd=dofs<=600?matrix.IsPositiveDefiniteByDenseCholesky():null;
        var factorStart = Stopwatch.GetTimestamp();
        var csr = matrix.ToCsr();
        // Default: an exact sparse factor, with PCG verifying the residual. Jacobi PCG when the factor is refused
        // (too large or not positive definite) or Jacobi is asked for.
        var direct = common.ExperimentalPreconditioner is null or ExperimentalPreconditionerKind.SparseCholesky
            ? SparseCholeskyPreconditioner.TryCreate(csr, out _, elements: Elements()) : null;
        var factorTime = Stopwatch.GetElapsedTime(factorStart);
        var (solution, convergence) = PreconditionedConjugateGradient.Run(csr, load,
            direct is not null ? direct.Apply : new Aetheris.Sparse.Jacobi(csr).Apply, common.RelativeResidualTolerance, common.MaximumIterations);
        convergence = convergence with { Method = direct?.Name ?? "Jacobi" };
        common.ObserveSolve?.Invoke(csr, load, solution);
        if (!convergence.Converged)
        {
            diagnostics.Add(new("fea-solver-non-convergence", AnalysisDiagnosticSeverity.Error, $"PCG did not converge after {convergence.Iterations} iterations; residual {convergence.FinalResidual:R}.", first.Provenance));
            return Fail(convergence);
        }

        var recoveryStart = Stopwatch.GetTimestamp();
        var residual = rawMatrix.Multiply(solution);
        for (var i = 0; i < residual.Length; i++) residual[i] -= rawLoad[i];
        var owned=new HashSet<int>();
        var conditioning=rawMatrix.ConditioningProxy();var nonzeros=rawMatrix.Nonzeros;var asymmetry=rawMatrix.MaximumAsymmetry();var finite=rawMatrix.IsFinite();
        var assemblySpan = Span(bodies.Select(body => body.Parts.Item4.Bounds));
        var forces = contacts.Select(contact => contact!.Carry(solution)).ToArray();
        return new(bodies.Select(Recover).ToArray(), forces);

        // What couples the unknown nodes, and where: every cell, and every pair of cells a contact joins.
        IReadOnlyList<(int[] Nodes, Point3D At)> Elements() => bodies.SelectMany(body => body.Active.Select(item => (
                body.NodeId.CellKeys(item.Cell.Index).SelectMany(key => body.BasisPlan.NodeMappings[body.NodeId[key]]).Select(m => m.EffectiveNode).Distinct().ToArray(), Center(item.Cell.Bounds))))
            .Concat(contacts.SelectMany(contact => contact!.Elements())).ToArray();

        static double Span(IEnumerable<BoundingBox3D> boxes)
        {
            var all = boxes.ToArray();
            return (new Point3D(all.Max(b => b.Max.X), all.Max(b => b.Max.Y), all.Max(b => b.Max.Z)) - new Point3D(all.Min(b => b.Min.X), all.Min(b => b.Min.Y), all.Min(b => b.Min.Z))).Length;
        }

        LinearElasticAnalysisResult Recover(BodySystem body)
        {
        var (analysis, options, material, region, _, cache, basis, mesh, active, nodeId, nodes, hanging, basisPlan, constitutive, strains) = body.Parts;
        var loadEvidence=body.LoadEvidence;var constraintPlans=body.ConstraintPlans;var boundaryChoices=body.Choices;var constrainedNodes=body.ConstrainedNodes;var rawDofs=checked(nodes.Length*3);
        var expandedSolution=ExpandSolution(solution,nodes.Length,basisPlan.NodeMappings);
        var displacements = nodes.Select(node => new NodalDisplacement(node.Id, node.Position, new Vector3D(expandedSolution[3*node.Id], expandedSolution[(3*node.Id)+1], expandedSolution[(3*node.Id)+2]))).ToArray();
        var fields = RecoverFields(active, nodeId, expandedSolution, constitutive, strains);
        IRecoveredStress recovered = basis.Order == 1 ? PatchRecovery.Recover(active, nodeId, expandedSolution, constitutive, strains, hanging)
            : new AveragedStress(active, nodeId, expandedSolution, strains);
        var supports = SupportZone.Of(analysis, constraintPlans, options.SupportClearance, body.ContactBoxes);
        var narrowSupports = NarrowSupport.Of(analysis, constraintPlans, active);
        foreach (var group in narrowSupports.GroupBy(support => support.Name))
        {
            var worst = group.MaxBy(support => support.Cell / support.Width)!;
            diagnostics.Add(new("fea-support-unresolved", AnalysisDiagnosticSeverity.Warning,
                $"'{group.Key}' holds a patch about {worst.Width * 1000:G3} mm wide in cells of {worst.Cell * 1000:G3} mm. The part cannot tilt on it there, so it is solved too stiff. Use cells of at most {NarrowSupport.CellsPerWidth * worst.Width * 1000:G3} mm at the support.", analysis.Provenance));
        }
        var (recoveredPeak, clearPeak) = recovered.Peak(region, active, cache, supports);
        var farthest = FarthestInMaterial(region, active, nodeId, expandedSolution, cache);
        var leafEvidence = recovered.Indicators(active, nodeId, expandedSolution, constitutive, strains, material.YoungsModulusPascal, material.PoissonRatio);
        var stressProbes=CreateValidationStressProbes(analysis,options.DomainTransform,active,nodeId,expandedSolution,constitutive,loadEvidence,strains);
        var algebraicEnergy=.5*AlgebraicEnergy(body,expandedSolution);var integratedEnergy=IntegratedStrainEnergy(active,nodeId,expandedSolution,constitutive,strains);var energyResidual=double.Abs(algebraicEnergy-integratedEnergy);
        var energy=new StrainEnergyConsistency(algebraicEnergy,integratedEnergy,energyResidual,integratedEnergy==0?0:energyResidual/double.Abs(integratedEnergy));
        var reactions = new List<ReactionResult>();
        var boundaryEvidence=new List<BoundaryEnforcementEvidence>();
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
        double span=assemblySpan;
        var equilibrium=AnalysisChecks.Balance(analysis,reaction+body.ContactForce,torque+body.ContactMoment,loadEvidence,[],span,diagnostics,contactForces:body.ContactForces,contactMoments:body.ContactMoments);
        AnalysisChecks.CheckRange(analysis,farthest.DisplacementMeters.Length,span,
            (clearPeak??recoveredPeak)?.VonMisesPascal??fields.Max(f=>f.VonMisesPascal),diagnostics,options.CheckYield);
        var recoveryTime = Stopwatch.GetElapsedTime(recoveryStart);
        var fractions = active.Select(item => item.Plan.IntegratedVolume / CellVolume(item.Cell.Bounds)).Order().ToArray();
        var tiny = new TinyCellDiagnostics(fractions[0], fractions.Count(x => x < .01), fractions.Count(x => x < .05), fractions.Count(x => x < .10), fractions);
        var declared = loadEvidence.Sum(item=>item.ExpectedResultant.Length);
        var actual = loadEvidence.Sum(item=>item.IntegratedResultant.Length);
        var system = new SparseSystemMetrics(dofs, nonzeros, asymmetry, finite, true, actual, declared == 0 ? 0 : double.Abs(actual - declared),mesh.CutLeafCount,spd,rawDofs,prescribed.Count,basisPlan.Extensions.Count*3,conditioning.MinimumDiagonal,conditioning.MaximumDiagonal,conditioning.DiagonalRatio,conditioning.MinimumRowNorm,conditioning.MaximumRowNorm,conditioning.RowNormRatio);
        var sparseBytes = (long)nonzeros * (sizeof(double) + sizeof(int)) + (long)(dofs + 1) * sizeof(int);
        var resultBytes = (long)displacements.Length * (sizeof(int) + 6*sizeof(double)) + (long)fields.Count * 16*sizeof(double);
        var lowering=new NumericalLoweringEvidence("m5c-v1-frozen","Compiler metadata governing independent numerical carriers; never a physical stiffness multiplier.",basisPlan.Supports,basisPlan.Treatments,boundaryEvidence,basisPlan.JudgmentCalls,boundaryChoices.Count,basisPlan.FixedThresholdCount,ImmersedNumericalLowering.Hash(basisPlan,boundaryEvidence),body.AuthorityTime,TimeSpan.Zero,constraintTime);
        var reportedDisplacements=analysis.RequestedFields.Contains(AnalysisResultField.Displacement)?displacements:[];
        var wantsStrain=analysis.RequestedFields.Contains(AnalysisResultField.Strain);var wantsStress=analysis.RequestedFields.Contains(AnalysisResultField.Stress);
        var reportedFields=wantsStrain&&wantsStress?fields:[];
        var strainFields=wantsStrain?fields.Select(item=>new CellStrainResult(item.I,item.J,item.K,item.Position,item.Strain)).ToArray():[];
        var stressFields=wantsStress?fields.Select(item=>new CellStressResult(item.I,item.J,item.K,item.Position,item.StressPascal,item.VonMisesPascal)).ToArray():[];
        var reportedReactions=analysis.RequestedFields.Contains(AnalysisResultField.ReactionForce)?reactions:[];
        var reportedStressProbes=analysis.RequestedFields.Contains(AnalysisResultField.Stress)?stressProbes:[];
        return new(analysis.Id, !diagnostics.Any(d=>d.Severity==AnalysisDiagnosticSeverity.Error), convergence, reportedDisplacements, reportedFields, reportedReactions, equilibrium, system, tiny,
            new(body.DomainTime,body.QuadratureTime,assemblyTime,boundaryTime,convergence.Runtime,recoveryTime,sparseBytes,resultBytes,body.SemanticFaceTime,body.BoundaryPlanTime,body.LoadAssemblyTime,constraintTime){Factorization=factorTime,FactorNonzeros=direct?.FactorNonzeros??0},diagnostics,loadEvidence,lowering,energy,reportedStressProbes,strainFields,stressFields)
            {
                RecoveredPeakStress=wantsStress?recoveredPeak:null,
                PeakClearOfSupports=wantsStress?clearPeak:null,
                NarrowSupports=narrowSupports,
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
                if(Math.Max(Math.Abs(x),Math.Max(Math.Abs(y),Math.Abs(z)))>1+1e-10||!mesh.IsAt(cell.Index,p)) continue;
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
    }

    private static BodySystem? Discretize(LinearElasticAnalysisIr analysis, MechanicsSolveOptions options, int offset, List<AnalysisDiagnostic> diagnostics)
    {
        TimeSpan domainTime, quadratureTime, authorityTime;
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
        domainTime = Stopwatch.GetElapsedTime(domainStart);

        var quadratureStart = Stopwatch.GetTimestamp();
        // Cells are independent and regions are read-only during classification, so the plans are built in
        // parallel into fixed slots and admitted in lattice order: the result does not depend on scheduling.
        var candidates = mesh.Leaves.Where(item => item.Classification != CellClassification.Outside).ToArray();
        // A cut cell with several pieces of material becomes one cell for each. Linear cells do not take part.
        var split = new Dictionary<CellIndex, CellPieces>();
        {
            var found = new CellPieces?[candidates.Length];
            Parallel.For(0, candidates.Length, index =>
            {
                if (candidates[index].Classification == CellClassification.Cut) found[index] = cache.Pieces.GetOrAdd(mesh.KeyOf(candidates[index].Index), _ => CellPieces.Create(region, candidates[index].Bounds));
            });
            for (var index = 0; index < candidates.Length; index++) if (found[index] is { } several) split[candidates[index].Index] = several;
            if (split.Count > 0 && basis.Order == 1)
            {
                diagnostics.Add(new("fea-gap-closed", AnalysisDiagnosticSeverity.Warning, $"{split.Count} linear cells hold both sides of a gap and solve it as if it were solid. Use quadratic cells, or a finer lattice.", analysis.Provenance));
                split.Clear();
            }
            if (split.Count > 0) candidates = candidates.SelectMany(cell => split.TryGetValue(cell.Index, out var several) ? Enumerable.Range(0, several.Count).Select(piece => cell with { Index = cell.Index with { Piece = piece } }) : [cell]).ToArray();
        }
        var plans = new MechanicsQuadraturePlan[candidates.Length];
        Parallel.For(0, candidates.Length, index =>
        {
            var cell = candidates[index];
            MechanicsQuadraturePlan Build()
            {
                var material = split.TryGetValue(cell.Index with { Piece = 0 }, out var pieces) ? new CellPieces.Region(region, pieces, cell.Index.Piece) : region;
                var plan = CreateQuadrature(material, cell, options.CutCellQuadraturePerAxis, options.CellOrder);
                if(plan.MaterialPoints.Count==0&&cell.Classification==CellClassification.Cut&&options.RetryEmptyCutCells)
                {
                    for(var order=Math.Max(options.CutCellQuadraturePerAxis+1,8);order<=32&&plan.MaterialPoints.Count==0;order*=2)plan=CreateQuadrature(material,cell,order,options.CellOrder);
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
        quadratureTime = Stopwatch.GetElapsedTime(quadratureStart);
        if (active.Count == 0)
        {
            diagnostics.Add(new("fea-empty-domain", AnalysisDiagnosticSeverity.Error, "Continuum discretization admitted no occupied mechanics cells.", analysis.Provenance));
            return null;
        }

        if (basis.Order > 1) mesh.Pieces = PieceMap.Build(mesh, region, active.Select(item => item.Cell).ToArray(), split, cache);
        if (mesh.Pieces is { Joined: > 0 } gaps)
            diagnostics.Add(new("fea-gap-joined", AnalysisDiagnosticSeverity.Warning, $"Part of the body came loose at {gaps.Joined} cell faces beside a gap and was joined there. Use a finer lattice near the gap.", analysis.Provenance));
        var nodeKeys = active.SelectMany(item => mesh.Keys(item.Cell.Index)).Distinct().OrderBy(item => item.K).ThenBy(item => item.J).ThenBy(item => item.I).ThenBy(item => item.Copy).ToArray();
        var nodeId = new NodeTable(mesh, nodeKeys.Select((key, id) => (key, id)).ToDictionary(item => item.key, item => item.id));
        var nodes = nodeKeys.Select((key, id) => new MechanicsNode(id, NodePosition(mesh.NodeLattice, key))).ToArray();
        var authorityStart=Stopwatch.GetTimestamp();
        var hangingKeys = mesh.HangingNodes(nodeKeys, active.Select(item => item.Cell.Index).ToHashSet(), out var hangingWeights);
        var hanging = hangingKeys.ToDictionary(pair => nodeId[pair.Key], pair => (Parents: pair.Value.Select(key => nodeId[key]).ToArray(), Weights: hangingWeights[pair.Key]));
        var basisPlan=ImmersedNumericalLowering.PlanBasis(active,nodeId,nodes,hanging);
        // Bodies share one system: this body's unknowns start after those of the bodies before it.
        if(offset>0)basisPlan=basisPlan with{NodeMappings=basisPlan.NodeMappings.ToDictionary(pair=>pair.Key,pair=>(IReadOnlyList<(int EffectiveNode,double Weight)>)pair.Value.Select(m=>(m.EffectiveNode+offset,m.Weight)).ToArray())};
        authorityTime=Stopwatch.GetElapsedTime(authorityStart);
        var constitutive = Constitutive(material.YoungsModulusPascal, material.PoissonRatio);
        return new BodySystem
        {
            Parts = (analysis, options, material, region, lattice, cache, basis, mesh, active, nodeId, nodes, hanging, basisPlan, constitutive, new ElementStrains(constitutive, basis)),
            Offset = offset, DomainTime = domainTime, QuadratureTime = quadratureTime, AuthorityTime = authorityTime,
        };
    }

    private static void AddVolume(BodySystem body, SparseSymmetricMatrix matrix)
    {
        var (_, options, _, _, lattice, cache, basis, mesh, active, nodeId, _, _, basisPlan, constitutive, strains) = body.Parts;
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
        for (var index = 0; index < active.Count; index++) cellMatrices[index] = cellMatrices[source[index]];
        body.CellMatrices = cellMatrices;
        // Edges of equal cells differ in their last bits.
        static double Digits(double edge) => double.Round(edge / double.Pow(10, double.Floor(double.Log10(edge))), 11) * double.Pow(10, double.Floor(double.Log10(edge)));
    }

    /// <summary>u · K u over the cells, without supports and contacts.</summary>
    private static double AlgebraicEnergy(BodySystem body, double[] solution)
    {
        var parts = new double[body.Active.Count];
        Parallel.For(0, parts.Length, index =>
        {
            var u = Local(body.NodeId.CellKeys(body.Active[index].Cell.Index).Select(key => body.NodeId[key]).ToArray(), solution);
            var k = body.CellMatrices[index]; double sum = 0;
            for (var i = 0; i < u.Length; i++)
            {
                double row = 0; for (var j = 0; j < u.Length; j++) row += k[i, j] * u[j];
                sum += row * u[i];
            }
            parts[index] = sum;
        });
        return parts.Sum();
    }

    private static void AddLoads(BodySystem body, double[] load, List<AnalysisDiagnostic> diagnostics)
    {
        var (analysis, options, material, region, _, _, basis, mesh, active, nodeId, nodes, _, basisPlan, _, _) = body.Parts;
        var loadEvidence=body.LoadEvidence;
        var boundaryPlans=new Dictionary<string,MechanicsBoundaryQuadraturePlan>(StringComparer.Ordinal);
        if(region is not IPlanarBoundaryDomainCapability planar)
        {
            diagnostics.Add(new("fea-selected-region-not-planar",AnalysisDiagnosticSeverity.Error,"The continuum body exposes no exact planar semantic-boundary contract.",analysis.Provenance));
            return;
        }
        MechanicsBoundaryQuadraturePlan? Plan(SemanticRegionBinding binding)
        {
            var key=binding.Path+"|"+binding.ExactBrepFaceId;if(boundaryPlans.TryGetValue(key,out var cached))return cached;
            var semanticStart=Stopwatch.GetTimestamp();bool resolved;PlanarBoundaryDomain domain;
            try{resolved=planar.TryResolvePlanarBoundary(binding.Path,binding.ExactBrepFaceId,out domain);}
            catch(NotSupportedException exception){body.SemanticFaceTime+=Stopwatch.GetElapsedTime(semanticStart);diagnostics.Add(new("fea-boundary-geometry-unsupported",AnalysisDiagnosticSeverity.Error,exception.Message,binding.Provenance));return null;}
            body.SemanticFaceTime+=Stopwatch.GetElapsedTime(semanticStart);
            if(!resolved&&region is ICurvedBoundaryCapability walls&&walls.TryResolveCurvedBoundary(binding.Path,binding.ExactBrepFaceId,out var wall))
            {
                var planStart=Stopwatch.GetTimestamp();
                try{return boundaryPlans[key]=MechanicsBoundaryQuadrature.Create(wall,binding,mesh,active.Select(item=>item.Cell.Index).ToHashSet());}
                catch(MechanicsBoundaryLoweringException exception){diagnostics.Add(new(exception.Code,AnalysisDiagnosticSeverity.Error,exception.Message,binding.Provenance));return null;}
                finally{body.BoundaryPlanTime+=Stopwatch.GetElapsedTime(planStart);}
            }
            if(!resolved){diagnostics.Add(new("fea-boundary-region-unresolved",AnalysisDiagnosticSeverity.Error,$"Semantic region '{binding.Path}' did not resolve to a flat, cylindrical, conical, spherical or toroidal face.",binding.Provenance));return null;}
            if(!domain.TryOrientFromMaterialSide(region,out domain)){diagnostics.Add(new("fea-material-side-ambiguity",AnalysisDiagnosticSeverity.Error,$"Semantic region '{binding.Path}' did not provide an unambiguous CIR material side.",binding.Provenance));return null;}
            try{var planStart=Stopwatch.GetTimestamp();var created=MechanicsBoundaryQuadrature.Create(domain,binding,active.Select(item=>item.Cell).ToArray(),basis);if(mesh.Pieces!=null)created=MechanicsBoundaryQuadrature.Seat(created,mesh,body.Carriers);body.BoundaryPlanTime+=Stopwatch.GetElapsedTime(planStart);boundaryPlans[key]=created;return created;}
            catch(MechanicsBoundaryLoweringException exception){diagnostics.Add(new(exception.Code,AnalysisDiagnosticSeverity.Error,exception.Message,binding.Provenance));return null;}
        }
        var loadAssemblyStart=Stopwatch.GetTimestamp();
        foreach (var boundaryLoad in analysis.Loads)
        {
            bool bearing=boundaryLoad.Kind==BoundaryLoadKind.Bearing;
            var walls=bearing&&boundaryLoad.Region.ExactBindingKind==Firmament.FirmamentAnalysisCompiler.CylinderWall
                ?boundaryLoad.Region.RecognizedFaceIds!.Select(id=>Plan(boundaryLoad.Region with{ExactBrepFaceId=id,RecognizedFaceIds=null})).ToArray():null;
            var plan=bearing?null:Plan(boundaryLoad.Region);
            if(!bearing && plan==null || walls?.Contains(null)==true) continue;
            var contributions=walls!=null
                ?IntegrateWallBearing(boundaryLoad,walls!,nodeId,nodes,diagnostics)
                :bearing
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
        body.LoadAssemblyTime=Stopwatch.GetElapsedTime(loadAssemblyStart);
        var constraintPlans=body.ConstraintPlans=analysis.Constraints.ToDictionary(item=>item.Id,item=>Plan(item.Region),StringComparer.Ordinal);
        foreach(var partial in analysis.Constraints.Where(c=>c.Components.Count<3&&constraintPlans[c.Id] is {Curved:true}))
            diagnostics.Add(new("fea-curved-partial-restraint",AnalysisDiagnosticSeverity.Error,$"'{partial.Id}' holds only {string.Join(", ",partial.Components.Order())} on a curved face. Fix all three components there, or put the restraint on a flat face.",partial.Provenance));
    }

    private static void AddConstraints(BodySystem body, SparseSymmetricMatrix matrix, double[] load, Dictionary<int,double> prescribed, List<AnalysisDiagnostic> diagnostics)
    {
        var (analysis, _, material, _, _, _, _, _, active, nodeId, nodes, _, basisPlan, constitutive, _) = body.Parts;
        var constraintPlans=body.ConstraintPlans;
        var boundaryChoices=body.Choices=SelectBoundaryEnforcement(analysis,constraintPlans,nodeId,nodes,basisPlan,active);
        var held = ResolveConstraints(analysis,constraintPlans,nodeId,nodes,basisPlan,boundaryChoices,diagnostics,out var constrainedNodes);
        body.ConstrainedNodes=constrainedNodes;
        foreach(var (index,value) in held)prescribed[index]=value;
        foreach(var constraint in analysis.Constraints)
        {
            var choice=boundaryChoices[constraint.Id];var plan=constraintPlans[constraint.Id];
            if(constraint.FoundationPascalPerMeter is double stiffness && plan!=null)
                AddFoundation(matrix,plan,nodeId,basisPlan.NodeMappings,stiffness);
            else if(choice.Kind==BoundaryEnforcementKind.SymmetricNitsche&&plan is not null)
                AddSymmetricNitsche(matrix,load,constraint,plan,nodeId,active,basisPlan.NodeMappings,constitutive,material.YoungsModulusPascal,choice.PenaltyScale);
        }
    }
}
