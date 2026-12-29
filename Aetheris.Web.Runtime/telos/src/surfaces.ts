import { Matrix4 } from "three";
import type { TelosDevice } from "./device.js";
import type { TelosGeometry, TelosMesh, NumericArray } from "./contracts.js";
import { GrowingBuffer, telosLayouts } from "./frameState.js";

export type Bounds = { center: [number, number, number]; extent: [number, number, number] };
export type GeometryBuffers = {
  definition: TelosGeometry;
  stride?: number;
  positions: GPUBuffer;
  normals: GPUBuffer;
  indices: GPUBuffer;
  count: number;
  bounds?: Bounds;
};
export type SurfaceDraw = {
  item: TelosMesh;
  pipeline: GPURenderPipeline;
  geometry: GeometryBuffers;
  count: number;
  first: number;
};
type Run = { draw: SurfaceDraw; members: number[]; start: number; visible: number };
const SURFACE_FLOATS = 40;

/** Local box of a definition. Undefined when it has no finite extent, which disables culling for it. */
export function geometryBounds(definition: TelosGeometry): Bounds | undefined {
  const prism = definition.residentPrism;
  // A resident prism's own positions getter would expand its CPU mesh.
  const p: NumericArray = prism ? prism.positions : definition.positions;
  const min = [Infinity, Infinity, Infinity], max = [-Infinity, -Infinity, -Infinity];
  for (let i = 0; i + 2 < p.length; i += 3) for (let k = 0; k < 3; k++) {
    if (p[i + k] < min[k]) min[k] = p[i + k];
    if (p[i + k] > max[k]) max[k] = p[i + k];
  }
  if (prism) { min[2] = Math.min(min[2], prism.topZ); max[2] = Math.max(max[2], prism.topZ); }
  if (![...min, ...max].every(Number.isFinite)) return;
  return { center: [0, 1, 2].map((k) => (min[k] + max[k]) / 2) as Bounds["center"], extent: [0, 1, 2].map((k) => (max[k] - min[k]) / 2) as Bounds["extent"] };
}
export function worldBounds(local: Bounds, m: NumericArray): Bounds {
  const at = (k: number) => m[k] * local.center[0] + m[4 + k] * local.center[1] + m[8 + k] * local.center[2] + m[12 + k];
  const reach = (k: number) => Math.abs(m[k]) * local.extent[0] + Math.abs(m[4 + k]) * local.extent[1] + Math.abs(m[8 + k]) * local.extent[2];
  return { center: [at(0), at(1), at(2)], extent: [reach(0), reach(1), reach(2)] };
}
/** Six planes (a, b, c, d) of a [0,1]-depth clip matrix; a point is inside when every plane is non-negative. */
export function frustumPlanes(e: NumericArray): number[][] {
  const row = (k: number) => [e[k], e[4 + k], e[8 + k], e[12 + k]];
  const [x, y, z, w] = [row(0), row(1), row(2), row(3)];
  const add = (a: number[], b: number[], s: number) => a.map((v, i) => v + s * b[i]);
  return [add(w, x, 1), add(w, x, -1), add(w, y, 1), add(w, y, -1), z, add(w, z, -1)];
}
/** Conservative: a box is dropped only when it lies wholly outside one plane. */
export function outsideFrustum(planes: number[][], { center, extent }: Bounds) {
  for (const [a, b, c, d] of planes) if (a * center[0] + b * center[1] + c * center[2] + d
    + Math.abs(a) * extent[0] + Math.abs(b) * extent[1] + Math.abs(c) * extent[2] < 0) return true;
  return false;
}

/** All mesh occurrences of a scene. Opaque occurrences of one definition share a draw; translucent ones are
 * sorted back to front and overlays keep their scene order. */
