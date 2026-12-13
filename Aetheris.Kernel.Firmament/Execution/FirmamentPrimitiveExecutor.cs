using Aetheris.Kernel.Core.Brep.Boolean;
using System.Globalization;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Blends;
using Aetheris.Kernel.Core.Brep.EdgeFinishing;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Analysis;
using Aetheris.Kernel.Firmament.Connectors;
using Aetheris.Kernel.Firmament.Lowering;
using Aetheris.Kernel.Firmament.Validation;
using Aetheris.Kernel.StandardLibrary;

namespace Aetheris.Kernel.Firmament.Execution;

internal static class FirmamentPrimitiveExecutor
{
    public static KernelResult<FirmamentPrimitiveExecutionResult> Execute(FirmamentPrimitiveLoweringPlan loweringPlan)
        => Execute(loweringPlan, FirmamentAirChamferExperimentalOptions.Disabled);

    internal static KernelResult<FirmamentPrimitiveExecutionResult> Execute(
        FirmamentPrimitiveLoweringPlan loweringPlan,
        FirmamentAirChamferExperimentalOptions airChamferExperimentalOptions)
    {
        ArgumentNullException.ThrowIfNull(loweringPlan);
        ArgumentNullException.ThrowIfNull(airChamferExperimentalOptions);

        var executedPrimitives = new List<FirmamentExecutedPrimitive>(loweringPlan.Primitives.Count);
        var executedBooleans = new List<FirmamentExecutedBoolean>(loweringPlan.Booleans.Count);
        var publishedBodiesByFeatureId = new Dictionary<string, BrepBody>(StringComparer.Ordinal);
        var booleanExecutionBodiesByFeatureId = new Dictionary<string, BrepBody>(StringComparer.Ordinal);
        var featureGraphStates = new Dictionary<string, FirmamentSafeSubtractFeatureGraphState>(StringComparer.Ordinal);
        var resolvedPlacementByOpIndex = new Dictionary<int, NativeGeometryResolvedPlacement>();

        // Internal callers can supply a lowered plan without going through the V1 reader.
        var retired = loweringPlan.Booleans.FirstOrDefault(op => op.Kind is FirmamentLoweredBooleanKind.Add
            or FirmamentLoweredBooleanKind.Subtract or FirmamentLoweredBooleanKind.Intersect);
        if (retired is not null)
            return KernelResult<FirmamentPrimitiveExecutionResult>.Failure(
                [Compatibility.V1.FirmamentBooleanMigration.Retired(retired.Kind.ToString().ToLowerInvariant())]);

        foreach (var primitive in loweringPlan.Primitives.OrderBy(p => p.OpIndex))
        {
            var bodyResult = ExecutePrimitive(primitive, publishedBodiesByFeatureId);
            if (!bodyResult.IsSuccess)
            {
                return KernelResult<FirmamentPrimitiveExecutionResult>.Failure(bodyResult.Diagnostics);
            }

            executedPrimitives.Add(new FirmamentExecutedPrimitive(primitive.OpIndex, primitive.FeatureId, primitive.Kind, bodyResult.Value.Published, bodyResult.Value.BoxConstructionTopology));
            resolvedPlacementByOpIndex[primitive.OpIndex] = BuildResolvedPlacement(primitive.Placement, bodyResult.Value.PlacementTranslation);
            publishedBodiesByFeatureId[primitive.FeatureId] = bodyResult.Value.Published;
            booleanExecutionBodiesByFeatureId[primitive.FeatureId] = bodyResult.Value.LegacyForBoolean;
            featureGraphStates[primitive.FeatureId] = primitive.Kind switch
            {
                FirmamentLoweredPrimitiveKind.Box when primitive.StockChamfer is null && primitive.Parameters is FirmamentLoweredBoxParameters { UniformFilletRadius: null } => FirmamentSafeSubtractFeatureGraphState.BoxRoot,
                FirmamentLoweredPrimitiveKind.Cylinder => FirmamentSafeSubtractFeatureGraphState.CylinderRoot,
                _ => FirmamentSafeSubtractFeatureGraphState.Other
            };
        }

        foreach (var boolean in loweringPlan.Booleans.OrderBy(b => b.OpIndex))
        {
            if (!booleanExecutionBodiesByFeatureId.TryGetValue(boolean.PrimaryReferenceFeatureId, out var baseBody))
            {
                continue;
            }

            if (boolean.Kind == FirmamentLoweredBooleanKind.Draft)
            {
                var draftResult = ExecuteBoundedDraftOnRecognizedOrthogonalRoot(boolean, baseBody, featureGraphStates);
                if (!draftResult.IsSuccess)
                {
                    return KernelResult<FirmamentPrimitiveExecutionResult>.Failure(
                    [
                        CreateBooleanExecutionFailureDiagnostic(boolean),
                        .. WithBooleanContext(boolean, draftResult.Diagnostics)
                    ]);
                }

                var draftedBody = draftResult.Value;
                executedBooleans.Add(new FirmamentExecutedBoolean(boolean.OpIndex, boolean.FeatureId, boolean.Kind, draftedBody));
                publishedBodiesByFeatureId[boolean.FeatureId] = draftedBody;
                booleanExecutionBodiesByFeatureId[boolean.FeatureId] = draftedBody;
                featureGraphStates[boolean.FeatureId] = FirmamentSafeSubtractFeatureGraphState.Other;
                resolvedPlacementByOpIndex[boolean.OpIndex] = BuildResolvedPlacement(boolean.Placement, Vector3D.Zero);
                continue;
            }

            if (boolean.Kind == FirmamentLoweredBooleanKind.Chamfer)
            {
                var chamferResult = ExecuteBoundedChamferOnRecognizedOrthogonalRoot(boolean, baseBody, featureGraphStates);
                if (!chamferResult.IsSuccess)
                {
                    return KernelResult<FirmamentPrimitiveExecutionResult>.Failure(
                    [
                        CreateBooleanExecutionFailureDiagnostic(boolean),
                        .. WithBooleanContext(boolean, chamferResult.Diagnostics)
                    ]);
                }

                var selectedChamfer = SelectAirChamferExperimentalRouteOrLegacy(
                    boolean,
                    baseBody,
                    featureGraphStates.TryGetValue(boolean.PrimaryReferenceFeatureId, out var chamferSourceState) ? chamferSourceState : FirmamentSafeSubtractFeatureGraphState.Other,
                    distance: TryReadFiniteChamferDistance(boolean, out var parsedDistance) ? parsedDistance : double.NaN,
                    legacyBody: chamferResult.Value,
                    airChamferExperimentalOptions);
                var chamferedBody = selectedChamfer.Body;
                executedBooleans.Add(new FirmamentExecutedBoolean(boolean.OpIndex, boolean.FeatureId, boolean.Kind, chamferedBody));
                publishedBodiesByFeatureId[boolean.FeatureId] = chamferedBody;
                booleanExecutionBodiesByFeatureId[boolean.FeatureId] = chamferedBody;
                featureGraphStates[boolean.FeatureId] = FirmamentSafeSubtractFeatureGraphState.Other;
                resolvedPlacementByOpIndex[boolean.OpIndex] = BuildResolvedPlacement(boolean.Placement, Vector3D.Zero);
                continue;
            }

            // The V1 concave fillet required additive-root history. That history can
            // no longer be produced, even when a caller supplies its own lowered plan.
            if (boolean.Kind == FirmamentLoweredBooleanKind.Fillet)
                return KernelResult<FirmamentPrimitiveExecutionResult>.Failure([
                    new KernelDiagnostic(KernelDiagnosticCode.NotImplemented, KernelDiagnosticSeverity.Error,
                        "V1 concave fillets require a retired boolean root. Use an arc in the V2 stock profile or a supported EdgeFinish.",
                        "Firmament.V1.Fillet")]);

            return KernelResult<FirmamentPrimitiveExecutionResult>.Failure([CreateBooleanExecutionFailureDiagnostic(boolean)]);
        }

        var replayLog = BuildReplayLog(loweringPlan, resolvedPlacementByOpIndex);
        BrepBody? materializedBody = null;
        if (executedBooleans.Count > 0)
        {
            materializedBody = executedBooleans.OrderBy(b => b.OpIndex).Last().Body;
        }
        else if (executedPrimitives.Count > 0)
        {
            materializedBody = executedPrimitives.OrderBy(p => p.OpIndex).Last().Body;
        }

        var nativeState = new NativeGeometryState(
            NativeGeometryExecutionMode.BRepActive,
            NativeGeometryMaterializationAuthority.BRepAuthoritative,
            materializedBody,
            null,
            replayLog,
            [],
            BuildCirMirrorState(loweringPlan));

        return KernelResult<FirmamentPrimitiveExecutionResult>.Success(new FirmamentPrimitiveExecutionResult(executedPrimitives, executedBooleans, nativeState));
    }




