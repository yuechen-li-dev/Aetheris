import { MeasurementTool, bindMeasurementPicking, measurementLines } from '@aetheris/three-telos';
import { modelViewScene, mountModelViews, type ModelView } from '@aetheris/three-telos';
import { lazy, Suspense, useEffect, useMemo, useRef, useState } from "react";
import { TelosHost, clearColor } from "@aetheris/three-telos";
import type { AetherisViewportProps } from "./viewportProps";
import { PmiAnnotationLayer } from "./PmiAnnotationLayer";
import { DEFAULT_PMI_VISIBILITY } from "./pmiPresentation";
const LegacyAetherisViewport = lazy(() =>
  import("./LegacyAetherisViewport").then((module) => ({
    default: module.LegacyAetherisViewport,
  })),
);
import { cadmataTelosScene } from "./cadmataTelos";
import { inspectSurfaces, inspectionFaceKey, type SurfaceInspectionFace, type SurfaceInspectionMode } from "./surfaceInspection";
import { telosPresentation } from "./telosPresentation";
import { ATELIER_VIEWPORT_THEME } from "./viewportTheme";
import { reportDesktopDiagnostic } from "../desktopDiagnostics";
export type { AetherisViewportProps } from "./viewportProps";

/** One graphics authority; legacy rendering is loaded only for unsupported browsers. */
export function AetherisViewport(props: AetherisViewportProps) {
  const controls = useRef<HTMLDivElement>(null);
  const [view, setView] = useState<ModelView | null>(null);
  const source = props.assemblyPacket ?? props.displayScene;
  const assembly = (props.assemblyPacket?.display?.occurrences.filter(o => o.definitionId).length ??
    props.assemblyPacket?.occurrences.filter(o => o.definitionStableId).length ?? 0) > 1;
  const available = !!props.assemblyPacket || !!props.displayScene?.renderables.length;
  useEffect(() => {
    setView(null);
    if (available && controls.current) return mountModelViews(controls.current, assembly, setView, props.assemblyPacket?.display?.removalPlan);
  }, [available, source, assembly]);
  const panel = useRef<HTMLDivElement>(null);
  const latest = useRef(props);
  const [tool, setTool] = useState<MeasurementTool>();
  const [tick, setTick] = useState(0);
  useEffect(() => {
    latest.current = props;
  }, [props]);
  useEffect(() => {
    if (!panel.current) return;
    const measurementTool = new MeasurementTool(panel.current, request => {
      const query = latest.current.measurementQuery;
      if (!query) throw new Error('No measurement geometry is available.');
      return query(request);
    }, () => setTick(n => n + 1));
    setTool(measurementTool);
    return () => measurementTool.dispose();
  }, []);
  useEffect(() => {
    tool?.setContext(props.measurementQuery, view ? 'Reset view to measure the original geometry.' :
      props.measurementDisabledReason || (!props.measurementQuery ? 'Load a BRep model to measure.' : ''));
  }, [tool, props.measurementQuery, props.measurementDisabledReason, props.displayScene, props.assemblyPacket, view]);
  return <div tabIndex={0} style={{width:'100%',height:'100%',position:'relative'}} aria-label="Model measurement workspace">
    <ViewportRenderer {...props} modelView={view} showPmi={!view && props.showPmi} measurementTool={view ? undefined : tool} measurementTick={tick} />
    <div ref={panel} hidden={!!view} />
    {available && <div ref={controls} data-view={view?.mode} className="model-view-controls" />}
  </div>;
}
function ViewportRenderer(props: AetherisViewportProps) {
  const [generation, setGeneration] = useState(0);
  const [admission, setAdmission] = useState<{ checked: boolean; legacyReason: string | null }>({ checked: false, legacyReason: null });
  useEffect(() => {
    let active = true;
    async function admit() {
      let legacyReason: string | null = "WebGPU unavailable";
      if (typeof navigator !== "undefined" && navigator.gpu) {
        try { legacyReason = await navigator.gpu.requestAdapter() ? null : "No WebGPU adapter available"; }
        catch { legacyReason = "WebGPU adapter unavailable"; }
      }
      if (active) setAdmission({ checked: true, legacyReason });
    }
    void admit();
    return () => { active = false; };
  }, []);
  if (!admission.checked) return <div role="status">Checking graphics support…</div>;
  const legacyReason = admission.legacyReason;
  if (legacyReason)
    return (
      <div
        style={{ width: "100%", height: "100%", position: "relative" }}
        data-display-host="transitional-webgl"
        data-display-reason={legacyReason}
      >
        <Suspense fallback={<small>Loading browser fallback…</small>}>
          <LegacyAetherisViewport {...props} />
        </Suspense>
        <small
          style={{
            position: "absolute",
            bottom: 4,
            left: 8,
            pointerEvents: "none",
          }}
        >
          Transitional WebGL: {legacyReason}
        </small>
      </div>
    );
  return (
    <TelosViewport
      key={generation}
      {...props}
      onRetry={() => setGeneration((value) => value + 1)}
    />
  );
}

