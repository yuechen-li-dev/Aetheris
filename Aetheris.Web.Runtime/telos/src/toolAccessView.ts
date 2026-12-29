import type { TelosLine, TelosMesh, TelosScene } from "./contracts.js";

export interface ToolCheck {
  readonly decision?: {
    readonly inventory: string; readonly selectedIndex?: number | null;
    readonly alternatives: readonly {
      readonly name: string; readonly kind: string; readonly startDeg?: number | null;
      readonly status: "Clear" | "Blocked" | "Unresolved"; readonly phase: string;
      readonly obstacle?: string | null; readonly radialGapMm?: number | null; readonly reason: string;
    }[];
  } | null;
  readonly part: string;
  readonly tool: string;
  readonly status: "Clear" | "Blocked" | "Unresolved";
  readonly message: string;
  readonly witness?: {
    readonly id: string; readonly obstacleId?: string | null; readonly removedIds: readonly string[];
    readonly centerMm: readonly number[]; readonly direction: string;
    readonly dimensions: { readonly outerDiameter: number; readonly engagement: number;
      readonly handleLength: number; readonly handleWidth: number; readonly thickness: number;
      readonly start: number; readonly swing: number };
  } | null;
}

/** Show the compiler's tool frame at the checked step. The slider is an
 * inspection aid; admission never depends on samples in this view. */
export function toolAccessScene(meshes: TelosMesh[], lines: TelosLine[], check: ToolCheck, fraction: number): TelosScene {
  const w = check.witness;
  if (!w) return { meshes, lines, fields: [] };
  const removed = new Set(w.removedIds);
  const color = check.status === "Blocked" ? [1, 0.13, 0.04] : [0.04, 0.86, 0.62];
  const visible = (m: TelosLine | TelosMesh) => !removed.has(m.identity.occurrenceId);
  const scene: TelosScene = { fields: [], lines: lines.filter(visible), meshes: meshes.filter(visible).map(m => ({
    ...m, pickable: false, material: check.status === "Blocked" && m.identity.occurrenceId === w.obstacleId
      ? { ...m.material, baseColor: color } : m.material
  })) };
  const d = w.dimensions;
  const axis = "XYZ".indexOf(w.direction[1]), sign = w.direction[0] === "+" ? 1 : -1;
  const wrench = check.tool === "BoxWrench";
  const radius = d.outerDiameter / 2;
  const bottom = -d.engagement, top = wrench ? bottom + d.thickness : d.outerDiameter;
  const start = d.start * Math.PI / 180, turn = d.swing * Math.PI / 180;
  const angle = start + turn * fraction;
  const guides: TelosLine[] = [];
  function point(x: number, y: number, z: number) {
    const p = [...w!.centerMm];
    p[(axis+1)%3] += x;
    p[(axis+2)%3] += sign*y;
    p[axis] += sign*z;
    return p;
  }
  function curve(n: number, sample: (u: number) => number[], guide = false) {
    const points = Array.from({length:n+1}, (_,i) => sample(i/n)).flat();
    guides.push({ id: w!.id + ":tool:" + guides.length, identity: { occurrenceId: w!.id }, points,
      widthPixels: guide ? 1.5 : 2.5, depthMode: "always-on-top", includeInFit: true, pickable: false,
      color: guide ? [1,0.59,0.04,1] : [...color,1] });
  }
  for (const z of [bottom,top])
    curve(64, u => point(radius*Math.cos(2*Math.PI*u),radius*Math.sin(2*Math.PI*u),z));
  for (let i=0;i<4;i++)
    curve(1,u => point(radius*Math.cos(i*Math.PI/2),radius*Math.sin(i*Math.PI/2),bottom+u*(top-bottom)));
  if (wrench) {
    const half = d.handleWidth/2, reach = d.handleLength;
    const local = (x: number, y: number, z: number) =>
      point(x*Math.cos(angle)-y*Math.sin(angle), x*Math.sin(angle)+y*Math.cos(angle), z);
    const r = reach+half;
    curve(64,u => point(r*Math.cos(start+turn*u),r*Math.sin(start+turn*u),top),true);
    for (const a of [start,start+turn])
      curve(1,u => point(r*u*Math.cos(a),r*u*Math.sin(a),top),true);
    for (const z of [bottom,top]) {
      const neck = Math.sqrt(radius*radius-half*half);
      for (const side of [-1,1]) curve(1,u => local(neck+(reach-neck)*u,side*half,z));
      curve(24,u => local(reach+half*Math.sin(Math.PI*u),half*Math.cos(Math.PI*u),z));
    }
    for (const side of [-1,1]) curve(1,u => local(reach,side*half,bottom+u*d.thickness));
  }
  return { ...scene, lines: [...scene.lines, ...guides] };
}
