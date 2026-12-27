using Aetheris.Kernel.Core.Math;
using Aetheris.FEA.Analysis;
using Aetheris.Continuum.Boundaries;
using Aetheris.Continuum.Lattice;

namespace Aetheris.FEA.Mechanics;

public readonly record struct MechanicsQuadraturePoint(Point3D Position, double Weight, double Xi, double Eta, double Zeta);

/// <summary>
/// Solver integration evidence; intentionally distinct from Continuum GeometrySamplePlan. <see cref="Points"/> is the
/// integration rule. On a cut cell it is moment-fitted, so a point may lie outside the body and a weight may be
/// negative. <see cref="MaterialPoints"/> are occupied sample points with positive weights, for reading the field
/// inside the body; on a full cell they are the integration points.
/// </summary>
public sealed record MechanicsQuadraturePlan(string Rule, IReadOnlyList<MechanicsQuadraturePoint> Points, double IntegratedVolume, bool FullCellFastPath)
{
    private readonly IReadOnlyList<MechanicsQuadraturePoint>? materialPoints;
    public IReadOnlyList<MechanicsQuadraturePoint> MaterialPoints { get => materialPoints ?? Points; init => materialPoints = value; }
}

public readonly record struct MechanicsBoundaryQuadraturePoint(Point3D Position,double AreaWeight,Vector3D OutwardNormal,IReadOnlyList<double> ShapeFunctions);
public sealed record MechanicsBoundaryFragment(CellIndex Cell,IReadOnlyList<Point3D> Polygon,IReadOnlyList<MechanicsBoundaryQuadraturePoint> Points,double Area,string OwnershipKey);
public sealed record MechanicsBoundaryQuadraturePlan(string RegionPath,string BoundaryId,string? ExactBrepFaceId,BoundaryLocalFrame Frame,double ExactSelectedArea,Point3D ExactCentroid,IReadOnlyList<MechanicsBoundaryFragment> Fragments,string OwnershipRule,string MaterialSideEvidence,AnalysisProvenance? Provenance)
{
    public double IntegratedArea=>Fragments.Sum(item=>item.Area);
    public int QuadraturePointCount=>Fragments.Sum(item=>item.Points.Count);
    /// <summary>The face is not flat, so no plane of nodes stands for it.</summary>
    public bool Curved { get; init; }
}
public sealed record BoundaryLoadEvidence(string LoadId,string RegionPath,string BoundaryId,string? ExactBrepFaceId,double ExactArea,double IntegratedArea,Vector3D ExpectedResultant,Vector3D IntegratedResultant,Vector3D ExpectedMoment,Vector3D IntegratedMoment,double ResultantResidual,double MomentResidual,int OwnedFragments,int QuadraturePoints,string MaterialSideEvidence);
public sealed record BodyLoadEvidence(string LoadId,Vector3D AccelerationMetersPerSecondSquared,double DensityKilogramsPerCubicMeter,double IntegratedVolumeCubicMeters,Vector3D IntegratedResultantNewton,Vector3D IntegratedMomentNewtonMeters,int QuadraturePoints,string IntegrationPolicy);