    private static NativeGeometryCirMirrorState BuildCirMirrorState(FirmamentPrimitiveLoweringPlan loweringPlan)
    {
        var lower = FirmamentCirLowerer.Lower(loweringPlan);
        if (!lower.IsSuccess)
        {
            return new NativeGeometryCirMirrorState(
                CirMirrorStatus.Unsupported,
                null,
                lower.Diagnostics.Select(d => new NativeGeometryCirMirrorDiagnostics(d.Message, null, d.Source)).ToArray());
        }

        var analysis = CirNativeAnalysisService.AnalyzeNode(lower.Value.Root, denseResolution: 28);
        if (!analysis.Success || analysis.Bounds is null || analysis.Volume is null)
        {
            var diagnostics = analysis.Diagnostics
                .Select(d => new NativeGeometryCirMirrorDiagnostics(d.Message, d.OpIndex, d.FeatureId))
                .ToList();
            if (!analysis.Success && diagnostics.Count == 0)
            {
                diagnostics.Add(new NativeGeometryCirMirrorDiagnostics("CIR mirror analysis failed.", null, null));
            }

            return new NativeGeometryCirMirrorState(CirMirrorStatus.Failed, null, diagnostics);
        }

        var summary = new NativeGeometryCirMirrorSummary(
            analysis.Bounds.Min,
            analysis.Bounds.Max,
            analysis.Volume.EstimatedVolume,
            analysis.Volume.Approximate,
            analysis.Volume.Resolution);

        return new NativeGeometryCirMirrorState(CirMirrorStatus.Available, summary, []) { RuntimeRoot = lower.Value.Root };
    }

    private static IReadOnlyList<KernelDiagnostic> WithBooleanContext(FirmamentLoweredBoolean boolean, IReadOnlyList<KernelDiagnostic> diagnostics)
        => diagnostics.Select(diagnostic =>
        {
            if (diagnostic.Message.Contains($"Boolean feature '{boolean.FeatureId}'", StringComparison.Ordinal))
            {
                return diagnostic;
            }

            return diagnostic with
            {
                Message = $"Boolean feature '{boolean.FeatureId}' ({boolean.Kind.ToString().ToLowerInvariant()}): {diagnostic.Message}"
            };
        }).ToArray();

    private static KernelDiagnostic CreateBooleanExecutionFailureDiagnostic(FirmamentLoweredBoolean boolean)
        => new(
            KernelDiagnosticCode.NotImplemented,
            KernelDiagnosticSeverity.Error,
            $"Requested boolean feature '{boolean.FeatureId}' ({boolean.Kind.ToString().ToLowerInvariant()}) could not be executed.",
            Source: "firmament");