export class SurfaceBatches {
  draws: SurfaceDraw[] = [];
  instances = 0;
  culled = 0;
  /** World boxes by draw; undefined entries are never culled. */
  bounds: (Bounds | undefined)[] = [];
  private opaque: Run[] = [];
  private single: { translucent: Run[]; overlay: Run[] } = { translucent: [], overlay: [] };
  private casterRuns: Run[] = [];
  private readonly records: GrowingBuffer;
  private readonly drawn: GrowingBuffer;
  private readonly casters: GrowingBuffer;
  private group?: GPUBindGroup;
  private casterGroup?: GPUBindGroup;
  private key: number[] = [];
  private normals = new WeakMap<object, Float32Array>();
  constructor(readonly owner: TelosDevice) {
    [this.records, this.drawn, this.casters] = [0, 0, 0].map(() => new GrowingBuffer(owner, GPUBufferUsage.STORAGE));
  }
  set(draws: SurfaceDraw[], color: (item: TelosMesh) => readonly number[]) {
    this.draws = draws;
    this.key = [];
    const opaque = new Map<string, Run>(), single = { translucent: [] as Run[], overlay: [] as Run[] };
    const ids = new Map<object, number>();
    const id = (value: object) => ids.get(value) ?? (ids.set(value, ids.size), ids.size - 1);
    const model = new Matrix4(), identity = new Matrix4().elements;
    this.bounds = draws.map((draw, slot) => {
      const { item } = draw, matrix = item.transform ?? identity;
      if (item.visible !== false) {
        if (item.overlay) single.overlay.push({ draw, members: [slot], start: 0, visible: 1 });
        else if (item.material.opacity < 1) single.translucent.push({ draw, members: [slot], start: 0, visible: 1 });
        else {
          const key = `${id(draw.geometry)}/${id(draw.pipeline)}/${draw.first}/${draw.count}`;
          const run = opaque.get(key);
          if (run) run.members.push(slot); else opaque.set(key, { draw, members: [slot], start: 0, visible: 0 });
        }
      }
      return draw.geometry.bounds && worldBounds(draw.geometry.bounds, matrix);
    });
    const data = new Float32Array(draws.length * SURFACE_FLOATS);
    draws.forEach(({ item }, slot) => {
      const at = slot * SURFACE_FLOATS, transform = item.transform ?? identity;
      let normal = this.normals.get(transform);
      // Callers replace transforms rather than editing them, but a changed array must never keep a stale normal matrix.
      if (!normal || normal.some((v, i) => i >= 16 && v !== Math.fround(transform[i - 16]))) {
        normal = new Float32Array(32);
        normal.set(model.fromArray(transform as number[]).invert().transpose().elements);
        normal.set(transform, 16);
        this.normals.set(transform, normal);
      }
      data.set(normal.subarray(16), at);
      data.set(normal.subarray(0, 16), at + 16);
      data.set(color(item), at + 32);
      data.set([item.material.roughness, item.material.metallic, item.unlit ? 1 : 0, 0], at + 36);
    });
    this.opaque = [...opaque.values()];
    this.single = single;
    this.casterRuns = this.opaque.map((run) => ({ ...run }));
    const order: number[] = [];
    for (const run of this.casterRuns) { run.start = order.length; run.visible = run.members.length; order.push(...run.members); }
    const moved = [this.records.write(data), this.casters.write(new Uint32Array(order))];
    if (!this.drawn.buffer) this.drawn.write(new Uint32Array(1));
    if (moved.includes(true) || !this.group) this.bind();
  }
  private bind() {
    const { surfaces } = telosLayouts(this.owner);
    [this.group, this.casterGroup] = [this.drawn, this.casters].map((list) => this.owner.device.createBindGroup({ label: "telos-surfaces", layout: surfaces, entries: [
      { binding: 0, resource: { buffer: this.records.buffer! } }, { binding: 1, resource: { buffer: list.buffer! } }] }));
  }
  /** Choose what this view draws. Repeated calls with an unchanged view and scene cost nothing. */
  view(projection: Matrix4, eye: { x: number; y: number; z: number }) {
    const key = [...projection.elements, eye.x, eye.y, eye.z];
    if (key.length === this.key.length && key.every((v, i) => v === this.key[i])) return;
    this.key = key;
    const planes = frustumPlanes(projection.elements), order: number[] = [];
    this.culled = 0;
    const keep = (slot: number) => { const box = this.bounds[slot]; if (box && outsideFrustum(planes, box)) { this.culled++; return false; } return true; };
    for (const run of this.opaque) {
      run.start = order.length;
      for (const slot of run.members) if (keep(slot)) order.push(slot);
      run.visible = order.length - run.start;
    }
    const distance = (run: Run) => { const m = run.draw.item.transform; return ((m?.[12] ?? 0) - eye.x) ** 2 + ((m?.[13] ?? 0) - eye.y) ** 2 + ((m?.[14] ?? 0) - eye.z) ** 2; };
    this.single.translucent.sort((a, b) => distance(b) - distance(a));
    for (const run of this.single.translucent) { run.start = order.length; run.visible = keep(run.members[0]) ? 1 : 0; if (run.visible) order.push(run.members[0]); }
    for (const run of this.single.overlay) { run.start = order.length; order.push(run.members[0]); }
    this.instances = order.length;
    if (order.length && this.drawn.write(new Uint32Array(order))) this.bind();
  }
  private encode(pass: GPURenderPassEncoder, runs: Run[], group: GPUBindGroup | undefined, pipeline?: GPURenderPipeline) {
    let draws = 0, current: GPURenderPipeline | undefined;
    if (!runs.length || !group) return draws;
    pass.setBindGroup(1, group);
    for (const { draw, start, visible } of runs) {
      if (!visible) continue;
      const next = pipeline ?? draw.pipeline, { geometry } = draw, stride = geometry.stride ?? 0;
      if (next !== current) pass.setPipeline(current = next);
      pass.setVertexBuffer(0, geometry.positions);
      pass.setVertexBuffer(1, geometry.normals, stride);
      pass.setIndexBuffer(geometry.indices, "uint32", 2 * stride);
      pass.drawIndexed(draw.count, visible, draw.first, 0, start);
      draws++;
    }
    return draws;
  }
  drawOpaque(pass: GPURenderPassEncoder) { return this.encode(pass, this.opaque, this.group); }
  drawTranslucent(pass: GPURenderPassEncoder) { return this.encode(pass, this.single.translucent, this.group); }
  drawOverlay(pass: GPURenderPassEncoder) { return this.encode(pass, this.single.overlay, this.group); }
  /** Every opaque occurrence, on or off screen: what is behind the camera still casts. */
  drawCasters(pass: GPURenderPassEncoder, pipeline: GPURenderPipeline) { return this.encode(pass, this.casterRuns, this.casterGroup, pipeline); }
  /** Boxes that cast and receive shadows. */
  solidBounds() { return this.bounds.filter((box, i) => box && !this.draws[i].item.overlay && this.draws[i].item.visible !== false) as Bounds[]; }
  dispose() {
    for (const buffer of [this.records, this.drawn, this.casters]) buffer.dispose();
    this.draws = [];
  }
}