public sealed record LargestDisplacement(Point3D Position, Vector3D DisplacementMeters);
public readonly record struct MechanicsNode(int Id, Point3D Position);
public readonly record struct SymmetricTensor(double XX, double YY, double ZZ, double XY, double YZ, double XZ)
{
    internal double VonMises()=>Math.Sqrt(.5*((XX-YY)*(XX-YY)+(YY-ZZ)*(YY-ZZ)+(ZZ-XX)*(ZZ-XX))+3*(XY*XY+YZ*YZ+XZ*XZ));
}
/// <summary>Section coordinate runs from -1 to +1 along the positive normal. Null for solid samples.</summary>
public sealed record SectionLocation(string PatchId,double NormalizedThickness,Vector3D PositiveNormal,Vector3D FirstAxis)
{
    public Vector3D SecondAxis => PositiveNormal.Cross(FirstAxis);
}
public sealed record CellFieldResult(int I, int J, int K, Point3D Position, SymmetricTensor Strain, SymmetricTensor StressPascal, double VonMisesPascal)
{
    public SectionLocation? Section { get; init; }
}
public sealed record CellStrainResult(int I,int J,int K,Point3D Position,SymmetricTensor Strain)
{
    public SectionLocation? Section { get; init; }
}
/// <summary>
/// Error evidence for one integration leaf: <see cref="Indicator"/> is the energy norm of recovered minus element stress
/// over the leaf (Zienkiewicz–Zhu), <see cref="Energy"/> the energy norm of the element stress, and
/// <see cref="PeakVonMisesPascal"/> the largest recovered von Mises stress at its material points.
/// </summary>
public sealed record LeafErrorEvidence(Aetheris.Continuum.Lattice.CellIndex Leaf,BoundingBox3D Bounds,int Level,double Indicator,double Energy,double PeakVonMisesPascal)
{
    /// <summary>Within the support clearance of a restraint whose edge has no finite stress.</summary>
    public bool NearSupport { get; init; }
    /// <summary>Root mean square of the stress error over the leaf, as a uniaxial stress of the same energy.</summary>
    public double StressErrorPascal { get; init; }
    /// <summary>Volume of material in the leaf, in cubic metres.</summary>
    public double Volume { get; init; }
}

/// <summary>Largest von Mises stress of the patch-recovered nodal field, over the body's material points.</summary>
public sealed record RecoveredStressPeak(Point3D Position,SymmetricTensor StressPascal,double VonMisesPascal);

public sealed record CellStressResult(int I,int J,int K,Point3D Position,SymmetricTensor CauchyStressPascal,double VonMisesPascal)
{
    public SectionLocation? Section { get; init; }
}
public sealed record NodalDisplacement(int NodeId, Point3D Position, Vector3D DisplacementMeters);
public sealed record ReactionResult(string ConstraintId, Vector3D ForceNewton)
{
    /// <summary>One reaction per authored condition: the faces of a several-face Region add up under its name.</summary>
    internal static List<ReactionResult> ByCondition(LinearElasticAnalysisIr analysis, IReadOnlyList<ReactionResult> reactions) =>
        reactions.Zip(analysis.Constraints, (reaction, constraint) => (Name: constraint.Condition ?? constraint.Id, reaction.ForceNewton))
            .GroupBy(r => r.Name, StringComparer.Ordinal)
            .Select(g => new ReactionResult(g.Key, g.Skip(1).Aggregate(g.First().ForceNewton, (sum, r) => sum + r.ForceNewton))).ToList();
}
public sealed record SolverConvergence(bool Converged, int Iterations, double InitialResidual, double FinalResidual, IReadOnlyList<double> ResidualHistory, TimeSpan Runtime,IReadOnlyList<double>? PreconditionedResidualHistory=null)
{
    /// <summary>Independent norm of b - A*x in solver coordinates. Converged and FinalResidual
    /// retain the historical recursive criterion for comparison with prior FEA studies.</summary>
    public double? RecomputedResidual { get; init; }
    /// <summary>The preconditioner PCG ran with. "Sparse Cholesky (…)" is an exact factor: PCG then only
    /// verifies the residual, in one or two iterations.</summary>
    public string? Method { get; init; }
}
public sealed record MechanicsPerformance(
    TimeSpan DomainSetup,TimeSpan QuadratureSetup,TimeSpan Assembly,TimeSpan BoundaryAssembly,TimeSpan Solve,TimeSpan Recovery,
    long SparseBytes,long ResultBytes,
    TimeSpan SemanticFaceResolution=default,TimeSpan LocalFaceProjectionAndClipping=default,TimeSpan LoadAssembly=default,TimeSpan ConstraintResolution=default)
{
    /// <summary>Ordering and factoring the constrained matrix. <see cref="Solve"/> is the iteration after it.</summary>
    public TimeSpan Factorization { get; init; }
    /// <summary>Entries in the direct factor, or 0 when the system was solved iteratively.</summary>
    public long FactorNonzeros { get; init; }
}
public sealed record TinyCellDiagnostics(double MinimumActiveFraction,int BelowOnePercent,int BelowFivePercent,int BelowTenPercent,IReadOnlyList<double> ActiveFractions);
public sealed record SparseSystemMetrics(int DegreesOfFreedom, int Nonzeros, double MaximumAsymmetry, bool Finite, bool DeterministicStructure, double AppliedLoadNewton, double IntegratedLoadResidualNewton,int CutCells=0,bool? IndependentSpdCheck=null,
    int RawDegreesOfFreedom=0,int ConstrainedDegreesOfFreedom=0,int AggregatedDegreesOfFreedom=0,double MinimumDiagonal=0,double MaximumDiagonal=0,double DiagonalRatio=0,double MinimumRowNorm=0,double MaximumRowNorm=0,double RowNormRatio=0);
