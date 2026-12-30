import { recordVisibility } from "./visibility.js";
import { Matrix4, Vector3, Box3 } from "three";
import { fieldRect } from "./fieldRect.js";
import { TelosCamera } from "./camera.js";
import { TelosDevice, TelosFrame } from "./device.js";
import { TelosPick } from "./pick.js";
import { attachNavigation } from "./navigation.js";
import {
  TelosTemporal,
  type TelosAAMode,
  type TelosAADebug,
} from "./temporal.js";
import { dispatchPrism, prismPipeline } from "./prism.js";
import { shadowPipeline, telosPipeline } from "./pipelines.js";
import { FrameBinding, frameBlock, telosLayouts } from "./frameState.js";
import { SurfaceBatches, geometryBounds, type GeometryBuffers, type SurfaceDraw } from "./surfaces.js";
import { StrokeBatch, type StrokeEntry } from "./strokes.js";
import { TelosShadows } from "./shadows.js";
import { TelosPasses, type TelosPass, type TelosPassContext, type TelosPassHandle, type TelosPassStage } from "./passes.js";
import { presentationUniform, type TelosPresentation } from "./presentation.js";
import type {
  TelosScene,
  TelosMesh,
  TelosLine,
  TelosField,
  TelosGeometry,
  TelosMaterial,
  NumericArray,
} from "./contracts.js";

type Draw<T> = {
  item: T;
  uniform: GPUBuffer;
  binding: GPUBindGroup;
  pipeline: GPURenderPipeline;
  vertices?: GPUBuffer;
  parameters?: GPUTexture;
  count: number;
};
function supportedField({ artifact, parameters }: TelosField) {
  const [material, values, sampler] = artifact.bindings;
  if (material?.group !== 0 || material.binding !== 0 || material.kind !== "uniform" ||
      !artifact.capabilities.some(c => c === "telos-field-rays/1" || c === "telos-field-rays/2"))
    return false;

  if (parameters == null)
    return artifact.bindings.length === 1 && material.byteSize === 32;
  if (!Array.isArray(parameters) || parameters.length === 0 || parameters.length > 512 ||
      parameters.length % 4 !== 0 || !parameters.every(v => Number.isFinite(Math.fround(v))))
    return false;

  const bytes = parameters.length * 4;
  if (artifact.bindings.length === 1) return material.byteSize === 32 + bytes;
  return artifact.bindings.length === 3 && material.byteSize === 32 &&
    values.group === 0 && values.binding === 1 && values.kind === "rgba32float" &&
    sampler.group === 0 && sampler.binding === 2 && sampler.kind === "non-filtering" &&
    sampler.byteSize === 0 && values.byteSize === bytes;
}

const emptyScene = (): TelosScene => ({ meshes: [], lines: [], fields: [] });
const matrix = (values?: NumericArray) =>
  values ? new Matrix4().fromArray(values) : new Matrix4();
const surfaceColor = (
  material: TelosMaterial,
  selected?: boolean,
  hovered?: boolean,
) => {
  const strength = selected ? 0.38 : hovered ? 0.16 : 0;
  const accent = [0.8, 0.55, 0.12];
  return [
    ...material.baseColor
      .slice(0, 3)
      .map((value, axis) => value * (1 - strength) + accent[axis] * strength),
    material.opacity,
  ];
};

