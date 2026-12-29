import { Box3, Matrix4, ShapeUtils, Vector2, Vector3 } from "three";
import { materialFromAppearance } from "./adapters.js";
import { toolAccessScene, type ToolCheck } from "./toolAccessView.js";
import type { NumericArray, TelosLine, TelosMesh, TelosScene } from "./contracts.js";

type Axis = 0 | 1 | 2;
export interface AssemblySupportCheck {
  readonly removed?: string | null; readonly status: "Clear" | "Blocked" | "Unresolved";
  readonly part: string; readonly supports: readonly string[]; readonly marginMm?: number | null;
  readonly message: string;
}
export interface RemovalPlan {
  readonly support?: {
    readonly gravity?: string | null; readonly states: readonly AssemblySupportCheck[];
    readonly failure?: AssemblySupportCheck | null;
  } | null;
  readonly orderChanges?: readonly {
    readonly movedFirst: string; readonly deferred: string; readonly reason: string;
    readonly previousCheck?: ToolCheck | null;
  }[];
  readonly toolChecks?: readonly ToolCheck[];
  readonly status: "Complete" | "Blocked" | "Unresolved";
  readonly base: string;
  readonly message: string;
  readonly steps: readonly { id: string; path: string; direction: string; offsetMm: readonly number[] }[];
}
/** Fractions of the displayed extent. Always applied to the original (or posed) scene. */
export type ModelView =
  | { mode: "tool"; axis: "auto"; amount: number; check: ToolCheck }
  | { mode: "sequence"; axis: "auto"; amount: number; plan: RemovalPlan }
  | { mode: "section"; axis: Axis; amount: number; flip: boolean }
  | { mode: "explode"; axis: Axis | "auto"; amount: number };

const matrix = (m?: NumericArray) => m ? new Matrix4().fromArray(m) : new Matrix4();
const center = (box: Box3) => box.getCenter(new Vector3());
const size = (box: Box3) => box.getSize(new Vector3());
const xyz = [0, 1, 2] as const;

function explode(boxes: Map<string, Box3>, bounds: Box3, view: Extract<ModelView, { mode: "explode" }>) {
  const offsets = new Map<string, Vector3>();
  if (boxes.size < 2) return offsets;
  const extent = size(bounds);
  const spread = Math.max(...extent.toArray()) * view.amount;
  const origin = center(bounds);
  // Separate layers along the thin axis. Off-axis stations fan out radially.
  // Explicit X/Y/Z instead makes a straight stack, including coincident centers.
  const axis = view.axis === "auto" ? xyz.reduce((a, b) => extent.getComponent(a) <= extent.getComponent(b) ? a : b) : view.axis;
  const entries = [...boxes].map(([id, box]) => {
    const radial = center(box).sub(origin);
    const depth = radial.getComponent(axis);
    radial.setComponent(axis, 0);
    return { id, radial, depth, diameter: size(box).length() };
  });
  const stack = entries.filter(e => view.axis !== "auto" || e.radial.length() < extent.length() * 0.04)
    .sort((a, b) => a.depth - b.depth || b.diameter - a.diameter || a.id.localeCompare(b.id));
  stack.forEach(({ id }, i) => offsets.set(id, new Vector3().setComponent(axis,
    spread * (i - (stack.length - 1) / 2) * 2 / Math.max(1, stack.length - 1))));
  // At a shared off-axis station, draw pins clear of the bores they occupy.
  const stations = new Map<string, typeof entries>();
  for (const e of entries) if (!offsets.has(e.id)) {
    const key = e.radial.toArray().map(n => Math.round(100 * n / (extent.length() || 1))).join(",");
    const group = stations.get(key) ?? [];
    group.push(e);
    stations.set(key, group);
  }
  for (const group of stations.values()) {
    group.sort((a, b) => a.depth - b.depth || a.diameter - b.diameter || a.id.localeCompare(b.id));
    group.forEach(({ id, radial }, i) => {
      const layer = group.length === 1 ? 0 : i / (group.length - 1) - 0.5;
      offsets.set(id, radial.normalize().multiplyScalar(spread * 0.65).setComponent(axis, spread * layer * 0.72));
    });
  }
  return offsets;
}

type Segment = [Vector3, Vector3];
type Vertex = { p: Vector3; n: Vector3; d: number };
function intersection(a: Vertex, b: Vertex): Vertex {
  const t = a.d / (a.d - b.d);
  return { p: a.p.clone().lerp(b.p, t), n: a.n.clone().lerp(b.n, t).normalize(), d: 0 };
}

