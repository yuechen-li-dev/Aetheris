import type { Matrix4 } from "three";
import type { TelosDevice, TelosFrame, TelosResources } from "./device.js";
import type { TelosCamera } from "./camera.js";
import type { Vec3 } from "./contracts.js";

export type TelosPassStage = "opaque" | "translucent" | "overlay";
/** What a custom pass may use. Everything here is valid only during the call that received it, except `owner` and `resources`. */
export interface TelosPassContext {
  owner: TelosDevice;
  device: GPUDevice;
  resources: TelosResources;
  camera: TelosCamera;
  /** World to clip for this call: the camera (with any temporal jitter), or the light inside `castShadow`. Same matrix as the frame block. */
  projection: Matrix4;
  width: number;
  height: number;
  dpr: number;
  time: number;
  delta: number;
  /** Attachments of the main pass. The shadow map is one-sample depth32float with no colour. */
  format: GPUTextureFormat;
  depthFormat: "depth32float";
  sampleCount: 1 | 4;
  /** frame.wgsl: prefix it to use the camera, lights and `telosShadow`. */
  frameCode: string;
  frameLayout: GPUBindGroupLayout;
  /** Already bound at group 0 inside `draw` and `castShadow`; bind it yourself only after changing group 0. */
  frameGroup: GPUBindGroup;
  /** Present in `prepare` only: compute work and copies that must finish before drawing. */
  encoder?: GPUCommandEncoder;
}
export interface TelosPass {
  id: string;
  /** Default `opaque`: after model surfaces, sharing their depth. */
  stage?: TelosPassStage;
  /** Create buffers and textures through `context.resources`. Runs once. */
  setup?(context: TelosPassContext): void | Promise<void>;
  /** Create pipelines. Runs after `setup` and again whenever antialiasing changes the sample count. */
  pipelines?(context: TelosPassContext): void | Promise<void>;
  prepare?(context: TelosPassContext): void;
  draw(pass: GPURenderPassEncoder, context: TelosPassContext): void;
  /** Depth only, seen from the light: the frame block's `viewProjection` is the light's. */
  castShadow?(pass: GPURenderPassEncoder, context: TelosPassContext): void;
  /** World box, for framing and for aiming the shadow map. */
  bounds?(): { minimum: Vec3; maximum: Vec3 } | undefined;
  /** True keeps frames coming; otherwise call `host.invalidate()` when something changes. */
  animated?: boolean | (() => boolean);
  dispose?(context: { resources: TelosResources }): void;
}
export type TelosPassStatus = "pending" | "active" | "failed" | "removed";
export interface TelosPassHandle {
  readonly id: string;
  readonly status: TelosPassStatus;
  readonly error?: string;
  /** Settles when the pass is active, failed or removed. Never rejects. */
  readonly ready: Promise<TelosPassStatus>;
  remove(): void;
}

class Entry implements TelosPassHandle {
  status: TelosPassStatus = "pending";
  error?: string;
  samples = 0;
  ready!: Promise<TelosPassStatus>;
  constructor(readonly pass: TelosPass, private readonly owner: TelosPasses) {}
  get id() { return this.pass.id; }
  remove() { this.owner.drop(this, "removed"); }
}

/** Custom passes. Each call into one is recorded, submitted and validated on its own, so a pass that throws or that the GPU
 * rejects is dropped with a message while the rest of the viewport keeps drawing. A device loss still ends everything. */
export class TelosPasses {
  readonly entries: Entry[] = [];
  onChange: () => void = () => {};
  onFailure?: (id: string, message: string) => void;
  constructor(readonly owner: TelosDevice, readonly context: () => TelosPassContext) {}
  add(pass: TelosPass): TelosPassHandle {
    if (this.entries.some((entry) => entry.id === pass.id)) throw new Error("telos-pass-identity-collision: " + pass.id);
    const entry = new Entry(pass, this);
    this.entries.push(entry);
    entry.ready = this.start(entry, true);
    return entry;
  }
  drop(entry: Entry, status: "failed" | "removed", error?: string) {
    if (entry.status === "failed" || entry.status === "removed") return;
    entry.status = status;
    entry.error = error;
    this.entries.splice(this.entries.indexOf(entry), 1);
    try { entry.pass.dispose?.({ resources: this.owner.resources }); } catch (caught) { console.warn(`telos-pass-dispose: ${entry.id}: ${caught}`); }
    if (error) { console.warn(`telos-pass-rejected: ${entry.id}: ${error}`); this.onFailure?.(entry.id, error); }
    if (!this.owner.stopped) this.onChange();
  }
  /** Run work under its own error scope. Scopes form a device-wide stack, so they always close before this returns. */
  private guarded(entry: Entry, work: () => void | Promise<void>): Promise<string | undefined> {
    const { device } = this.owner;
    let thrown: unknown, pending: void | Promise<void> = undefined;
    device.pushErrorScope("out-of-memory");
    device.pushErrorScope("validation");
    try { pending = work(); } catch (error) { thrown = error ?? "unknown error"; }
    const scopes = Promise.all([device.popErrorScope(), device.popErrorScope()]);
    return Promise.all([scopes, Promise.resolve(pending).catch((error) => { thrown = error ?? "unknown error"; })])
      .then(([errors]) => thrown !== undefined ? String(thrown) : errors.find(Boolean)?.message)
      .catch((error) => String(error));
  }
  private async start(entry: Entry, first: boolean): Promise<TelosPassStatus> {
    const context = this.context();
    entry.samples = context.sampleCount;
    let error = first && entry.pass.setup ? await this.guarded(entry, () => entry.pass.setup!(context)) : undefined;
    if (!error && entry.status === "pending" && entry.pass.pipelines) error = await this.guarded(entry, () => entry.pass.pipelines!(this.context()));
    if (error) this.drop(entry, "failed", error);
    // Antialiasing changed while an asynchronous pipeline was building: build once more for the current attachments.
    else if (entry.status === "pending" && entry.samples !== this.owner.sampleCount) return this.start(entry, false);
    else if (entry.status === "pending") { entry.status = "active"; this.onChange(); }
    return entry.status;
  }
  /** Rebuild pipelines for a new sample count. Passes sit out until theirs are ready. */
  resample() {
    for (const entry of this.entries) if (entry.status === "active" && entry.pass.pipelines) { entry.status = "pending"; entry.ready = this.start(entry, false); }
  }
  active(stage?: TelosPassStage) {
    return this.entries.filter((entry) => entry.status === "active" && (!stage || (entry.pass.stage ?? "opaque") === stage));
  }
  /** Record one call into its own command buffer. Order on the queue matches order on screen. */
  run(entry: Entry, frame: TelosFrame, record: (encoder: GPUCommandEncoder) => void) {
    frame.flush();
    void this.guarded(entry, () => {
      const encoder = this.owner.device.createCommandEncoder({ label: "telos-pass:" + entry.id });
      record(encoder);
      this.owner.device.queue.submit([encoder.finish()]);
    }).then((error) => { if (error) this.drop(entry, "failed", error); });
  }
  dispose() {
    for (const entry of [...this.entries]) entry.remove();
  }
}
