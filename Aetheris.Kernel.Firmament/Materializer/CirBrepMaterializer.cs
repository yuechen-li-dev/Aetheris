using Aetheris.Kernel.Core.Brep;
using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Execution;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class CirBrepMaterializer
{
    internal const string BoxMinusCylinderPattern = "subtract(box,cylinder)";
    internal const string BoxMinusBoxPattern = "subtract(box,box)";
    internal const string BoxMinusTorusPattern = "subtract(box,torus)";
    private static readonly JudgmentEngine<CirBrepMaterializerContext> Engine = new();
    private static readonly ICirBrepMaterializerStrategy[] Registry = [new SubtractBoxCylinderStrategy(), new SubtractBoxBoxStrategy(), new SubtractBoxTorusUnsupportedStrategy(), new CrossDrillStrategy()];

    internal static CirBrepMaterializationResult TryMaterialize(SdfNode root) => TryMaterialize(new CirBrepMaterializerContext(root, null));

    internal static CirBrepMaterializationResult TryMaterialize(CirBrepMaterializerContext context)
    {
        var candidates = Registry.Select((s, i) => new JudgmentCandidate<CirBrepMaterializerContext>(s.Name, s.IsAdmissible, s.Score, s.RejectionReason, i)).ToArray();
        var judgment = Engine.Evaluate(context, candidates);
        if (!judgment.IsSuccess)
        {
            var message = "No CIR→BRep materializer strategy matched. " + string.Join("; ", judgment.Rejections.Select(r => $"{r.CandidateName}: {r.Reason}"));
            return new(false, null, "unsupported", "no-strategy-matched", [], message, null, judgment.Rejections);
        }

        var selected = judgment.Selection!.Value.Candidate.Name;
        var result = Registry.Single(s => s.Name == selected).Materialize(context);
        return result with { SelectedStrategy = selected, StrategyRejections = judgment.Rejections };
    }

    internal sealed record CirBrepMaterializerContext(SdfNode Root, NativeGeometryReplayLog? ReplayLog)
    {
        internal NativeGeometryReplayOperation? LatestOperation => ReplayLog?.Operations.LastOrDefault(op => op.OperationKind.StartsWith("boolean:subtract", StringComparison.OrdinalIgnoreCase)) ?? ReplayLog?.Operations.LastOrDefault();
    }

    private interface ICirBrepMaterializerStrategy
    {
        string Name { get; }
        bool IsAdmissible(CirBrepMaterializerContext context);
        string RejectionReason(CirBrepMaterializerContext context);
        double Score(CirBrepMaterializerContext context);
        CirBrepMaterializationResult Materialize(CirBrepMaterializerContext context);
    }

    private sealed class SubtractBoxCylinderStrategy : ICirBrepMaterializerStrategy
    {
        public string Name => "subtract_box_cylinder";
        public bool IsAdmissible(CirBrepMaterializerContext context) => TryMatch(context, true, out _, out _);
        public string RejectionReason(CirBrepMaterializerContext context) => TryMatch(context, true, out _, out var reason) ? "admissible" : reason;
        public double Score(CirBrepMaterializerContext context) => context.ReplayLog is null ? 1d : 2d;

        public CirBrepMaterializationResult Materialize(CirBrepMaterializerContext context)
        {
            if (!TryMatch(context, true, out var m, out var reason)) return new(false, null, BoxMinusCylinderPattern, "strategy-no-longer-admissible", [], reason, Name, []);
            return EmitCut(m!, BoxMinusCylinderPattern, context.LatestOperation?.FeatureId ?? "cut");
        }
    }

    private sealed class SubtractBoxBoxStrategy : ICirBrepMaterializerStrategy
    {
        public string Name => "subtract_box_box";
        public bool IsAdmissible(CirBrepMaterializerContext context) => TryMatch(context, false, out _, out _);
        public string RejectionReason(CirBrepMaterializerContext context) => TryMatch(context, false, out _, out var reason) ? "admissible" : reason;
        public double Score(CirBrepMaterializerContext context) => context.ReplayLog is null ? 1d : 2d;
        public CirBrepMaterializationResult Materialize(CirBrepMaterializerContext context)
        {
            if (!TryMatch(context, false, out var m, out var reason)) return new(false, null, BoxMinusBoxPattern, "strategy-no-longer-admissible", [], reason, Name, []);
            return EmitCut(m!, BoxMinusBoxPattern, context.LatestOperation?.FeatureId ?? "cut");
        }
    }

    private sealed class SubtractBoxTorusUnsupportedStrategy : ICirBrepMaterializerStrategy
    {
        public string Name => "subtract_box_torus";
        public bool IsAdmissible(CirBrepMaterializerContext context) => TryMatchTorus(context, out _);
        public string RejectionReason(CirBrepMaterializerContext context) => TryMatchTorus(context, out var reason) ? "admissible" : reason;
        public double Score(CirBrepMaterializerContext context) => context.ReplayLog is null ? 0.5d : 3d;
        public CirBrepMaterializationResult Materialize(CirBrepMaterializerContext context)
        {
            if (!TryMatchTorus(context, out var reason)) return new(false, null, BoxMinusTorusPattern, "strategy-no-longer-admissible", [], reason, Name, []);
            return new(false, null, BoxMinusTorusPattern, "materialization-unsupported", [], "Replay-guided pattern subtract(box,torus) recognized, but no exact CIR→BRep torus subtract materializer exists yet.", Name, []);
        }
    }

    private sealed record Match(SdfBoxNode LeftBox, Vector3D LeftTranslation, Vector3D RightTranslation, SdfCylinderNode? Cylinder, SdfBoxNode? RightBox);
    private static bool TryMatch(CirBrepMaterializerContext context, bool cylinder, out Match? match, out string reason)
    {
        match = null;
        if (context.Root is not SdfSubtractNode s) { reason = "CIR root is not subtract."; return false; }
        if (!TryUnwrapTranslation(s.Left, out var lnode, out var lt) || lnode is not SdfBoxNode lb) { reason = "Subtract lhs must be translated/untranslated box with translation-only transforms."; return false; }
        if (!TryUnwrapTranslation(s.Right, out var rnode, out var rt)) { reason = "Subtract rhs contains unsupported non-translation transform."; return false; }
        if (!ReplayMatches(context, cylinder ? "cylinder" : "box", out reason)) return false;
        if (cylinder && rnode is SdfCylinderNode rc) { match = new(lb, lt, rt, rc, null); reason = "matched"; return true; }
        if (!cylinder && rnode is SdfBoxNode rb) { match = new(lb, lt, rt, null, rb); reason = "matched"; return true; }
        reason = cylinder ? "Subtract rhs must be translated/untranslated cylinder." : "Subtract rhs must be translated/untranslated box.";
        return false;
    }

    private static bool ReplayMatches(CirBrepMaterializerContext context, string expectedToolKind, out string reason)
    {
        if (context.ReplayLog is null) { reason = "Replay log missing; using CIR tree-only fallback."; return true; }
        var op = context.LatestOperation;
        if (op is null) { reason = "Replay log present but contains no operations."; return false; }
        if (!op.OperationKind.StartsWith("boolean:subtract", StringComparison.OrdinalIgnoreCase)) { reason = $"Replay/CIR mismatch: expected latest replay operation boolean:subtract, got '{op.OperationKind}'."; return false; }
        if (!string.IsNullOrWhiteSpace(op.ToolKind) && !string.Equals(op.ToolKind, expectedToolKind, StringComparison.OrdinalIgnoreCase)) { reason = $"Replay/CIR mismatch: expected replay tool kind '{expectedToolKind}', got '{op.ToolKind}'."; return false; }
        reason = "matched"; return true;
    }

    private static bool TryMatchTorus(CirBrepMaterializerContext context, out string reason)
    {
        if (context.Root is not SdfSubtractNode s) { reason = "CIR root is not subtract."; return false; }
        if (!TryUnwrapTranslation(s.Left, out var lnode, out _) || lnode is not SdfBoxNode) { reason = "Subtract lhs must be translated/untranslated box with translation-only transforms."; return false; }
        if (!TryUnwrapTranslation(s.Right, out var rnode, out _) || rnode is not SdfTorusNode) { reason = "Subtract rhs must be translated/untranslated torus."; return false; }
        return ReplayMatches(context, "torus", out reason);
    }

    private static CirBrepMaterializationResult Failed(string pattern, string message, IReadOnlyList<KernelDiagnostic> d) => new(false, null, pattern, "materialize-failed", d, message, null, []);

    // CIR primitives are centred. Preserve both world frames and clip the removal to the
    // stock's axial interval before asking the same planar arrangement used by Compose.
    private static CirBrepMaterializationResult EmitCut(Match m, string pattern, string featureId)
    {
        CirBrepMaterializationResult Reject(string reason) => Failed(pattern, reason,
            [new KernelDiagnostic(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, reason, "Firmament.CirRematerializer")]);

        var stock = m.LeftBox;
        var s = m.LeftTranslation;
        var t = m.RightTranslation;
        var zMin = s.Z - stock.Depth / 2;
        var zMax = s.Z + stock.Depth / 2;
        var halfDepth = (m.Cylinder?.Height ?? m.RightBox!.Depth) / 2;
        var from = double.Max(zMin, t.Z - halfDepth);
        var to = double.Min(zMax, t.Z + halfDepth);
        var dx = double.Abs(t.X - s.X) - stock.Width / 2;
        var dy = double.Abs(t.Y - s.Y) - stock.Height / 2;
        var overlaps = m.Cylinder is { } circle
            ? double.Hypot(double.Max(dx, 0), double.Max(dy, 0)) < circle.Radius
            : dx < m.RightBox!.Width / 2 && dy < m.RightBox.Height / 2;
        if (!(from < to && overlaps))
            return Reject($"Tool '{featureId}' does not cut into the stock.");

        var toolKey = $"tool:{featureId}";
        var profiles = new Dictionary<string, ResolvedProfile2D>(StringComparer.Ordinal)
        {
            ["stock"] = Rectangle("stock", s, stock),
            [toolKey] = m.Cylinder is { } cylinder
                ? Profile(toolKey, [("Wall", new LineArcFullCircle2D((t.X, t.Y), cylinder.Radius))])
                : Rectangle(toolKey, t, m.RightBox!, (s, stock))
        };
        PrismaticProfileOperation[] operations =
        [
            new("Stock", PrismaticProfileIntent.Base, "stock", zMin, zMax, "Stock", "cir:stock"),
            new(featureId, PrismaticProfileIntent.Remove, toolKey, from, to, "Relief", $"cir:{featureId}")
        ];
        var composition = new PrismaticProfileCompositionFeature("Body", "XY", "+Z",
            new PrismaticProfilePlacement("LegacyImplicitWorldXY", 0, 0, 0, "XY", "+Z", "+X", false),
            operations, new[] { zMin, from, to, zMax }.Distinct().Order().ToArray(), "cir");
        var stack = PrismaticSectionStackCompiler.Normalize(new(composition, profiles, []), out var diagnostics);
        if (stack is null) return Reject(string.Join(" | ", diagnostics));
        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        if (emitted.Body is null) return Reject(string.Join(" | ", emitted.Diagnostics));
        return new(true, emitted.Body, pattern, null, [], "cir-section-stack", null, [], emitted.Correspondence);
    }

    private static ResolvedProfile2D Rectangle(string name, Vector3D center, SdfBoxNode box,
        (Vector3D Center, SdfBoxNode Box)? stock = null)
    {
        var x0 = center.X - box.Width / 2;
        var x1 = center.X + box.Width / 2;
        var y0 = center.Y - box.Height / 2;
        var y1 = center.Y + box.Height / 2;
        // Only the intersection with stock matters. Extend exactly flush tool sides
        // outward to avoid coincident add/remove curves without moving any cut face.
        if (stock is { } host)
        {
            if (x0 == host.Center.X - host.Box.Width / 2) x0 -= host.Box.Width;
            if (x1 == host.Center.X + host.Box.Width / 2) x1 += host.Box.Width;
            if (y0 == host.Center.Y - host.Box.Height / 2) y0 -= host.Box.Height;
            if (y1 == host.Center.Y + host.Box.Height / 2) y1 += host.Box.Height;
        }
        return Profile(name, [
            ("Bottom", new LineArcLineSegment2D((x0,y0), (x1,y0))),
            ("Right", new LineArcLineSegment2D((x1,y0), (x1,y1))),
            ("Top", new LineArcLineSegment2D((x1,y1), (x0,y1))),
            ("Left", new LineArcLineSegment2D((x0,y1), (x0,y0)))
        ]);
    }

    private static ResolvedProfile2D Profile(string name, (string Id, LineArcProfileCurve2D Curve)[] curves) =>
        new(name, "XY", [new ResolvedProfileLoop2D("Outer", true, curves.Select(c =>
            new ResolvedProfileSegment2D(c.Id, c.Curve,
                new ProfileSegmentProvenance($"profile:{name}.Outer.{c.Id}", $"cir:{name}", "cir", "CIR", "XY"))).ToArray())]);

    private static bool TryUnwrapTranslation(SdfNode node, out SdfNode unwrapped, out Vector3D translation) { var total = Vector3D.Zero; var cur = node; while (cur is SdfTransformNode tr) { if (!TryExtractPureTranslation(tr.Transform, out var local)) { unwrapped = node; translation = Vector3D.Zero; return false; } total += local; cur = tr.Child; } unwrapped = cur; translation = total; return true; }
    private static bool TryExtractPureTranslation(Transform3D transform, out Vector3D translation) { var o = transform.Apply(Point3D.Origin); var x = transform.Apply(new Point3D(1,0,0)); var y = transform.Apply(new Point3D(0,1,0)); var z = transform.Apply(new Point3D(0,0,1)); var eps=1e-9d; if(!NearlyEqual(x-o,new Vector3D(1,0,0),eps)||!NearlyEqual(y-o,new Vector3D(0,1,0),eps)||!NearlyEqual(z-o,new Vector3D(0,0,1),eps)){ translation=Vector3D.Zero; return false;} translation=o-Point3D.Origin; return true; }
    private static bool NearlyEqual(Vector3D l, Vector3D r, double eps) => double.Abs(l.X-r.X)<=eps && double.Abs(l.Y-r.Y)<=eps && double.Abs(l.Z-r.Z)<=eps;
}

internal sealed record CirBrepMaterializationResult(bool IsSuccess, BrepBody? Body, string PatternName, string? UnsupportedReason, IReadOnlyList<KernelDiagnostic> Diagnostics, string Message, string? SelectedStrategy, IReadOnlyList<JudgmentRejection> StrategyRejections, SemanticTopologyCorrespondence? Correspondence = null);