    private static NativeGeometryReplayLog BuildReplayLog(FirmamentPrimitiveLoweringPlan loweringPlan, IReadOnlyDictionary<int, NativeGeometryResolvedPlacement> resolvedPlacementByOpIndex)
    {
        var replayOps = new List<NativeGeometryReplayOperation>(loweringPlan.Primitives.Count + loweringPlan.Booleans.Count);

        replayOps.AddRange(loweringPlan.Primitives
            .OrderBy(p => p.OpIndex)
            .Select(p => new NativeGeometryReplayOperation(
                p.OpIndex,
                p.FeatureId,
                $"primitive:{p.Kind.ToString().ToLowerInvariant()}",
                null,
                null,
                null,
                SummarizePlacement(p.Placement),
                ResolveReplayPlacement(p.OpIndex, p.Placement, resolvedPlacementByOpIndex),
                null)));

        replayOps.AddRange(loweringPlan.Booleans
            .OrderBy(b => b.OpIndex)
            .Select(b => new NativeGeometryReplayOperation(
                b.OpIndex,
                b.FeatureId,
                $"boolean:{b.Kind.ToString().ToLowerInvariant()}",
                b.PrimaryReferenceFeatureId,
                b.Tool.OpName,
                b.Tool.RawFields.TryGetValue("id", out var toolId) ? toolId : null,
                SummarizePlacement(b.Placement),
                ResolveReplayPlacement(b.OpIndex, b.Placement, resolvedPlacementByOpIndex),
                b.Tool.RawValue)));

        return new NativeGeometryReplayLog(replayOps.OrderBy(o => o.OpIndex).ToArray());
    }

    private static string? SummarizePlacement(FirmamentLoweredPlacement? placement)
    {
        if (placement is null)
        {
            return null;
        }

        var anchor = placement.On switch
        {
            FirmamentLoweredPlacementOriginAnchor => "origin",
            FirmamentLoweredPlacementSelectorAnchor selector => selector.Selector,
            _ => "unknown"
        };

        var offset = placement.Offset.Count == 3
            ? $"[{placement.Offset[0]},{placement.Offset[1]},{placement.Offset[2]}]"
            : "[]";

        return $"on={anchor};offset={offset};semantic={placement.UsesSemanticAnchor}";
    }

    private static NativeGeometryResolvedPlacement ResolveReplayPlacement(
        int opIndex,
        FirmamentLoweredPlacement? placement,
        IReadOnlyDictionary<int, NativeGeometryResolvedPlacement> resolvedPlacementByOpIndex)
    {
        if (resolvedPlacementByOpIndex.TryGetValue(opIndex, out var resolved))
        {
            return resolved;
        }

        return BuildResolvedPlacement(placement, Vector3D.Zero);
    }

    private static NativeGeometryResolvedPlacement BuildResolvedPlacement(FirmamentLoweredPlacement? placement, Vector3D translation)
    {
        if (placement is null)
        {
            return new NativeGeometryResolvedPlacement(NativeGeometryPlacementKind.None, null, null, Vector3D.Zero, Vector3D.Zero, true, null);
        }

        var offset = placement.Offset.Count == 3
            ? new Vector3D(placement.Offset[0], placement.Offset[1], placement.Offset[2])
            : Vector3D.Zero;

        if (!string.IsNullOrWhiteSpace(placement.AroundAxis))
        {
            return new NativeGeometryResolvedPlacement(NativeGeometryPlacementKind.AroundAxis, null, null, offset, translation, false, "Around-axis placement replay facts are deferred in CIR-F2.5.");
        }

        if (placement.On is FirmamentLoweredPlacementSelectorAnchor selectorAnchor)
        {
            var i = selectorAnchor.Selector.IndexOf('.', StringComparison.Ordinal);
            if (i <= 0 || i >= selectorAnchor.Selector.Length - 1)
            {
                return new NativeGeometryResolvedPlacement(NativeGeometryPlacementKind.Unsupported, null, null, offset, translation, false, $"Unsupported placement selector '{selectorAnchor.Selector}' for replay facts.");
            }

            return new NativeGeometryResolvedPlacement(
                NativeGeometryPlacementKind.OnFace,
                selectorAnchor.Selector[..i],
                selectorAnchor.Selector[(i + 1)..],
                offset,
                translation,
                true,
                null);
        }

        return new NativeGeometryResolvedPlacement(NativeGeometryPlacementKind.Offset, null, null, offset, translation, true, null);
    }

    private static KernelResult<FirmamentExecutedPrimitiveBodies> ExecutePrimitive(FirmamentLoweredPrimitive primitive, IReadOnlyDictionary<string, BrepBody> publishedBodies)
    {
        var legacyResult = ExecuteLegacyPrimitive(primitive, out var boxTopology);
        if (!legacyResult.IsSuccess)
        {
            return KernelResult<FirmamentExecutedPrimitiveBodies>.Failure(legacyResult.Diagnostics);
        }

        var defaultFrameBody = ApplyDefaultLocalFrame(primitive, legacyResult.Value);
        var placementResult = FirmamentPlacementResolver.ResolvePlacementTranslation(primitive, publishedBodies);
        if (!placementResult.IsSuccess)
        {
            return KernelResult<FirmamentExecutedPrimitiveBodies>.Failure(placementResult.Diagnostics);
        }

        var publishedBody = TranslateBody(defaultFrameBody, placementResult.Value);
        return KernelResult<FirmamentExecutedPrimitiveBodies>.Success(new FirmamentExecutedPrimitiveBodies(publishedBody, legacyResult.Value, placementResult.Value, boxTopology));
    }