function TelosViewport(props: AetherisViewportProps & { onRetry(): void }) {
  const canvas = useRef<HTMLCanvasElement>(null),
    container = useRef<HTMLDivElement>(null),
    host = useRef<TelosHost | null>(null);
  const latest = useRef(props);
  const [diagnostic, setDiagnostic] = useState<string | null>(null);
  const [labelHost, setLabelHost] = useState<TelosHost | null>(null);
  const [inspectionMode, setInspectionMode] = useState<SurfaceInspectionMode>("normal");
  const [isolatedFaceKey, setIsolatedFaceKey] = useState("");
  const [inspectionModel, setInspectionModel] = useState({
    assemblyPacket: props.assemblyPacket, displayScene: props.displayScene,
  });
  // Reset patch selection before committing a different model; keep the GPU host.
  if (inspectionModel.assemblyPacket !== props.assemblyPacket || inspectionModel.displayScene !== props.displayScene) {
    setInspectionModel({ assemblyPacket: props.assemblyPacket, displayScene: props.displayScene });
    setIsolatedFaceKey("");
  }
  const inspectionFaces = useMemo(() => {
    const scene = cadmataTelosScene(props);
    const faces = new Map<string, SurfaceInspectionFace>();
    for (const item of [...scene.meshes, ...scene.fields]) {
      if (item.identity.faceId === undefined || ("overlay" in item && item.overlay)) continue;
      const { occurrenceId, faceId } = item.identity;
      const occurrence = props.assemblyPacket?.occurrences.find(o => o.stableId === occurrenceId);
      const source = props.assemblyPacket?.definitions.find(d => d.stableId === occurrence?.definitionStableId)
        ?.faceSources?.find(f => f.faceId === faceId)
        ?? props.displayScene?.renderables.find(f => f.faceId === faceId)?.source;
      const key = inspectionFaceKey(occurrenceId, faceId);
      faces.set(key, { key, occurrenceId, faceId, sourceStepEntityId: source?.sourceStepEntityId,
        surfaceKind: source?.surfaceKind, edgeIds: source?.edgeIds });
    }
    return [...faces.values()];
  }, [props]);
  const isolatedFace = inspectionFaces.find(f => f.key === isolatedFaceKey);
  const inspection = useRef({ mode: inspectionMode, face: isolatedFace });
  const lastModel = useRef<unknown>(undefined);
  const lastSpread = useRef<string | number | undefined>(undefined);
  const apply = () => {
    const current = host.current;
    if (!current) return;
    const value = latest.current,
      theme = value.theme ?? ATELIER_VIEWPORT_THEME;
    current.setAA(value.aaMode ?? "SpatialOnly", value.aaDebug ?? "color");
    current.setPresentation(telosPresentation(theme));
    const scene = value.modelView ? modelViewScene(cadmataTelosScene(value), value.modelView) :
      inspectSurfaces(cadmataTelosScene(value), inspection.current.mode, inspection.current.face);
    current.setScene({...scene, lines:[...scene.lines, ...measurementLines(value.measurementTool?.result ?? null)]});
    canvas.current?.setAttribute("data-concept-wires", String(current.scene.lines.filter(line => line.id.startsWith("concept:") && !line.id.endsWith(":halo")).length));
    current.background = clearColor(theme.sceneBackground);
    current.grid = value.showGrid !== false && theme.gridStyle.enabled;
    const model = value.assemblyPacket ?? value.displayScene;
    const spread = value.modelView?.mode === "explode" ? value.modelView.axis :
      value.modelView?.mode === "tool" ? value.modelView.check.part :
        value.modelView?.mode === "sequence" ? "sequence" : undefined;
    if (lastModel.current !== model || lastSpread.current !== spread) {
      lastSpread.current = spread;
      lastModel.current = model;
      current.fit();
    }
    canvas.current?.setAttribute("data-surface-inspection", JSON.stringify({ mode: inspection.current.mode,
      isolatedFace: inspection.current.face ?? null,
      camera: { position: current.camera.position.toArray(), target: current.camera.target.toArray(), span: current.camera.span },
      visibleMeshes: current.scene.meshes.filter(m => !m.overlay && m.visible !== false).length,
      visibleEdges: current.scene.lines.filter(l => l.identity.edgeId !== undefined && l.visible !== false).length }));
    current.invalidate();
  };
  useEffect(() => {
    let disposed = false;
    const initialization = new AbortController();
    const element = canvas.current;
    if (!element) return;
    const click = (event: MouseEvent) => {
      const current = host.current;
      if (!current || latest.current.modelView) return;
      const rect = element.getBoundingClientRect(),
        pixel: [number, number] = [
          event.clientX - rect.left,
          event.clientY - rect.top,
        ];
      const hit = current.picker.pick(pixel);
      element.setAttribute("data-surface-inspection-pick", JSON.stringify(hit ?? null));
      if (inspection.current.mode !== "normal" && hit?.faceId !== undefined)
        setIsolatedFaceKey(inspectionFaceKey(hit.occurrenceId, hit.faceId));
      if (hit?.overlayId) {
        latest.current.onCadmataSelect?.(hit.overlayId);
        return;
      }
      const ray = current.camera.worldRay(pixel),
        value = latest.current;
      value.onPickRay?.(
        { x: ray.origin.x, y: ray.origin.y, z: ray.origin.z },
        { x: ray.direction.x, y: ray.direction.y, z: ray.direction.z },
      );
      if (value.assemblyPacket && hit)
        value.onAssemblyOccurrenceSelect?.(hit.occurrenceId);
    };
    const unbindMeasurement = bindMeasurementPicking(element, () => latest.current.measurementTool, (x,y) => {
      const current = host.current; if (!current) return null;
      const ray = current.camera.worldRay([x,y]), hit = current.picker.pick([x,y], 'face');
      if (!hit || hit.overlayId) return null;
      const face = hit.faceId == null ? null : Number(String(hit.faceId).split(':').pop());
      return { occurrenceId: latest.current.assemblyPacket ? hit.occurrenceId : null, faceId: Number.isInteger(face) ? face : null, rayOrigin: ray.origin.toArray(), rayDirection: ray.direction.toArray() };
    });
    element.addEventListener("click", click);
    const hover = (event: PointerEvent) => {
      const current = host.current;
      if (!current || event.buttons) return;
      const rect = element.getBoundingClientRect();
      const hit =
        event.type === "pointerleave"
          ? null
          : current.picker.pick([
              event.clientX - rect.left,
              event.clientY - rect.top,
            ]);
      let changed = false;
      for (const mesh of current.scene.meshes) {
        const hovered =
          !!hit &&
          !mesh.overlay &&
          mesh.identity.occurrenceId === hit.occurrenceId &&
          (hit.faceId === undefined || mesh.identity.faceId === hit.faceId);
        changed ||= mesh.hovered !== hovered;
        mesh.hovered = hovered;
      }
      if (changed) current.invalidate();
    };
    element.addEventListener("pointermove", hover);
    element.addEventListener("pointerleave", hover);
    void TelosHost.create(element, setDiagnostic, initialization.signal)
      .then((current) => {
        if (disposed) {
          current.dispose();
          return;
        }
        host.current = current;
        reportDesktopDiagnostic("renderer", { host: "three-telos", aa: latest.current.aaMode ?? "SpatialOnly" });
        setLabelHost(current);
        current.camera.mode = "orthographic";
        current.camera.up.set(0, 0, 1);
        current.camera.position.set(1, -1, .8);
        current.gridPlane = "xy";
        current.attach(container.current!);
        apply();
        latest.current.onHostReady?.(current);
      })
      .catch((error) => {
        reportDesktopDiagnostic("renderer-failure", String(error));
        if (!disposed) setDiagnostic(String(error));
      });
    return () => {
      unbindMeasurement();
      disposed = true;
      initialization.abort();
      element.removeEventListener("click", click);
      element.removeEventListener("pointermove", hover);
      element.removeEventListener("pointerleave", hover);
      host.current?.dispose();
      host.current = null;
    };
  }, []);
  useEffect(() => {
    latest.current = props;
    inspection.current = { mode: inspectionMode, face: isolatedFace };
    apply();
  }, [props, inspectionMode, isolatedFaceKey, isolatedFace]);
  return (
    <div
      ref={container}
      style={{ width: "100%", height: "100%", position: "relative" }}
      data-display-host="three-telos"
      aria-busy={!labelHost || !!props.busyMessage}
      className="telos-viewport"
    >
      <canvas
        ref={canvas}
        aria-label="Engineering WebGPU viewport"
        style={{ display: "block", width: "100%", height: "100%" }}
      />
      <select className="viewport-standard-view" aria-label="Standard view" defaultValue=""
        onChange={event => {
          const views: Record<string, [number[], number[]]> = {
            iso: [[1, -1, .8], [0, 0, 1]], top: [[0, 0, 1], [0, 1, 0]], bottom: [[0, 0, -1], [0, -1, 0]],
            front: [[0, -1, 0], [0, 0, 1]], back: [[0, 1, 0], [0, 0, 1]], left: [[-1, 0, 0], [0, 0, 1]], right: [[1, 0, 0], [0, 0, 1]],
          };
          const view = views[event.target.value];
          if (view && host.current) { host.current.camera.orient(...view); host.current.invalidate(); }
          event.target.value = "";
        }}>
        <option value="" disabled>Standard view</option><option value="iso">Isometric</option><option value="top">Top</option><option value="bottom">Bottom</option>
        <option value="front">Front</option><option value="back">Back</option><option value="left">Left</option><option value="right">Right</option>
      </select>
      {!props.modelView && inspectionFaces.length > 0 && (
        <details style={{ position: "absolute", left: 12, bottom: 12, zIndex: 3,
          background: (props.theme ?? ATELIER_VIEWPORT_THEME).annotation.background,
          color: (props.theme ?? ATELIER_VIEWPORT_THEME).annotation.text, padding: 8, maxWidth: 420 }}>
          <summary>Surface / trim inspection</summary>
          <label>View <select aria-label="Surface inspection view" value={inspectionMode}
            onChange={event => setInspectionMode(event.target.value as SurfaceInspectionMode)}>
            <option value="normal">Normal</option><option value="surfaces">Surfaces only</option>
            <option value="wire">BRep wire only</option><option value="overlay">Translucent + BRep wire</option>
            <option value="patches">Face colors + BRep wire</option>
          </select></label>
          <div><label>Patch <select aria-label="Isolated display face" value={isolatedFaceKey}
            style={{ maxWidth: 300 }} onChange={event => setIsolatedFaceKey(event.target.value)}>
            <option value="">All faces</option>
            {inspectionFaces.map(face => <option key={face.key} value={face.key}>
                Face {face.faceId}{face.sourceStepEntityId ? ` / STEP #${face.sourceStepEntityId}` : ""}
                {face.surfaceKind ? ` / ${face.surfaceKind}` : ""} / {face.occurrenceId}
            </option>)}
          </select></label></div>
            {isolatedFace && <div>Face {isolatedFace.faceId} · STEP #{isolatedFace.sourceStepEntityId ?? "unknown"}
              {` · ${isolatedFace.surfaceKind ?? "unknown support"} · ${isolatedFace.edgeIds?.length ?? 0} boundary edges`}</div>}
          <small>{cadmataTelosScene(props).fields.length ? "Mesh / SDF display" : "BRep mesh display; no SDF field"}.
            {inspectionMode === "overlay" || inspectionMode === "wire" ? " Red BRep edges show through surfaces." : " Red lines are BRep edges."}
            {inspectionMode !== "normal" ? " Click a surface to isolate its patch." : ""}</small>
        </details>
      )}
      {!!props.assemblyPacket?.display?.cameras?.length && (
        <select
          aria-label="Scene camera"
          style={{ position: "absolute", left: 12, top: 12, zIndex: 2 }}
          defaultValue=""
          onChange={(event) => {
            const camera = props.assemblyPacket?.display?.cameras?.find(
              (c) => c.name === event.target.value,
            );
            if (camera && host.current) {
              host.current.camera.applyDisplayCamera(camera);
              host.current.invalidate();
            } else if (!event.target.value && host.current) {
              host.current.fit();
              host.current.invalidate();
            }
          }}
        >
          <option value="">Fit view</option>
          {props.assemblyPacket.display.cameras.map((c) => (
            <option key={c.name}>{c.name}</option>
          ))}
        </select>
      )}
      {!diagnostic && (!labelHost || props.busyMessage) && (
        <div className="telos-status" role="status">
          {props.busyMessage ?? "Preparing viewport…"}
        </div>
      )}
      {labelHost &&
        !props.busyMessage &&
        !props.displayScene?.renderables.length &&
        !props.assemblyPacket && (
          <div
            className="telos-empty"
            style={{
              color: (props.theme ?? ATELIER_VIEWPORT_THEME).annotation.text,
            }}
          >
            <strong>Open a model to begin</strong>
            <span>
              Import a STEP file or choose a model from the Product Gallery.
            </span>
            <small>Drag to orbit · Shift-drag to pan · Scroll to zoom</small>
          </div>
        )}
      {(diagnostic || props.errorMessage) && (
        <div className="telos-status telos-error" role="alert">
          {diagnostic
            ? "The viewport could not render. Your model is retained."
            : props.errorMessage}
          {diagnostic && (
            <>
              <details>
                <summary>Details</summary>
                {diagnostic}
              </details>
              <button onClick={props.onRetry}>Restart viewport</button>
            </>
          )}
        </div>
      )}
      <PmiAnnotationLayer
        host={labelHost}
        artifact={props.cadmataArtifact ?? null}
        visible={props.showPmi !== false}
        visibility={props.pmiVisibility ?? DEFAULT_PMI_VISIBILITY}
        selectedIds={props.selectedCadmataIds ?? EMPTY_SELECTION}
        onSelect={props.onCadmataSelect ?? NO_SELECT}
        theme={props.theme ?? ATELIER_VIEWPORT_THEME}
        showAxisGuide={props.showAxisGuide !== false}
      />
    </div>
  );
}
const EMPTY_SELECTION = new Set<string>();
const NO_SELECT = () => {};
