// Moves the long style's locks: each spine is a short chain that is pulled back to its combed shape,
// firmly at the root and loosely at the tip, keeps its length, and stays out of the head and shoulders.
const NECK = [0, 150, -1], BODY = [{ c: [0, 162, 2], r: [7.2, 9.6, 9.1], head: 1 }, { c: [0, 151, .4], r: [5.2, 9, 5.2], head: .5 }];
export class Locks {
  constructor(rest, count, points, t, torso) {
    Object.assign(this, { rest, count, points, t, torso, last: 0, ready: false }); const n = count * points;
    this.offset = new Float32Array(n * 4); this.goal = new Float32Array(n * 3); this.now = new Float32Array(n * 3); this.was = new Float32Array(n * 3);
    this.hold = t.map((u) => .55 * (1 - u) ** 3 + .016); this.weight = t.map((u) => u ** 1.3); this.length = new Float32Array(n);
    for (let i = 0; i < n; i++) if (i % points) this.length[i] = Math.hypot(rest[i * 4] - rest[i * 4 - 4], rest[i * 4 + 1] - rest[i * 4 - 3], rest[i * 4 + 2] - rest[i * 4 - 2]);
    this.phase = Array.from({ length: count }, (_, l) => l * 2.399);
  }
  turn(x, y, z, s, out, o) {
    const u = Math.max(0, Math.min(1, (y - 1.1 * Math.max(0, Math.abs(x) - 5.5) - 143.5) / 11.5)), w = u * u * (3 - 2 * u), r = s.roll * w, p = s.pitch * w, a = s.yaw * w; x -= NECK[0]; y -= NECK[1]; z -= NECK[2];
    const x1 = Math.cos(r) * x - Math.sin(r) * y, y1 = Math.sin(r) * x + Math.cos(r) * y, y2 = Math.cos(p) * y1 - Math.sin(p) * z, z2 = Math.sin(p) * y1 + Math.cos(p) * z;
    out[o] = Math.cos(a) * x1 + Math.sin(a) * z2 + NECK[0]; out[o + 1] = y2 + NECK[1]; out[o + 2] = -Math.sin(a) * x1 + Math.cos(a) * z2 + NECK[2];
  }
  /** Her shoulders and chest: how far the body reaches from its own axis, by height and direction. */
  reach(x, y, z) {
    const b = this.torso, v = Math.max(0, Math.min(b.rows - 1.001, (y - b.y0) / b.dy)), u = (Math.atan2(x, z - b.z) / (2 * Math.PI) + .5) * (b.cols - 1), i = Math.floor(v), j = Math.min(b.cols - 2, Math.floor(u)), f = v - i, g = u - j, o = i * b.cols + j;
    return (b.r[o] * (1 - g) + b.r[o + 1] * g) * (1 - f) + (b.r[o + b.cols] * (1 - g) + b.r[o + b.cols + 1] * g) * f;
  }
  step(state, time) {
    const { count: L, points: K, rest, goal, now, was, offset } = this, n = L * K;
    for (let i = 0; i < n; i++) this.turn(rest[i * 4], rest[i * 4 + 1], rest[i * 4 + 2], state, goal, i * 3);
    if (!this.ready || time - this.last > .5 || time < this.last) { if (!this.ready || !state.keep) { now.set(goal); was.set(goal); } this.ready = true; this.last = time; }
    this.carry(state.seat); const wind = state.wind ?? 0, body = BODY.map((b) => { const c = [0, 0, 0]; this.turn(...b.c, state, c, 0); return { c, r: b.r }; });
    let steps = 0; while (this.last + 1 / 60 <= time && steps++ < 4) { this.last += 1 / 60; this.move(wind, this.last, body); }
    if (steps > 4) this.last = time;
    for (let i = 0; i < n; i++) for (let a = 0; a < 3; a++) offset[i * 4 + a] = now[i * 3 + a] - goal[i * 3 + a];
  }
  /** The locks live in the chest's own frame. When the chest moves, most of that motion is left behind for them to catch up with. */
  carry(seat) {
    if (!seat) return; const D = seat.d, old = this.seat; this.seat = seat; this.down = [-D[3] * .14, (1 - D[4]) * .14, -D[5] * .14]; if (!old) return;
    const E = old.d, d = [0, 1, 2].map((i) => old.t[i] - seat.t[i]); if (Math.hypot(...d) + Math.abs(E[1] - D[1]) + Math.abs(E[5] - D[5]) + Math.abs(E[2] - D[2]) < 1e-5) return;
    const M = [0, 1, 2].map((r) => [0, 1, 2].map((c) => D[r] * E[c] + D[r + 3] * E[c + 3] + D[r + 6] * E[c + 6])), t = [0, 1, 2].map((r) => D[r] * d[0] + D[r + 3] * d[1] + D[r + 6] * d[2]), { now, was, points } = this, lag = Math.min(.8, 1 / (Math.hypot(...[0, 1, 2].map((r) => M[r][1] * 150 + t[r] - (r === 1 ? 150 : 0))) + 1e-6)); // at most 1 cm a frame
    for (let i = 0; i < this.count * points; i++) { const w = lag * this.weight[i % points], o = i * 3; for (const a of [now, was]) { const x = a[o], y = a[o + 1], z = a[o + 2]; for (let r = 0; r < 3; r++) a[o + r] += w * (M[r][0] * x + M[r][1] * y + M[r][2] * z + t[r] - (r === 0 ? x : r === 1 ? y : z)); } }
  }
  /** Shoulders and upper arms as round bars, in the chest's frame: where they are now and where they were when the hair was combed. */
  arms(now, rest) { this.bars = now.map((b, i) => ({ ...b, rest: rest[i] })); }
  far(x, y, z, a, b) { const dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2], u = Math.max(0, Math.min(1, ((x - a[0]) * dx + (y - a[1]) * dy + (z - a[2]) * dz) / (dx * dx + dy * dy + dz * dz))); this.nx = x - a[0] - u * dx; this.ny = y - a[1] - u * dy; this.nz = z - a[2] - u * dz; return Math.hypot(this.nx, this.ny, this.nz); }
  move(wind, time, body) {
    const down = this.down ?? [0, 0, 0];
    const { count: L, points: K, goal, now, was, hold, weight, length } = this;
    for (let l = 0; l < L; l++) {
      const f = this.phase[l], gust = wind * (.55 + .45 * Math.sin(time * 1.1) * Math.sin(time * .47 + 1) + .30 * Math.sin(time * 3.1 + f) + .16 * Math.sin(time * 6.3 + f * 2.1)), wx = -.105 * gust, wy = .030 * gust * (1 + .6 * Math.sin(time * 4.3 + f)), wz = -.060 * gust;
      for (let k = 0; k < K; k++) {
        const o = (l * K + k) * 3; if (!k) { for (let a = 0; a < 3; a++) { was[o + a] = now[o + a]; now[o + a] = goal[o + a]; } continue; }
        const h = hold[k], w = weight[k], push = [(wx + down[0]) * w, (wy + down[1]) * w, (wz + down[2]) * w];
        for (let a = 0; a < 3; a++) { const x = now[o + a], v = (x - was[o + a]) * .93; was[o + a] = x; const y = x + v + push[a]; now[o + a] = y + (goal[o + a] - y) * h; }
        const dx = now[o] - now[o - 3], dy = now[o + 1] - now[o - 2], dz = now[o + 2] - now[o - 1], s = length[l * K + k] / (Math.hypot(dx, dy, dz) || 1); now[o] = now[o - 3] + dx * s; now[o + 1] = now[o - 2] + dy * s; now[o + 2] = now[o - 1] + dz * s;
        if (now[o + 1] < 150) {
          const c = this.torso.z, d = Math.hypot(now[o], now[o + 2] - c), need = this.reach(now[o], now[o + 1], now[o + 2]) + Math.min(.45, Math.hypot(goal[o], goal[o + 2] - c) - this.reach(goal[o], goal[o + 1], goal[o + 2]));
          if (d < need) { if (now[o + 1] > 145 && need - d > .4) now[o + 1] += Math.min(1.2, (need - d) * .35); const m = Math.min(need, d + 1.5) / (d || 1); now[o] *= m; now[o + 2] = c + (now[o + 2] - c) * m; }
        }
        if (this.bars && now[o + 1] < 156) for (const b of this.bars) {
          let d = this.far(now[o], now[o + 1], now[o + 2], b.a, b.b); if (d >= b.r) continue; const nx = this.nx, ny = this.ny, nz = this.nz, need = Math.min(b.r, this.far(goal[o], goal[o + 1], goal[o + 2], b.rest.a, b.rest.b)); if (d >= need) continue;
          const m = Math.min(1.5, need - d) / (d || 1); now[o] += nx * m; now[o + 1] += ny * m; now[o + 2] += nz * m;
        }
        for (const b of body) { // never deeper than the combed shape already is
          const q = Math.hypot((now[o] - b.c[0]) / b.r[0], (now[o + 1] - b.c[1]) / b.r[1], (now[o + 2] - b.c[2]) / b.r[2]); if (q >= 1.06) continue;
          const g = Math.hypot((goal[o] - b.c[0]) / b.r[0], (goal[o + 1] - b.c[1]) / b.r[1], (goal[o + 2] - b.c[2]) / b.r[2]), m = Math.min(1.06, g); if (q < m) for (let a = 0; a < 3; a++) now[o + a] = b.c[a] + (now[o + a] - b.c[a]) * m / q;
        }
      }
    }
  }
}