    private static BrepBody ApplyDefaultLocalFrame(FirmamentLoweredPrimitive primitive, BrepBody body)
    {
        return primitive.Kind switch
        {
            FirmamentLoweredPrimitiveKind.Box => TranslateBody(body, new Vector3D(0d, 0d, FirmamentStockFrame.ForBox(
                ((FirmamentLoweredBoxParameters)primitive.Parameters).SizeX,
                ((FirmamentLoweredBoxParameters)primitive.Parameters).SizeY,
                ((FirmamentLoweredBoxParameters)primitive.Parameters).SizeZ).KernelCenteredToStockZ)),
            FirmamentLoweredPrimitiveKind.Cylinder => TranslateBody(body, new Vector3D(0d, 0d, ((FirmamentLoweredCylinderParameters)primitive.Parameters).Height * 0.5d)),
            FirmamentLoweredPrimitiveKind.Cone => TranslateBody(body, new Vector3D(0d, 0d, ((FirmamentLoweredConeParameters)primitive.Parameters).Height * 0.5d)),
            FirmamentLoweredPrimitiveKind.TriangularPrism => TranslateBody(body, new Vector3D(0d, 0d, ((FirmamentLoweredTriangularPrismParameters)primitive.Parameters).Height * 0.5d)),
            FirmamentLoweredPrimitiveKind.HexagonalPrism => TranslateBody(body, new Vector3D(0d, 0d, ((FirmamentLoweredHexagonalPrismParameters)primitive.Parameters).Height * 0.5d)),
            FirmamentLoweredPrimitiveKind.StraightSlot => TranslateBody(body, new Vector3D(0d, 0d, ((FirmamentLoweredStraightSlotParameters)primitive.Parameters).Height * 0.5d)),
            FirmamentLoweredPrimitiveKind.RoundedCornerBox => TranslateBody(body, new Vector3D(0d, 0d, ((FirmamentLoweredRoundedCornerBoxParameters)primitive.Parameters).Height * 0.5d)),
            FirmamentLoweredPrimitiveKind.SlotCut => TranslateBody(body, new Vector3D(0d, 0d, ((FirmamentLoweredSlotCutParameters)primitive.Parameters).Height * 0.5d)),
            _ => body
        };
    }

    private static KernelResult<BrepBody> ExecuteLegacyPrimitive(FirmamentLoweredPrimitive primitive,
        out BrepExtrudeConstructionTopology? boxTopology)
    {
        boxTopology = null;
        if (primitive.Kind == FirmamentLoweredPrimitiveKind.Box)
        {
            var box = (FirmamentLoweredBoxParameters)primitive.Parameters;
            if (primitive.StockChamfer is { } chamfer) return ConvexStockPrimitives.CreateChamferedBox(box.SizeX, box.SizeY, box.SizeZ, chamfer.Distance, chamfer.Corner);
            if (box.UniformFilletRadius is { } rounding) return ConvexStockPrimitives.CreateRoundedBox(box.SizeX, box.SizeY, box.SizeZ, rounding);
            return BrepPrimitives.CreateBoxWithTopology(box.SizeX, box.SizeY, box.SizeZ, out boxTopology);
        }
        return primitive.Kind switch
        {
            FirmamentLoweredPrimitiveKind.Cylinder => BrepPrimitives.CreateCylinder(((FirmamentLoweredCylinderParameters)primitive.Parameters).Radius, ((FirmamentLoweredCylinderParameters)primitive.Parameters).Height),
            FirmamentLoweredPrimitiveKind.Cone => ExecuteCone((FirmamentLoweredConeParameters)primitive.Parameters),
            FirmamentLoweredPrimitiveKind.Torus => BrepPrimitives.CreateTorus(((FirmamentLoweredTorusParameters)primitive.Parameters).MajorRadius, ((FirmamentLoweredTorusParameters)primitive.Parameters).MinorRadius),
            FirmamentLoweredPrimitiveKind.Ellipsoid when primitive.Parameters is FirmamentLoweredEllipsoidParameters ellipsoid
                => EllipsoidPrimitive.Create(ellipsoid.RadiusX, ellipsoid.RadiusY, ellipsoid.RadiusZ, ellipsoid.UpperHalf),
            FirmamentLoweredPrimitiveKind.Polyhedron when primitive.Parameters is FirmamentLoweredPolyhedronParameters regular =>
                ConvexStockPrimitives.CreateRegular(regular.FaceCount, regular.EdgeLength, regular.UniformFilletRadius ?? 0,
                    primitive.StockChamfer?.Corner, primitive.StockChamfer?.Distance ?? 0),
            FirmamentLoweredPrimitiveKind.ConvexHull when primitive.Parameters is FirmamentLoweredConvexHullParameters hull => ExecuteConvexHull(hull),
            FirmamentLoweredPrimitiveKind.Sphere => BrepPrimitives.CreateSphere(((FirmamentLoweredSphereParameters)primitive.Parameters).Radius),
            FirmamentLoweredPrimitiveKind.TriangularPrism => BrepPrimitives.CreateTriangularPrism(
                ((FirmamentLoweredTriangularPrismParameters)primitive.Parameters).BaseWidth,
                ((FirmamentLoweredTriangularPrismParameters)primitive.Parameters).BaseDepth,
                ((FirmamentLoweredTriangularPrismParameters)primitive.Parameters).Height),
            FirmamentLoweredPrimitiveKind.HexagonalPrism => BrepPrimitives.CreateHexagonalPrism(
                ((FirmamentLoweredHexagonalPrismParameters)primitive.Parameters).AcrossFlats,
                ((FirmamentLoweredHexagonalPrismParameters)primitive.Parameters).Height),
            FirmamentLoweredPrimitiveKind.StraightSlot => BrepPrimitives.CreateStraightSlot(
                ((FirmamentLoweredStraightSlotParameters)primitive.Parameters).Length,
                ((FirmamentLoweredStraightSlotParameters)primitive.Parameters).Width,
                ((FirmamentLoweredStraightSlotParameters)primitive.Parameters).Height),
            FirmamentLoweredPrimitiveKind.RoundedCornerBox => StandardLibraryPrimitives.CreateRoundedCornerBox(
                ((FirmamentLoweredRoundedCornerBoxParameters)primitive.Parameters).Width,
                ((FirmamentLoweredRoundedCornerBoxParameters)primitive.Parameters).Depth,
                ((FirmamentLoweredRoundedCornerBoxParameters)primitive.Parameters).Height,
                ((FirmamentLoweredRoundedCornerBoxParameters)primitive.Parameters).CornerRadius),
            FirmamentLoweredPrimitiveKind.SlotCut => StandardLibraryPrimitives.CreateSlotCut(
                ((FirmamentLoweredSlotCutParameters)primitive.Parameters).Length,
                ((FirmamentLoweredSlotCutParameters)primitive.Parameters).Width,
                ((FirmamentLoweredSlotCutParameters)primitive.Parameters).Height,
                ((FirmamentLoweredSlotCutParameters)primitive.Parameters).CornerRadius),
            FirmamentLoweredPrimitiveKind.LibraryPart => FirmamentPartLibraryConnector.ResolvePart(
                ((FirmamentLoweredLibraryPartParameters)primitive.Parameters).PartReference),
            _ => KernelResult<BrepBody>.Failure([new KernelDiagnostic(KernelDiagnosticCode.NotImplemented, KernelDiagnosticSeverity.Error, $"Primitive execution for kind '{primitive.Kind}' is not implemented.")])
        };
    }

