using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Firmament.Execution;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class CirBrepMaterializer
{
    private sealed class CrossDrillStrategy : ICirBrepMaterializerStrategy
    {
        private const string Pattern = "subtract(cylinder,cylinder)";
        public string Name => "subtract_cylinder_cross_drill";
        public bool IsAdmissible(CirBrepMaterializerContext context) => MatchPair(context, out _);
        public string RejectionReason(CirBrepMaterializerContext context) => MatchPair(context, out var reason) ? "admissible" : reason;
        public double Score(CirBrepMaterializerContext context) => context.ReplayLog is null ? 1d : 2d;

        private static bool MatchPair(CirBrepMaterializerContext context, out string reason)
        {
            if (context.Root is not SdfSubtractNode s || !RestrictedCylinderTrace.IsCylinder(s.Left) ||
                !RestrictedCylinderTrace.IsCylinder(s.Right))
            {
                reason = "Cross-drilling requires two cylinders in subtraction order.";
                return false;
            }
            return ReplayMatches(context, "cylinder", out reason);
        }

        public CirBrepMaterializationResult Materialize(CirBrepMaterializerContext context)
        {
            CirBrepMaterializationResult Reject(string code, string message) => Failed(Pattern, message,
                [new KernelDiagnostic(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, message, code)]);

            var root = (SdfSubtractNode)context.Root;
            var left = Discover(root.Left, SubtractOperandSide.Left);
            var right = Discover(root.Right, SubtractOperandSide.Right);
            if (left is null || right is null)
                return Reject("cir-cross-drill-frame", "Use two finite cylinders in rigid frames.");
            if (!left.Complete || !right.Complete)
                return Reject("cir-cross-drill-discovery", $"Cylinder discovery incomplete ({left.DeferredReason ?? right.DeferredReason}).");
            var trace = RestrictedCylinderTrace.Trace(left, right);
            if (!trace.IsSuccess || trace.Branches.Count != 2)
                return Reject("cir-cross-drill-branches",
                    $"Use perpendicular axes, keep the bore inside the side silhouette and clear both stock ends. Two full openings are required ({string.Join(", ", trace.Diagnostics)}).");

            // Trace order follows the radii. Subtraction order must follow the CIR.
            var stock = (CylinderWallParameterization)left.Field.Parameterization!;
            var cutter = (CylinderWallParameterization)right.Field.Parameterization!;
            var tol = ToleranceContext.Default;
            if (stock.X.Length - cutter.X.Length <= tol.Linear)
                return Reject("cir-cross-drill-radius", "Keep the cutter radius smaller than the stock radius by more than the modeling tolerance.");
            var positive = Fit(CylinderIntersectionBranch.PositiveCutterAxis);
            var negative = Fit(CylinderIntersectionBranch.NegativeCutterAxis);
            if (positive is null || negative is null)
                return Reject("cir-cross-drill-unqualified", "Both opening curves need qualified trims on both walls.");
            var a = positive.Edge.Authority;
            var along = (a.Center - cutter.Bottom).Dot(a.Tool.Axis.ToVector());
            var nearest = double.Max(0, double.Abs(a.Offset) - a.Tool.Radius);
            var extent = double.Sqrt((a.Host.Radius - nearest) * (a.Host.Radius + nearest));
            if (double.Min(along, cutter.Axis.Length - along) <= extent + tol.Linear)
                return Reject("cir-cross-drill-short", "Extend both cutter ends beyond the stock wall.");

            var seam = Direction3D.Create(a.Host.Axis.ToVector().Cross(a.Tool.Axis.ToVector()));
            var host = new CylinderSurface(stock.Bottom, a.Host.Axis, a.Host.Radius, seam);
            var region = BrepDiametralCrossHole.PrepareStock(host, stock.Axis.Length);
            var edit = BrepDiametralCrossHole.Apply(region, positive, negative, tol);
            if (!edit.IsSuccess)
                return Failed(Pattern, string.Join(" | ", edit.Diagnostics.Select(d => d.Message)), edit.Diagnostics);

            var wall = edit.Value.Topology.Faces.Single(f => !region.Body.Topology.TryGetFace(f.Id, out _));
            var source = $"cir:{context.LatestOperation?.FeatureId ?? "cut"}";
            var correspondence = new SemanticTopologyCorrespondence("Body",
                [new($"{source}.Wall", "Face", SemanticTopologyRole.HoleWallFace, source, Face: wall.Id)],
                ["cir-cylinder-discovery", "cir-cylinder-trace-both-walls-checked", "cir-cross-drill-region"]);
            return new(true, edit.Value, Pattern, null, [], "cir-cross-drill-region", Name, [], correspondence);

            QualifiedCylinderIntersectionPcurves? Fit(CylinderIntersectionBranch side) =>
                trace.Branches.SingleOrDefault(b => b.CylinderFit?.Edge.Authority.Branch == side)?.CylinderFit;

            RestrictedFieldDiscovery? Discover(SdfNode node, SubtractOperandSide side)
            {
                var wall = SourceSurfaceExtractor.Extract(node).Descriptors.SingleOrDefault(s => s.Family == SurfacePatchFamily.Cylindrical);
                if (wall is null || !wall.Transform.IsRigid() || wall.CylindricalGeometryEvidence is null) return null;
                return RestrictedFieldDiscovery.Discover(SurfaceRestrictedFieldFactory.ForSubtractSource(root, wall, side), 8);
            }
        }
    }
}