export class TelosHost {
  readonly camera = new TelosCamera();
  readonly picker = new TelosPick(this.camera);
  readonly frame: TelosFrame;
  scene = emptyScene();
  background: GPUColor = [0.08, 0.1, 0.09, 1];
  grid = false;
  presentation?: TelosPresentation;
  /** Named passes drawn into this viewport. See passes.ts for what each may do. */
  readonly passes: TelosPasses;
  addPass(pass: TelosPass): TelosPassHandle {
    return this.passes.add(pass);
  }
  private readonly frames: Record<"surface" | "overlay" | "light", FrameBinding>;
  private readonly shadows: TelosShadows;
  private readonly surfaces: SurfaceBatches;
  private readonly highlights: SurfaceBatches;
  private readonly accents: StrokeBatch;
  private highlightMeshes: readonly TelosMesh[] = [];
  private highlightLines: readonly TelosLine[] = [];
  private readonly topology: StrokeBatch;
  private readonly annotations: StrokeBatch;
  private readonly leaders: StrokeBatch;
  private readonly gridStrokes: StrokeBatch;
  private shadowStale = true;
  private displayStale = true;
  private lastFrame = 0;
  private presentationKey = "";
  private backdropDraw?: Draw<null>;
  /** Presentation updates retain geometry, logical camera and source picking. */
  setPresentation(value: TelosPresentation) {
    const key = JSON.stringify(value);
    if (key === this.presentationKey) return;
    this.presentationKey = key;
    this.presentation = value;
    this.fieldView = [];
    this.gridKey = "";
    this.shadowStale = true;
    // Selection accents live in the retained records.
    this.surfaces.set(this.surfaces.draws, this.surfaceTint);
    this.setLines(this.scene.lines);
    this.setHighlights(this.highlightMeshes, this.highlightLines);
    this.strokeLeaders();
    this.temporal?.reset("presentation");
    this.invalidate();
  }
  temporal?: TelosTemporal;
  aaMode: TelosAAMode = "SpatialOnly";
  aaDebug: TelosAADebug = "color";
  setAA(mode: TelosAAMode, debug: TelosAADebug = "color") {
    if ((mode === "TAA" || mode === "TAAUtility") && !this.temporal) {
      this.owner.diagnostic("telos-temporal-unavailable: retaining spatial AA");
      mode = "SpatialOnly";
    }
    if (mode !== this.aaMode) this.temporal?.reset("mode");
    this.aaMode = mode;
    this.aaDebug = debug;
    const samples = mode === "SpatialOnly" ? 4 : 1;
    if (this.owner.sampleCount !== samples) {
      this.owner.sampleCount = samples;
      this.frame.resize(this.camera.width, this.camera.height, this.frame.dpr);
      this.gridKey = "";
      this.setScene(this.scene);
      this.setDynamicLines(this.leaderItems);
      this.passes.resample();
    }
    this.invalidate();
  }
  private get temporalActive() {
    return (
      this.temporal && (this.aaMode === "TAA" || this.aaMode === "TAAUtility")
    );
  }
  private get renderProjection() {
    return this.temporalActive
      ? this.temporal!.renderProjection
      : this.camera.viewProjection;
  }
  gridPlane: "xy" | "xz" = "xz";
  readonly geometry = new Map<string, GeometryBuffers>();
  private fields: Draw<TelosField>[] = [];
  private fieldView: number[] = [];
  private fieldRects = new WeakMap<Draw<TelosField>, ReturnType<typeof fieldRect>>();
  private leaderItems: readonly TelosLine[] = [];
  private pendingVisibility?: {
    bounds: Float32Array<ArrayBuffer>;
    resolve: (visible?: boolean[]) => void;
  };
  /** Test [minX,minY,maxX,maxY,nearestZ] NDC proxies against opaque depth.
   * Call from beforeFrame. An unavailable result means load conservatively. */
  queryVisibility(bounds: Float32Array<ArrayBuffer>): Promise<boolean[] | undefined> {
    if (this.disposed || this.pendingVisibility || this.temporalActive || !bounds.length ||
        bounds.length % 5 || bounds.length > 4096 * 5) return Promise.resolve(undefined);
    return new Promise(resolve => {
      this.pendingVisibility = { bounds, resolve };
      this.invalidate();
    });
  }
  private frameListeners = new Set<() => void>();
  /** Called with current camera matrices before drawing. No separate projection loop. */
  beforeFrame(listener: () => void) {
    this.frameListeners.add(listener);
    this.invalidate();
    return () => {
      this.frameListeners.delete(listener);
    };
  }
  /** World-space lines that change often: projected leaders and interactive previews. They share one draw per depth mode. */
  setDynamicLines(items: readonly TelosLine[]) {
    const started = performance.now(), used = new Set<string>();
    for (const item of items) {
      if (used.has(item.id))
        throw new Error("telos-dynamic-line-identity-collision: " + item.id);
      used.add(item.id);
      if (!Number.isInteger(Math.max(0, item.points.length / 3 - 1)))
        throw new Error("telos-line-points-invalid");
    }
    this.leaderItems = items;
    this.strokeLeaders();
    this.picker.dynamicLines = items;
    this.metrics.dynamicLineUpdateMs = performance.now() - started;
  }
  private get selectionColor() { return this.presentation?.lighting.selection ?? [1, 0.75, 0.2]; }
  private strokes(items: readonly TelosLine[], kind: "line" | "overlay-line"): StrokeEntry[] {
    return items.map((item) => {
      if (item.segments && item.points.length % 6) throw new Error("telos-incomplete-segment");
      return { item, segments: item.segments ? item.points : undefined,
        pipeline: telosPipeline(this.owner, kind, undefined, item.depthMode) };
    });
  }
  private strokeLeaders() {
    // Callers may edit points in place between frames, so segments are always rewritten.
    this.leaders.set(this.strokes(this.leaderItems, "overlay-line"), this.selectionColor, true);
  }
  private setLines(lines: readonly TelosLine[]) {
    const drawn = lines.filter((line) => line.points.length >= 6);
    this.topology.set(this.strokes(drawn.filter((line) => !line.overlay), "line"), this.selectionColor);
    this.annotations.set(this.strokes(drawn.filter((line) => line.overlay), "overlay-line"), this.selectionColor);
    this.displayStale = true;
  }
  private gridKey = "";
  private raf = 0;
  private disposed = false;
  private detach?: () => void;
  private observer?: ResizeObserver;
  private detachDpr?: () => void;
  private prism?: GPUComputePipeline;
  prismFallback?: string;
  metrics = {
    residentDefinitions: 0,
    prismDispatches: 0,
    prismUploadBytes: 0,
    meshUploadMs: 0,
    lineUploadMs: 0,
    fieldPipelineMs: 0,
    fieldDraws: 0,
    frameMs: 0,
    frames: 0,
    /** Draw calls for surfaces, fields and lines, and how many occurrences they carried or skipped. */
    draws: 0,
    instances: 0,
    culled: 0,
    overlayUpdateMs: 0,
    dynamicLineUpdateMs: 0,
  };
  static async create(
    canvas: HTMLCanvasElement,
    diagnostic?: (message: string) => void,
    signal?: AbortSignal,
    options?: { residentPrisms?: boolean },
  ) {
    const owner = await TelosDevice.create(canvas, diagnostic, signal);
    const host = new TelosHost(owner);
    // Validation scopes form a device-wide stack. Finish temporal setup before
    // opening the optional compute scope so errors reach the right fallback.
    host.temporal = await TelosTemporal.create(owner);
    if (options?.residentPrisms && !signal?.aborted) {
      try {
        host.prism = await prismPipeline(owner);
      } catch (error) {
        host.prismFallback = String(error);
      }
    }
    if (signal?.aborted) {
      host.dispose();
      throw new DOMException("Viewport initialization cancelled", "AbortError");
    }
    return host;
  }
  constructor(readonly owner: TelosDevice) {
    this.frame = new TelosFrame(owner);
    this.frame.resize(1, 1);
    this.shadows = new TelosShadows(owner);
    const { sampler, blank } = this.shadows;
    this.frames = { surface: new FrameBinding(owner, sampler), overlay: new FrameBinding(owner, sampler), light: new FrameBinding(owner, sampler) };
    for (const binding of Object.values(this.frames)) binding.write(frameBlock(this.camera, this.camera.viewProjection, 1, 0), blank);
    this.surfaces = new SurfaceBatches(owner);
    this.highlights = new SurfaceBatches(owner);
    this.accents = new StrokeBatch(owner);
    [this.topology, this.annotations, this.leaders, this.gridStrokes] = [0, 0, 0, 0].map(() => new StrokeBatch(owner));
    this.passes = new TelosPasses(owner, () => this.passContext(this.frames.surface, this.renderProjection));
    this.passes.onChange = () => { this.shadowStale = true; this.invalidate(); };
    owner.onLost = () => {
      cancelAnimationFrame(this.raf);
      this.raf = 0;
    };
  }
  /** A product supplies DOM inputs; all GPU sizing and scheduling stay here. */
  attach(container: HTMLElement) {
    this.detach?.();
    this.observer?.disconnect();
    this.detach = attachNavigation(this.owner.canvas, this.camera, () =>
      this.invalidate(),
    );
    this.observer = new ResizeObserver(() => this.invalidate());
    this.observer.observe(container);
    const rect = container.getBoundingClientRect();
    this.resize(rect.width, rect.height, globalThis.devicePixelRatio || 1);
    this.detachDpr?.();
    let query: MediaQueryList;
    const changed = () => {
      query?.removeEventListener("change", changed);
      query = matchMedia(
        `(resolution: ${globalThis.devicePixelRatio || 1}dppx)`,
      );
      query.addEventListener("change", changed);
      this.invalidate();
    };
    changed();
    // Some browser/monitor transitions change DPR without a CSS resize or media event.
    // Check only the scalar while idle; this never schedules an unchanged frame.
    let lastDpr = globalThis.devicePixelRatio || 1;
    const dprCheck = setInterval(() => {
      const currentDpr = globalThis.devicePixelRatio || 1;
      if (currentDpr !== lastDpr) {
        lastDpr = currentDpr;
        changed();
      }
    }, 500);
    window.addEventListener("resize", changed);
    this.detachDpr = () => {
      clearInterval(dprCheck);
      query.removeEventListener("change", changed);
      window.removeEventListener("resize", changed);
    };
    this.invalidate();
  }
  resize(width: number, height: number, dpr = 1) {
    this.camera.resize(width, height);
    this.frame.resize(width, height, dpr);
  }
  invalidate() {
    if (this.disposed || this.owner.stopped || this.raf) return;
    this.raf = requestAnimationFrame(() => {
      this.raf = 0;
      try {
        const canvas = this.owner.canvas;
        this.resize(
          canvas.clientWidth || this.camera.width,
          canvas.clientHeight || this.camera.height,
          globalThis.devicePixelRatio || 1,
        );
        this.render();
      } catch (error) {
        this.owner.diagnostic(String(error));
        this.owner.stopped = true;
      }
    });
  }
  private draw<T>(
    item: T,
    pipeline: GPURenderPipeline,
    bytes: number,
    count: number,
    parameterCount = 0,
  ): Draw<T> {
    const uniform = this.owner.resources.buffer(
      new Float32Array(bytes / 4),
      GPUBufferUsage.UNIFORM,
    );
    const entries: GPUBindGroupEntry[] = [{ binding: 0, resource: { buffer: uniform } }];
    let parameters: GPUTexture | undefined;
    if (parameterCount) {
      parameters = this.owner.resources.texture({
        size: [parameterCount / 4, 1],
        format: "rgba32float",
        usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
      });
      entries.push({ binding: 1, resource: parameters.createView() },
        { binding: 2, resource: this.owner.device.createSampler() });
    }
    const binding = this.owner.device.createBindGroup({
      layout: pipeline.getBindGroupLayout(0), entries,
    });
    return { item, pipeline, uniform, binding, count, parameters };
  }
  private requestedScene: TelosScene = emptyScene();
  /** A deferred client refits once the field binds, or supplies its real mesh
   * when validation fails. A pending shader must never upload empty buffers. */
  onFieldValidated?: () => void;
  needsFieldFallback(field: TelosField) {
    return !supportedField(field) ||
      this.fieldStates.get(this.fieldKey(field))?.startsWith("shader-artifact-gpu-failed") === true;
  }
  private passContext(binding: FrameBinding, projection: Matrix4, encoder?: GPUCommandEncoder): TelosPassContext {
    const { owner, camera } = this, now = performance.now() / 1000;
    return { owner, device: owner.device, resources: owner.resources, camera, projection, width: camera.width, height: camera.height, dpr: this.frame.dpr,
      time: now, delta: this.lastFrame ? Math.min(0.1, now - this.lastFrame) : 0, format: owner.format, depthFormat: "depth32float", sampleCount: owner.sampleCount,
      frameCode: owner.shaders.frame, frameLayout: telosLayouts(owner).frame, frameGroup: binding.group, encoder };
  }
  private fieldStates = new Map<string, string>();
  private fieldKey(field: TelosField) {
    return (
      field.artifact.shaderId +
      ":" +
      this.owner.sampleCount +
      ":" +
      (field.material.opacity < 1)
    );
  }
  private async validateField(field: TelosField, key: string) {
    try {
      this.owner.device.pushErrorScope("validation");
      let module: GPUShaderModule;
      let moduleError: GPUError | null;
      try {
        module = this.owner.resources.module(
          field.artifact.shaderId,
          field.artifact.wgsl,
        );
      } finally {
        moduleError = await this.owner.device.popErrorScope();
      }
      const info = await module.getCompilationInfo();
      if (moduleError || info.messages.some((m) => m.type === "error"))
        throw new Error(
          moduleError?.message ??
            info.messages
              .filter((m) => m.type === "error")
              .map((m) => m.message)
              .join("; "),
        );
      this.owner.device.pushErrorScope("validation");
      let pipelineError: GPUError | null;
      try {
        telosPipeline(
          this.owner,
          "mesh",
          field.artifact,
          undefined,
          field.material.opacity < 1,
        );
      } finally {
        pipelineError = await this.owner.device.popErrorScope();
      }
      if (pipelineError) throw new Error(pipelineError.message);
      this.fieldStates.set(key, "shader-artifact-bound");
    } catch (error) {
      this.fieldStates.set(key, "shader-artifact-gpu-failed: " + String(error));
      // Recoverable program rejection is inspectable without replacing the alive viewport.
      console.warn(
        "shader-artifact-gpu-failed: " +
          field.artifact.shaderId +
          ": " +
          String(error),
      );
    }
    if (!this.owner.stopped) {
      this.setScene(this.requestedScene);
      this.onFieldValidated?.();
    }
  }
  /** Developer inspection: CPU picking proxies are not visual mesh surfaces. */
  inspectDisplay() {
    return {
      fields: this.fields.length,
      meshSurfaces: this.surfaces.draws.filter((d) => !d.item.overlay).length,
      topologyLines: this.scene.lines.filter((line) => line.points.length >= 6 && line.identity.edgeId !== undefined).length,
      topologyOccurrences: [...new Set(this.scene.lines.filter((line) => line.points.length >= 6 && line.identity.edgeId !== undefined)
        .map((line) => line.identity.occurrenceId))],
      passes: this.passes.entries.map(({ id, status }) => ({ id, status })),
      proxies: this.requestedScene.fields.filter((f) => f.proxy).length,
      shaders: [...this.fieldStates],
      definitions: this.requestedScene.projectionDiagnostics,
      occurrences: this.fields.map((d) => ({
        identity: d.item.identity,
        shaderId: d.item.artifact.shaderId,
        material: d.item.material,
      })),
      modules: this.owner.resources.modules.size,
      pipelines: this.owner.resources.pipelines.size,
    };
  }
  private prismFailed(message: string) {
    if (!this.prism || this.disposed || this.owner.stopped) return;
    this.prism = undefined;
    for (const [id, geometry] of this.geometry) if (geometry.stride) {
      this.releaseGeometry(geometry);
      this.geometry.delete(id);
    }
    this.prismFallback = message;
    this.setScene(this.requestedScene);
  }
  private surfaceDraw(item: TelosMesh, repeated: boolean): SurfaceDraw {
    const definition = item.definition, resources = this.owner.resources;
    let geometry = this.geometry.get(definition.id);
    if (
      geometry && geometry.definition !== definition &&
      !(
        definition.geometryRevision &&
        definition.geometryRevision === geometry.definition.geometryRevision
      ) &&
      (definition.residentPrism || geometry.definition.residentPrism ||
        geometry.definition.positions !== definition.positions ||
        geometry.definition.indices !== definition.indices ||
        geometry.definition.normals !== definition.normals)
    ) {
      if (repeated)
        throw new Error(
          "telos-definition-identity-collision: " + definition.id,
        );
      this.releaseGeometry(geometry);
      this.geometry.delete(definition.id);
      geometry = undefined;
    }
    if (!geometry) {
      const resident = this.prism && definition.residentPrism
        ? dispatchPrism(this.owner, this.prism, definition.residentPrism, message => this.prismFailed(message))
        : undefined;
      if (resident) {
        this.metrics.prismDispatches++;
        this.metrics.prismUploadBytes += resident.uploadBytes;
      }
      geometry = resident ? { definition, ...resident } : {
        definition,
        positions: resources.buffer(
          Float32Array.from(definition.positions),
          GPUBufferUsage.VERTEX,
        ),
        normals: resources.buffer(
          Float32Array.from(definition.normals),
          GPUBufferUsage.VERTEX,
        ),
        indices: resources.buffer(
          Uint32Array.from(definition.indices),
          GPUBufferUsage.INDEX,
        ),
        count: definition.indices.length,
      };
      geometry.bounds = geometryBounds(definition);
      this.geometry.set(definition.id, geometry);
    }
    const pipeline = telosPipeline(
      this.owner,
      item.overlay ? "overlay-mesh" : "mesh",
      undefined,
      item.depthMode,
      item.material.opacity < 1,
    );
    return { item, pipeline, geometry, first: (item.triangleRange?.startTriangle ?? 0) * 3,
      count: item.triangleRange ? item.triangleRange.triangleCount * 3 : geometry.count };
  }