    private static KernelResult<BrepBody> ExecuteConvexHull(FirmamentLoweredConvexHullParameters hull)
    {
        var stock = ConvexStockPrimitives.CreateHull(hull.Points);
        return stock.IsSuccess && hull.UniformFilletRadius is { } radius ? UniformRounding.RoundAllEdges(stock.Value, radius) : stock;
    }

    internal static KernelResult<BrepBody> ExecuteCone(FirmamentLoweredConeParameters parameters)
    {
        var coneResult = CreateConeBodyViaProductionRoute(parameters);
        if (!coneResult.IsSuccess)
        {
            return coneResult;
        }

        return KernelResult<BrepBody>.Success(TranslateBody(coneResult.Value, new Vector3D(0d, 0d, -parameters.Height * 0.5d)));
    }

    private static KernelResult<BrepBody> CreateConeBodyViaProductionRoute(FirmamentLoweredConeParameters parameters)
    {
        if (parameters.TopRadius == 0d || parameters.BottomRadius == 0d)
        {
            return CreateConeBodyViaRevolve(parameters.BottomRadius, parameters.TopRadius, parameters.Height);
        }

        if (parameters.TopRadius == parameters.BottomRadius)
        {
            return CreateConeBodyViaRevolve(parameters.BottomRadius, parameters.TopRadius, parameters.Height);
        }

        return CreateFrustumBodyViaRuledTransitionClassification(parameters.BottomRadius, parameters.TopRadius, parameters.Height);
    }

    private static KernelResult<BrepBody> CreateFrustumBodyViaRuledTransitionClassification(double bottomRadius, double topRadius, double height)
    {
        return CreateConeBodyViaRevolve(bottomRadius, topRadius, height);
    }

    private static KernelResult<BrepBody> CreateConeBodyViaRevolve(double bottomRadius, double topRadius, double height)
    {
        var frame = new ExtrudeFrame3D(
            origin: Point3D.Origin,
            normal: Direction3D.Create(new Vector3D(0d, 0d, 1d)),
            uAxis: Direction3D.Create(new Vector3D(1d, 0d, 0d)));
        var axis = new RevolveAxis3D(Point3D.Origin, new Vector3D(0d, 0d, 1d));

        return BrepRevolve.Create(
            [
                new ProfilePoint2D(bottomRadius, 0d),
                new ProfilePoint2D(topRadius, height)
            ],
            frame,
            axis);
    }

