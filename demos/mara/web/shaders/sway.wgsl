// Move every guide point with the lock it is in; between two locks, blend their movement.
struct Sway { head: vec4f, points: vec4u, seat: array<vec4f, 3> }
@group(0) @binding(0) var<uniform> s: Sway;
@group(0) @binding(1) var<storage, read> rest: array<vec4f>;    // xyz, openness 0-255 plus share of the second lock
@group(0) @binding(2) var<storage, read> locks: array<u32>;     // two lock numbers per guide
@group(0) @binding(3) var<storage, read> moved: array<vec4f>;   // displacement per lock and point
@group(0) @binding(4) var<storage, read_write> posed: array<vec4f>;
fn rotate(v: vec3f, yaw: f32, pitch: f32, roll: f32) -> vec3f {
  let cz = cos(roll); let sz = sin(roll); var p = vec3f(cz*v.x - sz*v.y, sz*v.x + cz*v.y, v.z);
  let cx = cos(pitch); let sx = sin(pitch); p = vec3f(p.x, cx*p.y - sx*p.z, sx*p.y + cx*p.z);
  let cy = cos(yaw); let sy = sin(yaw); return vec3f(cy*p.x + sy*p.z, p.y, -sy*p.x + cy*p.z);
}
const NECK = vec3f(0.0, 149.0, -1.0);
@compute @workgroup_size(64) fn sway(@builtin(global_invocation_id) id: vec3u) {
  let i = id.x; if (i >= s.points.x) { return; } let n = s.points.y; let k = i % n; let pair = locks[i/n]; let r = rest[i];
  let w = smoothstep(141.0, 154.0, r.y - 1.1*max(0.0, abs(r.x) - 5.5)); let base = NECK + rotate(r.xyz - NECK, s.head.x*w, s.head.y*w, s.head.z*w);
  let q = base + mix(moved[(pair & 0xffffu)*n + k].xyz, moved[(pair >> 16u)*n + k].xyz, fract(r.w)*256.0/255.0);
  posed[i] = vec4f(dot(s.seat[0].xyz, q) + s.seat[0].w, dot(s.seat[1].xyz, q) + s.seat[1].w, dot(s.seat[2].xyz, q) + s.seat[2].w, floor(r.w)/255.0);
}