  /** Transient, non-pickable emphasis on the current scene. Reuse the
   * definition buffers without rebuilding the model batches or spatial index.
   * A field proxy is uploaded on demand and released with the base scene. */
  setHighlights(meshes: readonly TelosMesh[], lines: readonly TelosLine[]) {
    this.highlightMeshes = meshes;
    this.highlightLines = lines;
    this.highlights.set(meshes.map(item => this.surfaceDraw({ ...item, overlay: true }, true)), this.surfaceTint);
    this.accents.set(this.strokes(lines, "overlay-line"), this.selectionColor);
    this.invalidate();
  }

  setScene(scene: TelosScene) {
    const retainHighlights = scene === this.requestedScene || scene === this.scene;
    this.requestedScene = scene;
    const fields: TelosField[] = [],
      fallback: TelosMesh[] = [];
    for (const field of scene.fields) {
      // Standalone substrate callers retain the synchronous contract. Product
      // fields carry their compiler-owned mesh fallback and are validated first.
      if (!field.fallback) {
        fields.push(field);
        continue;
      }
      const e = matrix(field.transform).elements;
      const axes = [
        new Vector3(e[0], e[1], e[2]),
        new Vector3(e[4], e[5], e[6]),
        new Vector3(e[8], e[9], e[10]),
      ];
      if (
        axes.some((a) => Math.abs(a.length() - 1) > 1e-6) ||
        Math.abs(axes[0].dot(axes[1])) > 1e-6 ||
        Math.abs(axes[0].dot(axes[2])) > 1e-6 ||
        Math.abs(axes[1].dot(axes[2])) > 1e-6
      ) {
        if (!field.fallback.definition.deferredMesh) fallback.push({
          ...field.fallback,
          material: field.material,
          selected: field.selected,
          visible: field.visible,
        });
        console.warn(
          "mesh-fallback: telos-field-transform-not-rigid: " +
            field.identity.occurrenceId,
        );
        continue;
      }
      const key = this.fieldKey(field);
      if (!supportedField(field)) {
        if (!field.fallback.definition.deferredMesh) fallback.push(field.fallback);
        console.warn("mesh-fallback: telos-field-abi-unsupported");
        continue;
      }
      if (this.fieldStates.get(key) === "shader-artifact-bound")
        fields.push(field);
      else {
        if (!field.fallback.definition.deferredMesh) fallback.push({
          ...field.fallback,
          material: field.material,
          selected: field.selected,
          visible: field.visible,
        });
        if (!this.fieldStates.has(key)) {
          this.fieldStates.set(key, "shader-artifact-pending");
          this.displayStale = true;
          void this.validateField(field, key);
        }
      }
    }
    scene = { ...scene, meshes: [...scene.meshes, ...fallback], fields };
    // No prior per-occurrence transforms are retained yet. Reset instead of assuming camera-only motion.
    this.temporal?.reset("scene/appearance/occurrence");
    const previous = [...this.fields];
    const retained = new Set<Draw<TelosField>>();
    const oldFields = new Map(
      this.fields.map((draw) => [
        draw.item.identity.occurrenceId + ":" + draw.item.artifact.shaderId,
        draw,
      ]),
    );
    const draws: SurfaceDraw[] = [];
    this.fields = [];
    this.fieldView = [];
    this.scene = scene;
    const resources = this.owner.resources,
      used = new Set<string>();
    const start = performance.now();
    for (const item of scene.meshes) {
      const definition = item.definition;
      const repeated = used.has(definition.id);
      used.add(definition.id);
      draws.push(this.surfaceDraw(item, repeated));
    }
    this.surfaces.set(draws, this.surfaceTint);
    this.shadowStale = true;
    for (const [id, geometry] of this.geometry)
      if (!used.has(id)) {
        this.releaseGeometry(geometry);
        this.geometry.delete(id);
      }
    this.metrics.residentDefinitions = [...this.geometry.values()].filter(g => g.stride).length;
    this.owner.canvas.dataset.residentPrisms = String(this.metrics.residentDefinitions);
    this.metrics.meshUploadMs = performance.now() - start;
    const lineStart = performance.now();
    this.setLines(scene.lines);
    this.metrics.lineUploadMs = performance.now() - lineStart;
    const fieldStart = performance.now();
    for (const item of scene.fields) {
      if (!supportedField(item))
        throw new Error("telos-field-abi-unsupported");
      const model = matrix(item.transform),
        e = model.elements;
      const axes = [
        new Vector3(e[0], e[1], e[2]),
        new Vector3(e[4], e[5], e[6]),
        new Vector3(e[8], e[9], e[10]),
      ];
      if (
        axes.some((axis) => Math.abs(axis.length() - 1) > 1e-6) ||
        Math.abs(axes[0].dot(axes[1])) > 1e-6 ||
        Math.abs(axes[0].dot(axes[2])) > 1e-6 ||
        Math.abs(axes[1].dot(axes[2])) > 1e-6
      )
        throw new Error("telos-field-transform-not-rigid");
      const pipeline = telosPipeline(
        this.owner,
        "mesh",
        item.artifact,
        undefined,
        item.material.opacity < 1,
      );
      const old = oldFields.get(
        item.identity.occurrenceId + ":" + item.artifact.shaderId,
      );
      const uniformBytes = item.artifact.bindings[0].byteSize;
      const textureValues = item.artifact.bindings.length === 3 ? item.parameters?.length : 0;
      const draw =
        old?.pipeline === pipeline && old.item.parameters?.length === item.parameters?.length
          ? old : this.draw(item, pipeline, uniformBytes, 6, textureValues);
      if (item.parameters &&
          (draw !== old || draw.item.artifact.sourceIdentity !== item.artifact.sourceIdentity)) {
        const values = Float32Array.from(item.parameters);
        if (draw.parameters) {
          this.owner.device.queue.writeTexture(
            { texture: draw.parameters }, values, {}, [values.length / 4, 1],
          );
        } else {
          // Per-frame tint and roughness writes cover only the first 32 bytes.
          this.owner.device.queue.writeBuffer(draw.uniform, 32, values);
        }
      }
      if (draw !== old)
        draw.vertices = resources.buffer(
          new Float32Array(
            item.artifact.capabilities.includes("telos-field-rays/2")
              ? 114
              : 108,
          ),
          GPUBufferUsage.VERTEX,
        );
      draw.item = item;
      retained.add(draw);
      this.fields.push(draw);
    }
    this.metrics.fieldPipelineMs = performance.now() - fieldStart;
    for (const draw of previous)
      if (!retained.has(draw)) {
        resources.release(draw.uniform);
        if (draw.parameters) resources.release(draw.parameters);
        if (draw.vertices) resources.release(draw.vertices);
      }
    const programs = new Set(
      this.requestedScene.fields.map((f) => f.artifact.shaderId),
    );
    for (const key of this.fieldStates.keys()) {
      const id = key.split(":").slice(0, -2).join(":");
      if (!programs.has(id)) {
        this.fieldStates.delete(key);
        resources.releaseProgram(id);
      }
    }
    this.picker.setScene(scene);
    if (this.highlightMeshes.length || this.highlightLines.length)
      this.setHighlights(retainHighlights ? this.highlightMeshes : [], retainHighlights ? this.highlightLines : []);
    this.invalidate();
  }
  fit(occurrenceIds?: ReadonlySet<string>) {
    const bounds = new Box3();
    const modelMeshes = this.scene.meshes.filter(
      (item) =>
        !item.overlay &&
        (!occurrenceIds || occurrenceIds.has(item.identity.occurrenceId)),
    );
    for (const item of modelMeshes.length || occurrenceIds
      ? modelMeshes
      : this.scene.meshes) {
      const transform = matrix(item.transform),
        plan = item.definition.residentPrism,
        p = plan?.positions ?? item.definition.positions;
      // Every side column is on the cap. Include both planes, even when rotated.
      const point = new Vector3();
      for (let i = 0; i < p.length; i += 3) {
        bounds.expandByPoint(point.set(p[i], p[i + 1], p[i + 2]).applyMatrix4(transform));
        if (plan) bounds.expandByPoint(point.set(p[i], p[i + 1], plan.topZ).applyMatrix4(transform));
      }
    }
    // The requested bounds are available even during asynchronous GPU validation.
    for (const field of this.requestedScene.fields)
      if (!occurrenceIds || occurrenceIds.has(field.identity.occurrenceId))
        bounds.union(
          new Box3(
            new Vector3(...field.bounds.minimum),
            new Vector3(...field.bounds.maximum),
          ).applyMatrix4(matrix(field.transform)),
        );
    if (!occurrenceIds)
      for (const line of this.scene.lines.filter(line => line.includeInFit && line.visible !== false))
        for (let i = 0; i < line.points.length; i += 3)
          bounds.expandByPoint(new Vector3(line.points[i], line.points[i + 1], line.points[i + 2]).applyMatrix4(matrix(line.transform)));
    if (!occurrenceIds)
      for (const { pass } of this.passes.active()) {
        const box = pass.bounds?.();
        if (box) bounds.union(new Box3(new Vector3(...box.minimum), new Vector3(...box.maximum)));
      }
    if (!bounds.isEmpty())
      this.camera.fit(bounds.min.toArray(), bounds.max.toArray());
    this.invalidate();
  }
  private readonly surfaceTint = (item: TelosMesh) => this.themedSurfaceColor(item.material, item.selected, item.hovered);
  private themedSurfaceColor(material: TelosMaterial, selected?: boolean, hovered?: boolean) {
    if (!this.presentation || !(selected || hovered)) return surfaceColor(material, selected, hovered);
    const strength = selected ? 0.52 : 0.16;
    return [...material.baseColor.slice(0,3).map((c,i) => c*(1-strength)+this.presentation!.lighting.selection[i]*strength), material.opacity];
  }
  private updateField(draw: Draw<TelosField>) {
    const inverse = matrix(draw.item.transform).invert(),
      localVP = this.renderProjection
        .clone()
        .multiply(matrix(draw.item.transform));
    const m = localVP.elements,
      min = draw.item.bounds.minimum,
      max = draw.item.bounds.maximum;
    const epsilon = Math.max(
      1e-6,
      new Vector3(...min).distanceTo(new Vector3(...max)) * 1e-5,
    );
    const rect = fieldRect(draw.item.bounds, localVP, this.frame.width, this.frame.height);
    this.fieldRects.set(draw, rect);
    if (rect.width <= 0 || rect.height <= 0) return;
    const corners: [number, number][] = [
      [0, this.camera.height],
      [this.camera.width, this.camera.height],
      [0, 0],
      [0, 0],
      [this.camera.width, this.camera.height],
      [this.camera.width, 0],
    ];
    const vertices = new Float32Array(
      corners.flatMap((pixel) => {
        const unproject = (depth: number) =>
          new Vector3(
            (pixel[0] / this.camera.width) * 2 - 1,
            1 - (pixel[1] / this.camera.height) * 2,
            depth,
          ).applyMatrix4(
            this.temporalActive
              ? this.temporal!.inverseRenderProjection
              : this.camera.inverseViewProjection,
          );
        const origin = unproject(0).applyMatrix4(inverse),
          far = unproject(1).applyMatrix4(inverse);
        return [
          (pixel[0] / this.camera.width) * 2 - 1,
          1 - (pixel[1] / this.camera.height) * 2,
          0,
          ...origin.toArray(),
          ...far.sub(origin).toArray(),
          m[2],
          m[6],
          m[10],
          m[14],
          m[3],
          m[7],
          m[11],
          m[15],
          epsilon,
          ...(draw.item.artifact.capabilities.includes("telos-field-rays/2")
            ? [draw.item.material.metallic]
            : []),
        ];
      }),
    );
    this.owner.device.queue.writeBuffer(draw.vertices!, 0, vertices);
    const data = new Float32Array(8);
    data.set(this.themedSurfaceColor(draw.item.material, draw.item.selected), 0);
    data[4] = draw.item.material.roughness;
    this.owner.device.queue.writeBuffer(draw.uniform, 0, data);
  }
  private updateGrid() {
    const key = JSON.stringify([
      this.grid,
      this.gridPlane,
      this.owner.sampleCount,
      this.camera.viewProjection.elements,
      this.camera.span,
      this.camera.width,
      this.camera.height,
      this.presentation?.grid,
    ]);
    if (key === this.gridKey) return;
    this.gridKey = key;
    if (!this.grid) { this.gridStrokes.set([], []); return; }
    const axis = this.gridPlane === "xy" ? "z" : "y",
      points: Vector3[] = [];
    for (const pixel of [
      [0, 0],
      [this.camera.width, 0],
      [0, this.camera.height],
      [this.camera.width, this.camera.height],
    ] as [number, number][]) {
      const ray = this.camera.worldRay(pixel),
        t = -ray.origin[axis] / ray.direction[axis];
      if (Number.isFinite(t) && t > 0 && t < this.camera.far)
        points.push(ray.origin.clone().addScaledVector(ray.direction, t));
    }
    const span = Math.max(
      this.camera.span,
      this.camera.position.distanceTo(this.camera.target) * 0.5,
      1e-8,
    );
    const extent = Math.min(
      span * 20,
      Math.max(span, ...points.map((p) => p.distanceTo(this.camera.target))),
    );
    const style = this.presentation?.grid;
    const desired = span / (style?.targetCells ?? 12);
    const decade = Math.pow(10, Math.floor(Math.log10(desired)));
    const step =
      decade * (desired / decade < 2 ? 2 : desired / decade < 5 ? 5 : 10);
    const centerX = Math.round(this.camera.target.x / step) * step;
    const centerY =
      Math.round(
        (this.gridPlane === "xy"
          ? this.camera.target.y
          : this.camera.target.z) / step,
      ) * step;
    const count = Math.min(style?.maxLines ?? 32, Math.ceil(extent * (style?.extentScale ?? 1) / step));
    const minor: number[] = [], major: number[] = [];
    const point = (x: number, y: number) =>
      this.gridPlane === "xy" ? [x, y, style?.offset ?? 0] : [x, style?.offset ?? 0, y];
    for (let i = -count; i <= count; i++) {
      const stepCount = style?.majorStep ?? 5;
      const vertical = Math.round(centerX / step + i) % stepCount === 0 ? major : minor;
      const horizontal = Math.round(centerY / step + i) % stepCount === 0 ? major : minor;
      vertical.push(
        ...point(centerX + i * step, centerY - count * step),
        ...point(centerX + i * step, centerY + count * step),
      );
      horizontal.push(
        ...point(centerX - count * step, centerY + i * step),
        ...point(centerX + count * step, centerY + i * step),
      );
    }
    const entries: StrokeEntry[] = [];
    for (const [segments, color, opacity, width] of [
      [minor, style?.minor ?? [0.45,0.48,0.46], style?.minorOpacity ?? 0.12, 0.65],
      [major, style?.major ?? [0.6,0.62,0.6], style?.majorOpacity ?? 0.24, 1.05],
    ] as [number[], readonly number[], number, number][]) {
      if (segments.length) entries.push({ pipeline: telosPipeline(this.owner, "line"), segments, item: {
        id: "reference-grid", fadeEnds: true, points: [], identity: { occurrenceId: "reference-grid" }, widthPixels: width, color: [...color, opacity] } });
    }
    this.gridStrokes.set(entries, this.selectionColor, true);
  }
  private drawBackdrop() {
    if (!this.presentation) return;
    const pipeline = this.owner.resources.pipeline(JSON.stringify(["telos-backdrop/1",this.owner.format,this.owner.sampleCount]), () => {
      const module = this.owner.resources.module("telos-backdrop/1", this.owner.shaders.background);
      return this.owner.device.createRenderPipeline({ layout:"auto", vertex:{module,entryPoint:"vertex"},
        fragment:{module,entryPoint:"fragment",targets:[{format:this.owner.format}]},
        multisample:{count:this.owner.sampleCount}, primitive:{topology:"triangle-list"},
        depthStencil:{format:"depth32float",depthWriteEnabled:false,depthCompare:"always"} });
    });
    if (this.backdropDraw?.pipeline !== pipeline) {
      if (this.backdropDraw) this.owner.resources.release(this.backdropDraw.uniform);
      this.backdropDraw = this.draw(null,pipeline,64,3);
    }
    this.owner.device.queue.writeBuffer(this.backdropDraw.uniform,0,presentationUniform(this.presentation,this.frame.width,this.frame.height));
    const pass = this.frame.pass("ThemeBackdrop");
    pass.setPipeline(pipeline); pass.setBindGroup(0,this.backdropDraw.binding); pass.draw(3); pass.end();
    this.owner.canvas.dataset.telosPresentation = JSON.stringify({id:this.presentation.id,backdrop:this.presentation.backdrop.kind,
      gridGroups:this.gridStrokes.size, sampleCount:this.owner.sampleCount});
  }
  render() {
    if (this.owner.stopped || this.disposed) return;
    cancelAnimationFrame(this.raf);
    this.raf = 0;
    const started = performance.now();
    this.camera.update();
    const overlayStart = performance.now();
    for (const listener of this.frameListeners) listener();
    this.metrics.overlayUpdateMs = performance.now() - overlayStart;
    this.updateGrid();
    const temporal = this.temporalActive ? this.temporal : undefined;
    const source = temporal?.prepare(
      this.frame,
      this.camera,
      this.aaMode,
      this.aaDebug,
    );
    const now = performance.now() / 1000, { surface, overlay, light } = this.frames;
    const custom = this.passes.active(), casters = custom.filter(({ pass }) => pass.castShadow);
    const animated = custom.filter(({ pass }) => typeof pass.animated === "function" ? pass.animated() : pass.animated);
    if (this.shadowStale || casters.some((entry) => animated.includes(entry))) {
      const boxes = casters.flatMap(({ pass }) => { const box = pass.bounds?.(); return box ? [{
        center: box.minimum.map((v, k) => (v + box.maximum[k]) / 2) as [number, number, number], extent: box.minimum.map((v, k) => (box.maximum[k] - v) / 2) as [number, number, number] }] : []; });
      this.shadows.aim([...this.surfaces.solidBounds(), ...boxes], this.presentation);
      this.shadowStale = true;
    }
    const shadow = this.shadows.state, block = (projection: Matrix4) => frameBlock(this.camera, projection, this.frame.dpr, now, this.presentation, shadow);
    surface.write(block(this.renderProjection), this.shadows.view);
    overlay.write(block(this.camera.viewProjection), this.shadows.view);
    this.surfaces.view(this.renderProjection, this.camera.position);
    this.highlights.view(this.camera.viewProjection, this.camera.position);
    this.metrics.draws = 0;
    this.metrics.fieldDraws = 0;
    this.metrics.instances = this.surfaces.instances;
    this.metrics.culled = this.surfaces.culled;
    this.frame.begin(this.background, source);
    for (const entry of custom) if (entry.pass.prepare)
      this.passes.run(entry, this.frame, (encoder) => entry.pass.prepare!(this.passContext(surface, this.renderProjection, encoder)));
    if (shadow && this.shadowStale) {
      light.write(frameBlock(this.camera, shadow.matrix, 1, now, this.presentation), this.shadows.blank);
      const depth = this.shadows.pass(this.frame.encoder, true);
      depth.setBindGroup(0, light.group);
      this.surfaces.drawCasters(depth, shadowPipeline(this.owner));
      depth.end();
      for (const entry of casters) this.passes.run(entry, this.frame, (encoder) => {
        const pass = this.shadows.pass(encoder, false);
        pass.setBindGroup(0, light.group);
        entry.pass.castShadow!(pass, this.passContext(light, shadow.matrix));
        pass.end();
      });
    }
    this.shadowStale = false;
    this.drawBackdrop();
    const stage = (label: string, binding: FrameBinding, draw: (pass: GPURenderPassEncoder) => number) => {
      const pass = this.frame.pass(label);
      pass.setBindGroup(0, binding.group);
      this.metrics.draws += draw(pass);
      pass.end();
    };
    const passes = (name: TelosPassStage, binding: FrameBinding) => {
      for (const entry of this.passes.active(name)) this.passes.run(entry, this.frame, (encoder) => {
        const pass = this.frame.pass(entry.id, false, undefined, encoder);
        pass.setBindGroup(0, binding.group);
        entry.pass.draw(pass, this.passContext(binding, binding === surface ? this.renderProjection : this.camera.viewProjection));
        pass.end();
      });
    };
    stage("MeshOpaque", surface, (pass) => this.surfaces.drawOpaque(pass));
    passes("opaque", surface);
    const visibility = this.pendingVisibility;
    this.pendingVisibility = undefined;
    const readVisibility = visibility && recordVisibility(this.frame, visibility.bounds);
    // A hover or selection changes neither the rays nor the field materials.
    const view = [...this.renderProjection.elements, this.frame.width, this.frame.height];
    const refresh = view.some((v, i) => this.fieldView[i] !== v);
    this.fieldView = view;
    const fields = this.frame.pass("Field");
    for (const draw of this.fields) {
      if (draw.item.visible === false) continue;
      if (refresh || !this.fieldRects.has(draw)) this.updateField(draw);
      const rect = this.fieldRects.get(draw)!;
      if (rect.width <= 0 || rect.height <= 0) continue;
      fields.setScissorRect(rect.x, rect.y, rect.width, rect.height);
      fields.setPipeline(draw.pipeline);
      fields.setBindGroup(0, draw.binding);
      fields.setVertexBuffer(0, draw.vertices!);
      fields.draw(6);
      this.metrics.fieldDraws++;
      this.metrics.draws++;
    }
    fields.end();
    stage("MeshTranslucent", surface, (pass) => this.surfaces.drawTranslucent(pass));
    passes("translucent", surface);
    temporal?.resolve(this.frame);
    if (this.gridStrokes.size) stage("ReferenceGrid", overlay, (pass) => (this.gridStrokes.draw(pass), 0));
    stage("Topology", overlay, (pass) => this.topology.draw(pass));
    stage("Overlay", overlay, (pass) => this.surfaces.drawOverlay(pass) + this.highlights.drawOverlay(pass) + this.accents.draw(pass) + this.annotations.draw(pass) + this.leaders.draw(pass));
    passes("overlay", overlay);
    this.frame.end();
    if (visibility && readVisibility)
      void readVisibility().then(visibility.resolve, () => visibility.resolve());
    this.lastFrame = now;
    this.metrics.frames++;
    if (this.displayStale || this.programs !== this.owner.resources.pipelines.size) {
      this.displayStale = false;
      this.programs = this.owner.resources.pipelines.size;
      this.owner.canvas.dataset.telosDisplay = JSON.stringify(this.inspectDisplay());
    }
    this.owner.canvas.dataset.telosFieldDraws = String(this.metrics.fieldDraws);
    this.metrics.frameMs = performance.now() - started;
    if (temporal?.needsFrame || animated.length) this.invalidate();
  }
  private programs = -1;
  /** Qualification readback uses the authoritative presented texture. */
  async readPixels(): Promise<Uint8Array> {
    const { width, height, target } = this.frame;
    const bytesPerRow = Math.ceil((width * 4) / 256) * 256;
    const buffer = this.owner.device.createBuffer({
      size: bytesPerRow * height,
      usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ,
    });
    const encoder = this.owner.device.createCommandEncoder();
    encoder.copyTextureToBuffer({ texture: target }, { buffer, bytesPerRow }, [
      width,
      height,
    ]);
    this.owner.device.queue.submit([encoder.finish()]);
    await buffer.mapAsync(GPUMapMode.READ);
    const input = new Uint8Array(buffer.getMappedRange()),
      output = new Uint8Array(width * height * 4);
    for (let y = 0; y < height; y++)
      output.set(
        input.subarray(y * bytesPerRow, y * bytesPerRow + width * 4),
        y * width * 4,
      );
    buffer.unmap();
    buffer.destroy();
    return output;
  }
  private releaseGeometry(geometry: GeometryBuffers) {
    if (geometry.stride) return this.owner.resources.release(geometry.positions);
    for (const buffer of [
      geometry.positions,
      geometry.normals,
      geometry.indices,
    ])
      this.owner.resources.release(buffer);
  }
  private releaseDraws() {
    for (const draw of this.fields) {
      this.owner.resources.release(draw.uniform);
      if (draw.parameters) this.owner.resources.release(draw.parameters);
      if (draw.vertices) this.owner.resources.release(draw.vertices);
    }
    this.fields = [];
  }
  dispose() {
    if (this.disposed) return;
    this.disposed = true;
    this.pendingVisibility?.resolve();
    this.pendingVisibility = undefined;
    cancelAnimationFrame(this.raf);
    this.raf = 0;
    this.observer?.disconnect();
    this.detachDpr?.();
    this.detach?.();
    this.picker.dispose();
    this.passes.dispose();
    this.frameListeners.clear();
    for (const part of [this.surfaces, this.highlights, this.accents, this.topology, this.annotations, this.leaders, this.gridStrokes, this.shadows, ...Object.values(this.frames)]) part.dispose();
    this.releaseDraws();
    this.geometry.clear();
    this.temporal?.dispose();
    this.frame.dispose();
    this.owner.dispose();
  }
}