    private static KernelResult<BrepBody> ExecuteBoundedDraftOnRecognizedOrthogonalRoot(
        FirmamentLoweredBoolean boolean,
        BrepBody baseBody,
        IReadOnlyDictionary<string, FirmamentSafeSubtractFeatureGraphState> featureGraphStates)
    {
        if (!featureGraphStates.TryGetValue(boolean.PrimaryReferenceFeatureId, out var sourceState)
            || sourceState is not (FirmamentSafeSubtractFeatureGraphState.BoxRoot
                or FirmamentSafeSubtractFeatureGraphState.BoundedOrthogonalAdditiveSafeRoot
                or FirmamentSafeSubtractFeatureGraphState.BoundedOrthogonalAdditiveOutsideSafeRoot))
        {
            return KernelResult<BrepBody>.Failure([
                new KernelDiagnostic(
                    KernelDiagnosticCode.ValidationFailed,
                    KernelDiagnosticSeverity.Error,
                    $"Bounded draft requires a box-root or recognized orthogonal additive root input; '{boolean.PrimaryReferenceFeatureId}' is not eligible.",
                    Source: "firmament.draft-bounded")
            ]);
        }

        if (!BrepBooleanBoxRecognition.TryRecognizeAxisAlignedBox(baseBody, ToleranceContext.Default, out var box, out var reason))
        {
            return KernelResult<BrepBody>.Failure([
                new KernelDiagnostic(
                    KernelDiagnosticCode.ValidationFailed,
                    KernelDiagnosticSeverity.Error,
                    $"Bounded draft requires an axis-aligned box-like source body; failed to recognize source body ({reason}).",
                    Source: "firmament.draft-bounded")
            ]);
        }

        if (!boolean.Tool.RawFields.TryGetValue("pull", out var pullRaw)
            || !string.Equals(UnquoteScalar(pullRaw), "+z", StringComparison.Ordinal))
        {
            return KernelResult<BrepBody>.Failure([
                new KernelDiagnostic(
                    KernelDiagnosticCode.ValidationFailed,
                    KernelDiagnosticSeverity.Error,
                    "Bounded draft supports principal pull direction '+z' only.",
                    Source: "firmament.draft-bounded")
            ]);
        }

        if (!boolean.Tool.RawFields.TryGetValue("angle", out var angleRaw)
            || !FirmamentPrimitiveToolParsing.TryParseScalar(angleRaw, out var angleDegrees))
        {
            return KernelResult<BrepBody>.Failure([
                new KernelDiagnostic(
                    KernelDiagnosticCode.ValidationFailed,
                    KernelDiagnosticSeverity.Error,
                    "Bounded draft execution expected validated 'angle' scalar.",
                    Source: "firmament.draft-bounded")
            ]);
        }

        if (!TryParseDraftFaces(boolean.Tool.RawFields, out var faces, out var faceError))
        {
            return KernelResult<BrepBody>.Failure([
                new KernelDiagnostic(
                    KernelDiagnosticCode.ValidationFailed,
                    KernelDiagnosticSeverity.Error,
                    $"Bounded draft faces are invalid: {faceError}.",
                    Source: "firmament.draft-bounded")
            ]);
        }

        return BrepBoundedDraft.DraftAxisAlignedBoxSideFaces(box, angleDegrees, faces);
    }

    private static KernelResult<BrepBody> ExecuteBoundedChamferOnRecognizedOrthogonalRoot(
        FirmamentLoweredBoolean boolean,
        BrepBody baseBody,
        IReadOnlyDictionary<string, FirmamentSafeSubtractFeatureGraphState> featureGraphStates)
    {
        if (!featureGraphStates.TryGetValue(boolean.PrimaryReferenceFeatureId, out var sourceState))
        {
            return KernelResult<BrepBody>.Failure(
            [
                new KernelDiagnostic(
                    KernelDiagnosticCode.ValidationFailed,
                    KernelDiagnosticSeverity.Error,
                    $"Bounded chamfer requires a resolvable source body state; '{boolean.PrimaryReferenceFeatureId}' is not eligible.",
                    Source: "firmament.chamfer-bounded")
            ]);
        }

        if (!boolean.Tool.RawFields.TryGetValue("distance", out var distanceRaw)
            || !double.TryParse(distanceRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var distance)
            || !double.IsFinite(distance))
        {
            return KernelResult<BrepBody>.Failure(
            [
                new KernelDiagnostic(
                    KernelDiagnosticCode.ValidationFailed,
                    KernelDiagnosticSeverity.Error,
                    "Bounded chamfer execution expected validated 'distance' scalar.",
                    Source: "firmament.chamfer-bounded")
            ]);
        }

        if (!BrepBoundedEdgeFinishingToolParser.TryParseChamferSelection(boolean.Tool.RawFields, out var edge, out var incidentEdgePair, out var corner, out var edgeError))
        {
            return KernelResult<BrepBody>.Failure(
            [
                new KernelDiagnostic(
                    KernelDiagnosticCode.ValidationFailed,
                    KernelDiagnosticSeverity.Error,
                    $"Bounded chamfer edges are invalid: {edgeError}.",
                    Source: "firmament.chamfer-bounded")
            ]);
        }

        if (edge.HasValue)
        {
            if (edge.Value.IsInternalConcaveToken())
            {
                if (sourceState is not (FirmamentSafeSubtractFeatureGraphState.BoundedOrthogonalAdditiveSafeRoot
                    or FirmamentSafeSubtractFeatureGraphState.BoundedOrthogonalAdditiveOutsideSafeRoot
                    or FirmamentSafeSubtractFeatureGraphState.SafeSubtractComposition))
                {
                    return KernelResult<BrepBody>.Failure(
                    [
                        new KernelDiagnostic(
                            KernelDiagnosticCode.ValidationFailed,
                            KernelDiagnosticSeverity.Error,
                            $"Bounded concave chamfer edge mode requires a recognized occupied-cell additive or safe-subtract composition root input; '{boolean.PrimaryReferenceFeatureId}' is not eligible.",
                            Source: "firmament.chamfer-bounded")
                    ]);
                }

                return BrepBoundedChamfer.ChamferTrustedPolyhedralSingleInternalConcaveEdge(baseBody, edge.Value, distance);
            }

            if (sourceState is not (FirmamentSafeSubtractFeatureGraphState.BoxRoot or FirmamentSafeSubtractFeatureGraphState.BoundedOrthogonalAdditiveSafeRoot))
            {
                return KernelResult<BrepBody>.Failure(
                [
                    new KernelDiagnostic(
                        KernelDiagnosticCode.ValidationFailed,
                        KernelDiagnosticSeverity.Error,
                        $"Bounded chamfer edge mode requires a box-root or recognized orthogonal additive root input; '{boolean.PrimaryReferenceFeatureId}' is not eligible.",
                        Source: "firmament.chamfer-bounded")
                ]);
            }

            if (!BrepBooleanBoxRecognition.TryRecognizeAxisAlignedBox(baseBody, ToleranceContext.Default, out var box, out var reason))
            {
                return KernelResult<BrepBody>.Failure(
                [
                    new KernelDiagnostic(
                        KernelDiagnosticCode.ValidationFailed,
                        KernelDiagnosticSeverity.Error,
                        $"Bounded chamfer edge mode requires an axis-aligned box-like source body; failed to recognize source body ({reason}).",
                        Source: "firmament.chamfer-bounded")
                ]);
            }

            return BrepBoundedChamfer.ChamferAxisAlignedBoxVerticalEdge(box, edge.Value, distance);
        }

        if (incidentEdgePair.HasValue)
        {
            return BrepBoundedChamfer.ChamferTrustedPolyhedralIncidentEdgePair(baseBody, incidentEdgePair.Value, distance);
        }

        if (corner.HasValue)
        {
            if (BrepBooleanBoxRecognition.TryRecognizeAxisAlignedBox(baseBody, ToleranceContext.Default, out var box, out _))
            {
                return BrepBoundedChamfer.ChamferAxisAlignedBoxSingleCorner(box, corner.Value, distance);
            }

            return BrepBoundedChamfer.ChamferTrustedPolyhedralSingleCorner(baseBody, corner.Value, distance);
        }

        return KernelResult<BrepBody>.Failure(
        [
            new KernelDiagnostic(
                KernelDiagnosticCode.ValidationFailed,
                KernelDiagnosticSeverity.Error,
                "Bounded chamfer expected either one edge or one corner selection token.",
                Source: "firmament.chamfer-bounded")
        ]);
    }