/** Clip tessellated faces in world space. Collect sections across face patches per occurrence. */
function slice(mesh: TelosMesh, distance: (p: Vector3) => number, segments: Segment[]): TelosMesh | null {
  const { positions, normals, indices } = mesh.definition;
  const world = matrix(mesh.transform);
  const vertices: Vertex[] = [];
  for (let i = 0; i < positions.length; i += 3) {
    const p = new Vector3().fromArray(positions, i).applyMatrix4(world);
    const n = new Vector3().fromArray(normals, i).transformDirection(world);
    vertices.push({ p, n, d: distance(p) });
  }
  const points: number[] = [], directions: number[] = [], triangles: number[] = [];
  for (let i = 0; i < indices.length; i += 3) {
    const tri = [vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]]];
    const polygon: Vertex[] = [], cuts: Vector3[] = [];
    for (let j = 0; j < 3; j++) {
      const a = tri[j], b = tri[(j + 1) % 3];
      if (a.d < 0) polygon.push(a);
      if ((a.d < 0) !== (b.d < 0)) {
        const hit = intersection(a, b);
        polygon.push(hit);
        cuts.push(hit.p);
      }
    }
    if (cuts.length === 2) segments.push([cuts[0], cuts[1]]);
    const base = points.length / 3;
    for (const v of polygon) { points.push(v.p.x, v.p.y, v.p.z); directions.push(v.n.x, v.n.y, v.n.z); }
    for (let j = 2; j < polygon.length; j++) triangles.push(base, base + j - 1, base + j);
  }
  return triangles.length ? { ...mesh, pickable: false, transform: undefined, triangleRange: undefined,
    // A world cut can pass through different places on instances of one definition.
    definition: { id: JSON.stringify(["cut", mesh.identity.occurrenceId, mesh.definition.id]),
      positions: points, normals: directions, indices: triangles } } : null;
}

