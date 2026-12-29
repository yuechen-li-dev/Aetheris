import { Matrix4, Vector3, WebGPUCoordinateSystem } from "three";
import type { TelosDevice } from "./device.js";
import type { TelosPresentation } from "./presentation.js";
import type { TelosShadowState } from "./frameState.js";
import type { Bounds } from "./surfaces.js";

/** Aim an orthographic light at everything that casts. The box snaps to whole texels so edges do not crawl as parts move. */
export function shadowView(bounds: readonly Bounds[], light: readonly number[], resolution: number, strength = 1, softness = 1): TelosShadowState | undefined {
  const toLight = new Vector3(...(light as [number, number, number]));
  if (!bounds.length || !(toLight.lengthSq() > 0)) return;
  toLight.normalize();
  const up = Math.abs(toLight.y) > 0.95 ? new Vector3(1, 0, 0) : new Vector3(0, 1, 0);
  const view = new Matrix4().lookAt(toLight, new Vector3(), up).invert(), e = view.elements;
  const min = [Infinity, Infinity, Infinity], max = [-Infinity, -Infinity, -Infinity];
  for (const { center: c, extent: x } of bounds) for (let k = 0; k < 3; k++) {
    const at = e[k] * c[0] + e[4 + k] * c[1] + e[8 + k] * c[2];
    const reach = Math.abs(e[k]) * x[0] + Math.abs(e[4 + k]) * x[1] + Math.abs(e[8 + k]) * x[2];
    min[k] = Math.min(min[k], at - reach); max[k] = Math.max(max[k], at + reach);
  }
  if (![...min, ...max].every(Number.isFinite)) return;
  const border = 4, side = Math.max(max[0] - min[0], max[1] - min[1], 1e-6) * resolution / (resolution - 2 * border), texel = side / resolution;
  const cx = Math.round((min[0] + max[0]) / 2 / texel) * texel, cy = Math.round((min[1] + max[1]) / 2 / texel) * texel;
  const margin = Math.max((max[2] - min[2]) * 0.01, texel * 4), near = -max[2] - margin, far = -min[2] + margin;
  const matrix = new Matrix4().makeOrthographic(cx - side / 2, cx + side / 2, cy + side / 2, cy - side / 2, near, far, WebGPUCoordinateSystem).multiply(view);
  return { matrix, strength, offset: texel * 1.5, radius: softness, bias: texel * 0.75 / (far - near) };
}

/** The key light's depth map. A one-texel stand-in keeps the frame bind group valid while shadows are off. */
export class TelosShadows {
  readonly sampler: GPUSampler;
  readonly blank: GPUTextureView;
  private readonly blankTexture: GPUTexture;
  private map?: GPUTexture;
  private mapView?: GPUTextureView;
  state?: TelosShadowState;
  constructor(readonly owner: TelosDevice) {
    this.sampler = owner.device.createSampler({ label: "telos-shadow", compare: "less-equal", magFilter: "linear", minFilter: "linear" });
    this.blankTexture = owner.resources.texture({ label: "telos-shadow-off", size: [1, 1], format: "depth32float", usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.RENDER_ATTACHMENT });
    this.blank = this.blankTexture.createView();
  }
  get view() { return this.state && this.mapView ? this.mapView : this.blank; }
  aim(bounds: readonly Bounds[], presentation?: TelosPresentation) {
    const wanted = presentation?.shadows;
    const size = Math.min(wanted?.resolution ?? 2048, this.owner.device.limits.maxTextureDimension2D);
    this.state = wanted && wanted.strength > 0 ? shadowView(bounds, presentation.lighting.key, size, Math.min(1, wanted.strength), wanted.softness ?? 1) : undefined;
    if (!this.state || this.map?.width === size) return;
    if (this.map) this.owner.resources.release(this.map);
    this.map = this.owner.resources.texture({ label: "telos-shadow", size: [size, size], format: "depth32float", usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.RENDER_ATTACHMENT });
    this.mapView = this.map.createView();
  }
  pass(encoder: GPUCommandEncoder, clear: boolean) {
    return encoder.beginRenderPass({ label: "Shadow", colorAttachments: [], depthStencilAttachment: {
      view: this.mapView!, depthClearValue: 1, depthLoadOp: clear ? "clear" : "load", depthStoreOp: "store" } });
  }
  dispose() {
    this.owner.resources.release(this.blankTexture);
    if (this.map) this.owner.resources.release(this.map);
  }
}