    private sealed record AirChamferExperimentalSelection(BrepBody Body, IReadOnlyList<string> Diagnostics);

    private static AirChamferExperimentalSelection SelectAirChamferExperimentalRouteOrLegacy(
        FirmamentLoweredBoolean boolean,
        BrepBody sourceBody,
        FirmamentSafeSubtractFeatureGraphState sourceState,
        double distance,
        BrepBody legacyBody,
        FirmamentAirChamferExperimentalOptions options)
    {
        var diagnostics = new List<string>
        {
            "edge-v4-air-chamfer-opt-in-route-started",
            "edge-v4-production-default-unchanged",
            "edge-v4-no-3d-boolean-used"
        };

        if (!options.EnableAirChamferExperimentalRoute)
        {
            diagnostics.Add("edge-v4-air-chamfer-opt-in-disabled");
            diagnostics.Add("edge-v4-legacy-default-route-used");
            return Finish(legacyBody, diagnostics, options);
        }

        diagnostics.Add("edge-v4-air-chamfer-opt-in-enabled");

        var rejection = GetAirChamferExperimentalSupportedCaseRejection(boolean, sourceState, distance, options);
        if (rejection is not null)
        {
            diagnostics.Add($"edge-v4-supported-case-rejected:{rejection}");
            diagnostics.Add("edge-v4-legacy-fallback-used");
            return Finish(legacyBody, diagnostics, options);
        }

        diagnostics.Add("edge-v4-supported-case-accepted");

        if (options.CandidateProvider is null)
        {
            diagnostics.Add("edge-v4-air-chamfer-candidate-rejected:missing-candidate-provider");
            diagnostics.Add("edge-v4-air-chamfer-candidate-failed-fallback");
            diagnostics.Add("edge-v4-legacy-fallback-used");
            return Finish(legacyBody, diagnostics, options);
        }

        FirmamentAirChamferExperimentalCandidateReport candidate;
        try
        {
            candidate = options.CandidateProvider(new FirmamentAirChamferExperimentalCandidateRequest(
                options.CaseName,
                sourceBody,
                distance,
                options.FaceFamily,
                options.IsEdgeChain,
                options.IsCornerChain,
                options.LegacyDependency,
                options.IncludeStepSmoke));
        }
        catch (Exception ex)
        {
            diagnostics.Add($"edge-v4-air-chamfer-candidate-rejected:provider-threw-{ex.GetType().Name}");
            diagnostics.Add("edge-v4-air-chamfer-candidate-failed-fallback");
            diagnostics.Add("edge-v4-legacy-fallback-used");
            return Finish(legacyBody, diagnostics, options);
        }

        diagnostics.Add("edge-v4-air-chamfer-shadow-route-invoked");
        diagnostics.AddRange(candidate.Diagnostics);

        var candidateRejection = GetAirChamferExperimentalCandidateRejection(candidate);
        if (candidateRejection is not null)
        {
            diagnostics.Add($"edge-v4-air-chamfer-candidate-rejected:{candidateRejection}");
            diagnostics.Add("edge-v4-air-chamfer-candidate-failed-fallback");
            diagnostics.Add("edge-v4-legacy-fallback-used");
            return Finish(legacyBody, diagnostics, options);
        }

        diagnostics.Add("edge-v4-air-chamfer-candidate-selected");
        return Finish(candidate.CandidateBody!, diagnostics, options);
    }

    private static string? GetAirChamferExperimentalSupportedCaseRejection(
        FirmamentLoweredBoolean boolean,
        FirmamentSafeSubtractFeatureGraphState sourceState,
        double distance,
        FirmamentAirChamferExperimentalOptions options)
    {
        if (boolean.FeatureId != "edge_x13_legacy_edge_break" || boolean.PrimaryReferenceFeatureId != "base")
            return "unsupported-fixture";

        if (sourceState != FirmamentSafeSubtractFeatureGraphState.BoxRoot)
            return "unsupported-source-state";

        if (!double.IsFinite(distance) || distance <= 0d)
            return "invalid-distance";

        if (options.FaceFamily != FirmamentAirChamferExperimentalFaceFamily.Planar)
            return "unsupported-face-family";

        if (options.IsEdgeChain)
            return "edge-chain";

        if (options.IsCornerChain)
            return "corner-chain";

        if (options.LegacyDependency)
            return "legacy-dependent-topology";

        if (!BrepBoundedEdgeFinishingToolParser.TryParseChamferSelection(boolean.Tool.RawFields, out var edge, out var incidentEdgePair, out var corner, out _))
            return "invalid-selection";

        if (edge != BrepBoundedChamferEdge.XMaxYMax || incidentEdgePair.HasValue || corner.HasValue)
            return "unsupported-selection";

        return null;
    }