public sealed record EquilibriumResult(Vector3D AppliedForceNewton, Vector3D ReactionForceNewton, Vector3D ResidualNewton)
{
    public MomentBalance? Moment { get; init; }
}
public sealed record MomentBalance(Point3D OriginMeters,Vector3D AppliedNewtonMeters,
    Vector3D ReactionNewtonMeters,Vector3D ResidualNewtonMeters);
public sealed record StrainEnergyConsistency(double AlgebraicJoule,double IntegratedContinuumJoule,double AbsoluteResidualJoule,double RelativeResidual);
public sealed record ExactStressProbe(string Label,Point3D Position,SymmetricTensor StressPascal,double HoopStressPascal,double? KirschReferencePascal,double? AbsoluteErrorPascal,string ReferenceAssumptions);
public enum ExperimentalPreconditionerKind { Identity, Jacobi, BlockJacobi3, IncompleteCholeskyZero, SparseCholesky }
public sealed record ExperimentalLinearSolverEvidence(
    bool SymmetricDiagonalEquilibration,
    double MinimumScale,
    double MaximumScale,
    string Preconditioner,
    double DiagonalShift,
    int FactorizationRetries,
    TimeSpan PreconditionerBuildTime,
    string ConvergenceReason,
    int? StagnationOnsetIteration,
    double InitialSolverResidual,
    double FinalSolverResidual,
    double FinalPhysicalResidual,
    IReadOnlyList<double> SolverResidualHistory,
    string SelectionPolicy="Explicit",
    double? SelectedUtility=null,
    IReadOnlyList<string>? RejectedCandidates=null,
    IReadOnlyList<double>? PreconditionedResidualHistory=null);
public sealed record NativeSheetMetalShellEvidence(
    string AnalysisSource,
    string SheetMetalBody,
    string Material,
    int PatchCount,
    int PanelPatchCount,
    int BendPatchCount,
    int OpeningCount,
    int InterfaceCount,
    int SharedDisplacementDegreesOfFreedom,
    double MaximumInterfaceMismatchMeters,
    IReadOnlyList<string> PatchIdentities,
    IReadOnlyList<string> InterfaceOrientations);
public sealed record ExperimentalShellEvidence(
    string Qualification,
    string GeometryMapType,
    BoundingBox3D MasterDomain,
    int MasterCellsR,
    int MasterCellsS,
    int PolynomialOrder,
    string Basis,
    double ThicknessMeters,
    double FictitiousStiffnessFactor,
    int QuadratureOrder,
    int MaxSubdivisionDepth,
    int InteriorCells,
    int CutCells,
    int FictitiousCells,
    int CutSubcellCount,
    double MinimumPhysicalCutFraction,
    double MinimumJacobianDeterminant,
    double MaximumJacobianDeterminant,
    IReadOnlyList<double> StressEvaluationThroughThicknessCoordinates,
    string DeterministicDiscretizationHash,
    ExperimentalLinearSolverEvidence? Solver=null,
    NativeSheetMetalShellEvidence? NativeSheetMetal=null);

