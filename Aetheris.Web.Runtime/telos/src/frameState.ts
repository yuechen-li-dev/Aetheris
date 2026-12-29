import { Matrix4 } from "three";
import type { TelosDevice } from "./device.js";
import type { TelosCamera } from "./camera.js";
import type { TelosPresentation } from "./presentation.js";

export const FRAME_FLOATS = 80;
export interface TelosLayouts {
  /** Group 0 everywhere: frame block, shadow map, comparison sampler. */
  frame: GPUBindGroupLayout;
  surfaces: GPUBindGroupLayout;
  strokes: GPUBindGroupLayout;
}
const cache = new WeakMap<GPUDevice, TelosLayouts>();
export function telosLayouts({ device }: TelosDevice): TelosLayouts {
  let layouts = cache.get(device);
  if (layouts) return layouts;
  const both = GPUShaderStage.VERTEX | GPUShaderStage.FRAGMENT;
  const storage = (binding: number, visibility: GPUFlagsConstant): GPUBindGroupLayoutEntry =>
    ({ binding, visibility, buffer: { type: "read-only-storage" } });
  layouts = {
    frame: device.createBindGroupLayout({ label: "telos-frame", entries: [
      { binding: 0, visibility: both, buffer: { type: "uniform" } },
      { binding: 1, visibility: GPUShaderStage.FRAGMENT, texture: { sampleType: "depth" } },
      { binding: 2, visibility: GPUShaderStage.FRAGMENT, sampler: { type: "comparison" } },
    ] }),
    surfaces: device.createBindGroupLayout({ label: "telos-surfaces", entries: [storage(0, both), storage(1, GPUShaderStage.VERTEX)] }),
    strokes: device.createBindGroupLayout({ label: "telos-strokes", entries: [storage(0, both)] }),
  };
  cache.set(device, layouts);
  return layouts;
}

export interface TelosShadowState {
  matrix: Matrix4;
  strength: number;
  offset: number;
  radius: number;
  bias: number;
}
/** Pack the block declared in frame.wgsl. */
export function frameBlock(camera: TelosCamera, projection: Matrix4, dpr: number, seconds: number,
  presentation?: TelosPresentation, shadow?: TelosShadowState) {
  const data = new Float32Array(FRAME_FLOATS);
  data.set(projection.elements);
  data.set(camera.position.toArray(), 16);
  data.set([camera.width, camera.height, dpr, seconds], 20);
  data.set(camera.up.toArray(), 24);
  if (presentation) {
    const l = presentation.lighting;
    data.set([...l.key, l.keyIntensity, ...l.keyColor, 0, ...l.fill, l.fillIntensity, ...l.fillColor, 0,
      ...l.sky, l.hemisphere, ...l.ground, 0, ...l.rim, l.rimIntensity,
      l.ambient, l.exposure, presentation.shading === "physical" ? 1 : 0, 1], 28);
  }
  if (shadow) {
    data.set([shadow.strength, shadow.offset, shadow.radius, shadow.bias], 60);
    data.set(shadow.matrix.elements, 64);
  }
  return data;
}

/** One uniform buffer and its bind group. Surfaces, overlays and the shadow map each see the frame from their own view. */
export class FrameBinding {
  readonly buffer: GPUBuffer;
  group!: GPUBindGroup;
  private view?: GPUTextureView;
  constructor(readonly owner: TelosDevice, readonly sampler: GPUSampler) {
    this.buffer = owner.resources.buffer(new Float32Array(FRAME_FLOATS), GPUBufferUsage.UNIFORM);
  }
  write(data: Float32Array<ArrayBuffer>, shadowMap: GPUTextureView) {
    if (this.view !== shadowMap) {
      this.view = shadowMap;
      this.group = this.owner.device.createBindGroup({ label: "telos-frame", layout: telosLayouts(this.owner).frame, entries: [
        { binding: 0, resource: { buffer: this.buffer } },
        { binding: 1, resource: shadowMap },
        { binding: 2, resource: this.sampler },
      ] });
    }
    this.owner.device.queue.writeBuffer(this.buffer, 0, data);
  }
  dispose() {
    this.owner.resources.release(this.buffer);
  }
}

/** A storage buffer that keeps its allocation while its contents fit. */
export class GrowingBuffer {
  buffer?: GPUBuffer;
  constructor(readonly owner: TelosDevice, readonly usage: GPUBufferUsageFlags) {}
  /** Returns true when the buffer object changed and bind groups must be rebuilt. */
  write(data: Float32Array<ArrayBuffer> | Uint32Array<ArrayBuffer>) {
    const fits = this.buffer && this.buffer.size >= data.byteLength;
    if (!fits) {
      if (this.buffer) this.owner.resources.release(this.buffer);
      this.buffer = this.owner.device.createBuffer({ size: Math.max(256, Math.ceil(data.byteLength * 1.25 / 4) * 4), usage: this.usage | GPUBufferUsage.COPY_DST });
      this.owner.resources.buffers.add(this.buffer);
    }
    if (data.byteLength) this.owner.device.queue.writeBuffer(this.buffer!, 0, data);
    return !fits;
  }
  dispose() {
    if (this.buffer) this.owner.resources.release(this.buffer);
    this.buffer = undefined;
  }
}