    private static string? GetAirChamferExperimentalCandidateRejection(FirmamentAirChamferExperimentalCandidateReport candidate)
    {
        if (!candidate.CandidateProduced || candidate.CandidateBody is null)
            return candidate.Status.ToString().ToLowerInvariant();

        if (candidate.Status != FirmamentAirChamferExperimentalCandidateStatus.Succeeded)
            return candidate.Status.ToString().ToLowerInvariant();

        if (!candidate.NoThreeDimensionalBooleanUsed)
            return "3d-boolean-used";

        if (!candidate.TopologyContractSatisfied)
            return "topology-contract";

        if (!candidate.StepSmokeSucceeded)
            return "step-smoke";

        if (!candidate.RecognitionContractSatisfied)
            return "recognition-contract";

        return null;
    }

    private static AirChamferExperimentalSelection Finish(BrepBody body, IEnumerable<string> diagnostics, FirmamentAirChamferExperimentalOptions options)
    {
        var finalDiagnostics = diagnostics.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray();
        options.DiagnosticSink?.Invoke(finalDiagnostics);
        return new(body, finalDiagnostics);
    }

    private static bool TryReadFiniteChamferDistance(FirmamentLoweredBoolean boolean, out double distance)
    {
        distance = 0d;
        return boolean.Tool.RawFields.TryGetValue("distance", out var distanceRaw)
            && double.TryParse(distanceRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out distance)
            && double.IsFinite(distance);
    }

    private static bool TryParseDraftFaces(
        IReadOnlyDictionary<string, string> fields,
        out BrepBoundedDraftFaces faces,
        out string error)
    {
        faces = BrepBoundedDraftFaces.None;
        error = string.Empty;

        if (!fields.TryGetValue("faces", out var facesRaw))
        {
            error = "missing 'faces' field";
            return false;
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(facesRaw);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
            {
                error = "expected array";
                return false;
            }

            foreach (var element in doc.RootElement.EnumerateArray())
            {
                if (element.ValueKind != System.Text.Json.JsonValueKind.String)
                {
                    error = "all face entries must be strings";
                    return false;
                }

                var token = element.GetString();
                faces |= token switch
                {
                    "x_min" => BrepBoundedDraftFaces.XMin,
                    "x_max" => BrepBoundedDraftFaces.XMax,
                    "y_min" => BrepBoundedDraftFaces.YMin,
                    "y_max" => BrepBoundedDraftFaces.YMax,
                    _ => BrepBoundedDraftFaces.None
                };
            }
        }
        catch (System.Text.Json.JsonException)
        {
            var trimmed = facesRaw.Trim();
            if (!trimmed.StartsWith("[", StringComparison.Ordinal) || !trimmed.EndsWith("]", StringComparison.Ordinal))
            {
                error = "faces must be valid array syntax";
                return false;
            }

            foreach (var token in trimmed[1..^1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var parsedToken = token.Trim().Trim('"');
                faces |= parsedToken switch
                {
                    "x_min" => BrepBoundedDraftFaces.XMin,
                    "x_max" => BrepBoundedDraftFaces.XMax,
                    "y_min" => BrepBoundedDraftFaces.YMin,
                    "y_max" => BrepBoundedDraftFaces.YMax,
                    _ => BrepBoundedDraftFaces.None
                };
            }
        }

        if (faces == BrepBoundedDraftFaces.None)
        {
            error = "no supported side faces were selected";
            return false;
        }

        return true;
    }

    private static string UnquoteScalar(string raw)
    {
        var trimmed = raw.Trim();
        return trimmed.Length >= 2 && trimmed.StartsWith('"') && trimmed.EndsWith('"')
            ? trimmed[1..^1]
            : trimmed;
    }

    private static BrepBody TranslateBody(BrepBody body, Vector3D translation)
        => FirmamentPrimitiveExecutionTranslation.TranslateBody(body, translation);
}

internal sealed record FirmamentExecutedPrimitiveBodies(BrepBody Published, BrepBody LegacyForBoolean, Vector3D PlacementTranslation,
    BrepExtrudeConstructionTopology? BoxConstructionTopology = null);

internal static class FirmamentPrimitiveToolParsing
{
    public static FirmamentLoweredBoxParameters ParseBox(string sizeRaw)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(sizeRaw);
        var elements = doc.RootElement.EnumerateArray().ToArray();
        return new FirmamentLoweredBoxParameters(ParseScalar(elements[0].ToString()), ParseScalar(elements[1].ToString()), ParseScalar(elements[2].ToString()));
    }

    public static double ParseScalar(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("\"", StringComparison.Ordinal) && trimmed.EndsWith("\"", StringComparison.Ordinal) && trimmed.Length >= 2)
        {
            trimmed = trimmed[1..^1];
        }

        return double.Parse(trimmed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
    }

    public static bool TryParseScalar(string raw, out double value)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("\"", StringComparison.Ordinal) && trimmed.EndsWith("\"", StringComparison.Ordinal) && trimmed.Length >= 2)
        {
            trimmed = trimmed[1..^1];
        }

        return double.TryParse(trimmed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
    }
}