public enum ImmersedBasisTreatmentKind { Ordinary, Aggregated, Hanging }
public enum BoundaryEnforcementKind { StrongNearestNode, SymmetricNitsche, ElasticFoundation }
public sealed record BasisSupportEvidence(int NodeId,Point3D Position,double PhysicalSupportMeasure,double NominalSupportMeasure,double NormalizedSupport,int ActiveIncidentCells);
public sealed record BasisTreatmentEvidence(int SourceNodeId,ImmersedBasisTreatmentKind Treatment,double Utility,IReadOnlyDictionary<string,double> Features,IReadOnlyList<string> Rejections,CellIndex? RootCell,IReadOnlyDictionary<int,double> ExtensionWeights,IReadOnlyDictionary<string,double>? CandidateUtilities=null);
public sealed record BoundaryEnforcementEvidence(string ConstraintId,string RegionPath,string? ExactBrepFaceId,BoundaryEnforcementKind Enforcement,double Utility,double MaximumNormalizedNodeOffset,double PenaltyScale,int SelectedNodes,IReadOnlyList<string> Rejections,double MaximumViolationMeters,double RmsViolationMeters,Vector3D ReactionNewton,IReadOnlyDictionary<string,double>? CandidateUtilities=null);
public sealed record NumericalLoweringEvidence(
    string PolicyId,string AuthorityMeaning,IReadOnlyList<BasisSupportEvidence> BasisSupports,IReadOnlyList<BasisTreatmentEvidence> BasisTreatments,IReadOnlyList<BoundaryEnforcementEvidence> BoundaryEnforcements,
    int BasisJudgmentCalls,int BoundaryJudgmentCalls,int FixedThresholdAggregationCount,string DeterministicHash,TimeSpan AuthoritySetup,TimeSpan StrategyAdmissionAndScoring,TimeSpan ConstraintAndStabilizationSetup);

public sealed record LinearElasticAnalysisResult(
    string AnalysisId,
    bool IsSuccess,
    SolverConvergence Solver,
    IReadOnlyList<NodalDisplacement> Displacements,
    IReadOnlyList<CellFieldResult> CellFields,
    IReadOnlyList<ReactionResult> Reactions,
    EquilibriumResult Equilibrium,
    SparseSystemMetrics System,
    TinyCellDiagnostics TinyCells,
    MechanicsPerformance Performance,
    IReadOnlyList<AnalysisDiagnostic> Diagnostics,
    IReadOnlyList<BoundaryLoadEvidence>? BoundaryLoads=null,
    NumericalLoweringEvidence? NumericalLowering=null,
    StrainEnergyConsistency? StrainEnergy=null,
    IReadOnlyList<ExactStressProbe>? StressProbes=null,
    IReadOnlyList<CellStrainResult>? StrainFields=null,
    IReadOnlyList<CellStressResult>? StressFields=null,
    ExperimentalShellEvidence? ExperimentalShell=null,
    IReadOnlyList<BodyLoadEvidence>? BodyLoads=null)
{
    /// <summary>Peak of the patch-recovered stress field; null when stress was not requested or the formulation has none.</summary>
    public RecoveredStressPeak? RecoveredPeakStress { get; init; }
    /// <summary>The largest stress outside <see cref="MechanicsSolveOptions.SupportClearance"/> of rigid restraints.</summary>
    public RecoveredStressPeak? PeakClearOfSupports { get; init; }
    /// <summary>Per-leaf error evidence of the solid solve, for adaptive refinement; empty for other formulations.</summary>
    public IReadOnlyList<LeafErrorEvidence> Leaves { get; init; } = [];
    internal IReadOnlyList<NarrowSupport> NarrowSupports { get; init; } = [];
    internal IReadOnlyList<double?> ProbeValues { get; init; } = [];
    internal IReadOnlyList<SymmetricTensor?> ProbeStresses { get; init; } = [];
    public LayeredPlateEvidence? LayeredPlate { get; init; }
    /// <summary>The largest displacement at a point of the material, and where. Null when a formulation reports nodes only.</summary>
    public LargestDisplacement? LargestDisplacement { get; init; }
    public double MaximumDisplacementMeters => LargestDisplacement is { } at ? at.DisplacementMeters.Length : Displacements.Count == 0 ? 0 : Displacements.Max(item => item.DisplacementMeters.Length);
    public double MaximumVonMisesPascal => RecoveredPeakStress is { } peak ? peak.VonMisesPascal : StressFields is { Count: >0 }?StressFields.Max(item=>item.VonMisesPascal):CellFields.Count == 0 ? 0 : CellFields.Max(item => item.VonMisesPascal);
}
