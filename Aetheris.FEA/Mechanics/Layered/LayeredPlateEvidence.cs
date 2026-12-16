using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

/// <summary>World XY components of integral z sigma dz, in N m per metre of section.</summary>
public readonly record struct BendingMomentPerWidth(double XXNewton,double YYNewton,double XYNewton);
public sealed record PlateSection(int I,int J,Point3D MidpointMeters,BendingMomentPerWidth Bending);

/// <summary>Signed tangent stress in Pa. P1 is the bending solution, the remaining
/// coefficients multiply P3, P5, ... evaluated at normalized thickness in [-1,1].</summary>
public sealed record RimStressSample(Point3D MidpointMeters,Vector3D Tangent,
    double LinearTopHoopPascal,IReadOnlyList<double> HigherOddHoopPascal,
    double TopHoopPascal,double BottomHoopPascal,double HoopMomentPerWidthNewton)
{
    public string? Opening { get; init; }
}

public sealed record PlateRecoverySolve(int DegreesOfFreedom,int Nonzeros,int Iterations,
    double RelativeResidual,TimeSpan AssemblyAndSolve);

public sealed record LayeredPlateEvidence(string Qualification,Vector3D SpanDirection,
    int ActiveCells,int HangingNodes,double RelativeAreaError,double RelativeWorkError,
    double ClampMomentNewtonMeter,double RelativeMomentError,
    double? MeanTipDisplacementMeters,PlateRecoverySolve? Recovery,
    IReadOnlyList<PlateSection> Sections,IReadOnlyList<RimStressSample> Rim)
{
    public double? PeakAbsoluteHoopPascal => Rim.Count == 0 ? null : Rim.Max(r=>Math.Abs(r.TopHoopPascal));
}
