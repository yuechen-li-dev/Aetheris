import { Matrix4 } from "three";
import type { TelosDevice } from "./device.js";
import type { TelosLine, NumericArray } from "./contracts.js";
import { GrowingBuffer, telosLayouts } from "./frameState.js";

const STROKE_FLOATS = 24, SEGMENT_FLOATS = 7;
/** `segments` are loose start/end pairs, for grids; otherwise the line's points form one polyline. */
export type StrokeEntry = { item: TelosLine; pipeline: GPURenderPipeline; segments?: readonly number[] };

/** Many lines, few draws: consecutive lines with the same depth behaviour go out together, in scene order. */
export class StrokeBatch {
  private entries: StrokeEntry[] = [];
  private runs: { pipeline: GPURenderPipeline; start: number; count: number }[] = [];
  private readonly segments: GrowingBuffer;
  private readonly states: GrowingBuffer;
  private group?: GPUBindGroup;
  constructor(readonly owner: TelosDevice) {
    this.segments = new GrowingBuffer(owner, GPUBufferUsage.VERTEX);
    this.states = new GrowingBuffer(owner, GPUBufferUsage.STORAGE);
  }
  get size() { return this.entries.length; }
  set(entries: StrokeEntry[], selection: readonly number[], inPlace = false) {
    const same = !inPlace && entries.length === this.entries.length &&
      entries.every((e, i) => e.item.points === this.entries[i].item.points && e.segments === this.entries[i].segments);
    this.entries = entries;
    if (!entries.length) { this.runs = []; return; }
    const pairs = entries.map(({ item, segments }) => segments ? segments.length / 6 : Math.max(0, item.points.length / 3 - 1));
    this.runs = [];
    let start = 0;
    entries.forEach(({ pipeline }, i) => {
      const last = this.runs.at(-1);
      if (last?.pipeline === pipeline) last.count += pairs[i]; else this.runs.push({ pipeline, start, count: pairs[i] });
      start += pairs[i];
    });
    if (!same) {
      const data = new Float32Array(start * SEGMENT_FLOATS), index = new Uint32Array(data.buffer);
      let at = 0;
      entries.forEach(({ item, segments }, line) => {
        const source: NumericArray = segments ?? item.points, step = segments ? 6 : 3;
        for (let k = 0; k < pairs[line]; k++) { for (let j = 0; j < 6; j++) data[at + j] = source[k * step + j]; index[at + 6] = line; at += SEGMENT_FLOATS; }
      });
      this.segments.write(data);
    }
    const identity = new Matrix4().elements, states = new Float32Array(entries.length * STROKE_FLOATS);
    entries.forEach(({ item }, i) => {
      const at = i * STROKE_FLOATS, width = item.widthPixels ?? 1;
      states.set(item.transform ?? identity, at);
      states.set(item.selected ? [...selection, 1] : (item.color ?? [0.15, 0.18, 0.16, 1]), at + 16);
      states.set([item.selected ? Math.max(3, width) : width, item.depthMode === "depth-tested" ? 0 : 0.000002, item.fadeEnds ? 1 : 0, item.visible === false ? 1 : 0], at + 20);
    });
    if (this.states.write(states) || !this.group)
      this.group = this.owner.device.createBindGroup({ label: "telos-strokes", layout: telosLayouts(this.owner).strokes, entries: [{ binding: 0, resource: { buffer: this.states.buffer! } }] });
  }
  draw(pass: GPURenderPassEncoder) {
    if (!this.runs.length) return 0;
    let draws = 0;
    pass.setBindGroup(1, this.group!);
    pass.setVertexBuffer(0, this.segments.buffer!);
    for (const { pipeline, start, count } of this.runs) if (count) { pass.setPipeline(pipeline); pass.draw(6, count, 0, start); draws++; }
    return draws;
  }
  dispose() {
    this.segments.dispose();
    this.states.dispose();
    this.entries = [];
    this.runs = [];
  }
}
