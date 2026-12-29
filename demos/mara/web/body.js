// Her skeleton: 127 joints of Meta's MHR rig, posed by named angles, turned into one matrix per joint each frame.
const mul = (a, b) => { const o = new Array(9); for (let r = 0; r < 3; r++) for (let c = 0; c < 3; c++) o[r * 3 + c] = a[r * 3] * b[c] + a[r * 3 + 1] * b[c + 3] + a[r * 3 + 2] * b[c + 6]; return o; };
const app = (a, v) => [a[0] * v[0] + a[1] * v[1] + a[2] * v[2], a[3] * v[0] + a[4] * v[1] + a[5] * v[2], a[6] * v[0] + a[7] * v[1] + a[8] * v[2]];
const flip = (a) => [a[0], a[3], a[6], a[1], a[4], a[7], a[2], a[5], a[8]];
const quat = ([x, y, z, w]) => [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w), 2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w), 2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)];
const euler = (x, y, z) => { const cx = Math.cos(x), sx = Math.sin(x), cy = Math.cos(y), sy = Math.sin(y), cz = Math.cos(z), sz = Math.sin(z); return [cy * cz, sx * sy * cz - cx * sz, cx * sy * cz + sx * sz, cy * sz, sx * sy * sz + cx * cz, cx * sy * sz - sx * cz, -sy, sx * cy, cx * cy]; };

export class Body {
  constructor(meta) {
    Object.assign(this, { m: meta, n: meta.parents.length, index: Object.fromEntries(meta.params.map((p, i) => [p, i])), pre: meta.pre.map(quat), now: new Float32Array(meta.params.length), matrices: new Float32Array(meta.parents.length * 12) });
    this.Rb = meta.Rb.flat(); this.back = flip(this.Rb); this.origin = app(this.Rb, meta.tr.map((t) => -t * meta.sc)); // page point -> rig point
    const g = this.frames(this.now); this.rest = g.map(({ r, s, t }) => ({ inv: flip(r).map((v) => v / s), t })); this.floor = this.soles(this.now); this.restBars = [["l", 74, 75], ["r", 38, 39]].flatMap(([, c, u]) => { const p = (j) => meta.joints[j], x = Math.sign(p(u)[0]), up = p(u), el = p(u + 1), n = [x * 5, 141.5, -1.5]; return [{ a: n, b: [up[0], up[1] - .5, up[2]], r: 5, ja: meta.seat, jb: u }, { a: up, b: el, r: 5.3, ja: u, jb: u }]; }); this.update(this.now);
  }
  frames(p) {
    const m = this.m, e = m.eul.map((v) => v.slice()), o = m.offsets.map((v) => v.slice()); m.rows.forEach((row, k) => { const c = row % 7, j = (row - c) / 7, v = m.vals[k] * p[m.cols[k]]; if (c < 3) o[j][c] += v; else if (c < 6) e[j][c - 3] += v; });
    const out = []; for (let j = 0; j < this.n; j++) { const l = mul(this.pre[j], euler(...e[j])), a = out[m.parents[j]]; if (!a) out.push({ r: l, s: m.scale[j], t: o[j] }); else { const d = app(a.r, o[j]); out.push({ r: mul(a.r, l), s: a.s * m.scale[j], t: a.t.map((v, i) => v + a.s * d[i]) }); } } return out;
  }
  /** Joint movement from the fitted pose, in the page's own axes: p -> d p + t. */
  joint(g, j) {
    const { r, s, t } = g[j], q = this.rest[j], D = mul(r.map((v) => v * s), q.inv), k = app(D, q.t), h = app(D, this.origin), m = this.m, w = app(this.back, h.map((v, i) => (v + t[i] - k[i]) / m.sc));
    return { d: mul(mul(this.back, D), this.Rb), t: w.map((v, i) => v + m.tr[i]) };
  }
  /** Collarbone-to-shoulder and shoulder-to-elbow bars, seen from the chest. Rest positions come from the rig itself. */
  bars() {
    const at = (j, p) => { const x = this.J[j]; return app(x.d, p).map((v, i) => v + x.t[i]); }, s = this.J[this.m.seat], back = (p) => app(flip(s.d), p.map((v, i) => v - s.t[i]));
    return this.restBars.map(({ a, b, r, ja, jb }) => ({ a: back(at(ja, a)), b: back(at(jb, b)), r }));
  }
  soles(p) { const g = this.frames(p); return Math.min(...this.m.sole.map(([v, j]) => { const x = this.joint(g, j); return app(x.d, v)[1] + x.t[1]; })); }
  /** Pose her, standing on the floor. */
  update(p) {
    const g = this.frames(p), J = g.map((_, j) => this.joint(g, j)), low = Math.min(...this.m.sole.map(([v, j]) => app(J[j].d, v)[1] + J[j].t[1])), up = this.floor - low;
    J.forEach(({ d, t }, j) => { for (let r = 0; r < 3; r++) { this.matrices.set([d[r * 3], d[r * 3 + 1], d[r * 3 + 2], t[r] + (r === 1 ? up : 0)], j * 12 + r * 4); } });
    this.J = J; const s = J[this.m.seat]; this.seat = { d: s.d, t: [s.t[0], s.t[1] + up, s.t[2]] }; return this.seat;
  }
}