function contains(loop: Vector2[], p: Vector2) {
  let inside = false;
  for (let i = 0, j = loop.length - 1; i < loop.length; j = i++) {
    const a = loop[i], b = loop[j];
    if ((a.y > p.y) !== (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
  }
  return inside;
}

/** Weld only within one instance. Never close a broken chain across missing faces. */
function caps(id: string, segments: Segment[], axis: Axis, offset: number, sign: number, tolerance: number, outlines: TelosLine[]): TelosMesh | null {
  const u = (axis + 1) % 3, v = (axis + 2) % 3;
  const nodes = new Map<string, { p: Vector2; links: Set<string> }>();
  function node(p: Vector3) {
    const point = new Vector2(p.getComponent(u), p.getComponent(v));
    const key = Math.round(point.x / tolerance) + "/" + Math.round(point.y / tolerance);
    if (!nodes.has(key)) nodes.set(key, { p: point, links: new Set() });
    return key;
  }
  for (const [a, b] of segments) {
    const i = node(a), j = node(b);
    if (i === j) continue;
    nodes.get(i)!.links.add(j);
    nodes.get(j)!.links.add(i);
  }
  const loops: Vector2[][] = [], seen = new Set<string>();
  for (const [start, vertex] of nodes) {
    if (seen.has(start) || !vertex.links.size) continue;
    const loop: Vector2[] = [];
    let key = start, previous = "";
    while (!seen.has(key)) {
      seen.add(key);
      const { p, links } = nodes.get(key)!;
      if (links.size !== 2) return null; // no invented material across open or branching contours
      loop.push(p);
      const [a, b] = links;
      [key, previous] = [a === previous ? b : a, key];
    }
    if (key !== start) return null;
    if (loop.length >= 3 && Math.abs(ShapeUtils.area(loop)) > tolerance * tolerance) loops.push(loop);
  }
  const depth = loops.map(loop => loops.filter(other => other !== loop && contains(other, loop[0])).length);
  const positions: number[] = [], normals: number[] = [], indices: number[] = [];
  const normal = new Vector3().setComponent(axis, sign);
  for (const [i, loop] of loops.entries()) {
    const points: number[] = [];
    for (const p of [...loop, loop[0]]) {
      const q = new Vector3().setComponent(axis, offset).setComponent(u, p.x).setComponent(v, p.y);
      points.push(q.x, q.y, q.z);
    }
    outlines.push({ id: id + ":section:" + i, identity: { occurrenceId: id }, points, widthPixels: 1.2,
      depthMode: "depth-biased", color: [0.16, 0.095, 0.035, 1], pickable: false });
  }
  loops.forEach((outer, i) => {
    if (depth[i] % 2) return;
    const holes = loops.filter((hole, j) => depth[j] === depth[i] + 1 && contains(outer, hole[0]));
    const base = positions.length / 3, points = outer.concat(...holes);
    for (const p of points) {
      const q = new Vector3().setComponent(axis, offset).setComponent(u, p.x).setComponent(v, p.y);
      positions.push(q.x, q.y, q.z);
      normals.push(normal.x, normal.y, normal.z);
    }
    for (const [a, b, c] of ShapeUtils.triangulateShape(outer, holes)) {
      const ccw = ShapeUtils.area([points[a], points[b], points[c]]) > 0;
      indices.push(base + a, base + (ccw === (sign > 0) ? b : c), base + (ccw === (sign > 0) ? c : b));
    }
  });
  return indices.length ? { identity: { occurrenceId: id }, pickable: false, unlit: true,
    definition: { id: id + ":section", positions, normals, indices },
    material: materialFromAppearance({ color: "#efa738" }) } : null;
}

function clipLine(line: TelosLine, distance: (p: Vector3) => number) {
  const world = matrix(line.transform), pieces: TelosLine[] = [];
  let prior: Vector3 | undefined, points: number[] = [];
  const flush = () => {
    if (points.length >= 6) pieces.push({ ...line, id: line.id + ":cut:" + pieces.length, transform: undefined, points, pickable: false });
    points = [];
  };
  for (let i = 0; i < line.points.length; i += 3) {
    const p = new Vector3().fromArray(line.points, i).applyMatrix4(world);
    if (prior && (distance(prior) < 0) !== (distance(p) < 0)) {
      const q = prior.clone().lerp(p, distance(prior) / (distance(prior) - distance(p)));
      points.push(q.x, q.y, q.z);
      if (distance(p) >= 0) flush();
    }
    if (distance(p) < 0) points.push(p.x, p.y, p.z);
    prior = p;
  }
  flush();
  return pieces;
}

export function modelViewScene(scene: TelosScene, view?: ModelView | null): TelosScene {
  if (!view) return scene;
  const solids = [...scene.meshes, ...scene.fields.flatMap(f => f.fallback ? [f.fallback] : [])]
    .filter(m => !m.overlay && !m.identity.overlayId && m.visible !== false);
  const lines = scene.lines.filter(l => !l.overlay && !l.identity.overlayId && l.identity.edgeId !== undefined);
  if (view.mode === "tool") return toolAccessScene(solids, lines, view.check, view.amount);
  const boxes = new Map<string, Box3>(), bounds = new Box3();
  if (view.mode !== "sequence") for (const m of solids) {
    const id = m.identity.occurrenceId, box = boxes.get(id) ?? new Box3();
    const world = matrix(m.transform), p = new Vector3(), values = m.definition.positions;
    for (let i = 0; i < values.length; i += 3) box.expandByPoint(p.fromArray(values, i).applyMatrix4(world));
    boxes.set(id, box);
    bounds.union(box);
  }
  if (view.mode !== "sequence" && bounds.isEmpty()) return { meshes: [], lines: [], fields: [] };
  if (view.mode === "explode" || view.mode === "sequence") {
    const offsets = view.mode === "explode" ? explode(boxes, bounds, view) : new Map<string, Vector3>();
    if (view.mode === "sequence") {
      const steps = view.plan.steps;
      if (view.plan.status !== "Complete") return scene;
      steps.forEach((step, index) => {
        const progress = Math.max(0, Math.min(1, view.amount * steps.length - index));
        offsets.set(step.id, new Vector3().fromArray(step.offsetMm).multiplyScalar(progress));
      });
    }
    const move = <T extends TelosLine | TelosMesh>(item: T) => {
      const offset = offsets.get(item.identity.occurrenceId);
      const transform = matrix(item.transform);
      if (offset) transform.premultiply(new Matrix4().makeTranslation(offset));
      return { ...item, transform: transform.elements, pickable: false };
    };
    return { meshes: solids.map(move), lines: lines.map(move), fields: [] };
  }
  const { axis, flip, amount } = view, sign = flip ? -1 : 1;
  const offset = bounds.min.getComponent(axis) + size(bounds).getComponent(axis) * amount;
  const distance = (p: Vector3) => sign * (p.getComponent(axis) - offset);
  const segments = new Map<string, Segment[]>(), meshes: TelosMesh[] = [];
  const outlines: TelosLine[] = [];
  for (const m of solids) {
    const id = m.identity.occurrenceId, cuts = segments.get(id) ?? [];
    const clipped = slice(m, distance, cuts);
    if (clipped) meshes.push(clipped);
    segments.set(id, cuts);
  }
  for (const [id, cuts] of segments) {
    const cap = caps(id, cuts, axis, offset, sign, size(boxes.get(id)!).length() * 1e-6 || 1e-9, outlines);
    if (cap) meshes.push(cap);
  }
  return { meshes, lines: [...lines.flatMap(line => clipLine(line, distance)), ...outlines], fields: [] };
}
