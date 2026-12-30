// Shared by every character pass. World units are centimetres, Y up, the face looks along +Z.
struct Eye { centre: vec4f, x: vec4f, y: vec4f, z: vec4f }
struct Scene {
  viewProjection: mat4x4f, lightProjection: mat4x4f,
  camera: vec4f,      // xyz, mouth opening
  screen: vec4f,      // width, height, pixels per cm at 1 cm, time
  head: vec4f,        // yaw, pitch, roll, blink
  keyDir: vec4f, keyColor: vec4f,
  rimDir: vec4f, rimColor: vec4f, sideDir: vec4f, sideColor: vec4f,
  sky: vec4f, ground: vec4f,
  hair: vec4f,        // width cm, clumping, shadow density, show guides
  eyes: array<Eye, 2>,
  seat: array<vec4f, 3>,   // where the chest has carried the neck and head
  stage: vec4f,            // floor height, height and depth of the block she sits on
}
@group(0) @binding(0) var<uniform> g: Scene;
@group(0) @binding(1) var<storage, read> facePos: array<vec4f>;  // xyz, baked occlusion
@group(0) @binding(2) var<storage, read> faceNrm: array<vec4f>;
@group(0) @binding(3) var<storage, read> guides: array<vec4f>;   // four Bezier points per clump
@group(0) @binding(4) var<storage, read> roots: array<vec4f>;    // xyz, packed clump/length/random
@group(0) @binding(5) var shadowMap: texture_depth_2d;
@group(0) @binding(6) var shadowSampler: sampler_comparison;
@group(0) @binding(7) var linearSampler: sampler;
@group(0) @binding(8) var skinMap: texture_2d<f32>;
@group(0) @binding(9) var detailMap: texture_2d<f32>;
@group(0) @binding(10) var eyeMap: texture_2d<f32>;
@group(0) @binding(11) var<storage, read> joints: array<vec4f>;  // three rows per joint

fn rotate(v: vec3f, yaw: f32, pitch: f32, roll: f32) -> vec3f {
  let cz = cos(roll); let sz = sin(roll); var p = vec3f(cz*v.x - sz*v.y, sz*v.x + cz*v.y, v.z);
  let cx = cos(pitch); let sx = sin(pitch); p = vec3f(p.x, cx*p.y - sx*p.z, sx*p.y + cx*p.z);
  let cy = cos(yaw); let sy = sin(yaw); return vec3f(cy*p.x + sy*p.z, p.y, -sy*p.x + cy*p.z);
}
const NECK = vec3f(0.0, 150.0, -1.0);
fn turnShare(p: vec3f) -> f32 { return smoothstep(143.5, 155.0, p.y - 1.1*max(0.0, abs(p.x) - 5.5)); }   // all of the turn at the skull, none at the shoulders
fn turnOnly(p: vec3f) -> vec3f { let w = turnShare(p); return NECK + rotate(p - NECK, g.head.x*w, g.head.y*w, g.head.z*w); }
fn turnOnlyNormal(n: vec3f, p: vec3f) -> vec3f { let w = turnShare(p); return rotate(n, g.head.x*w, g.head.y*w, g.head.z*w); }
fn seatDir(n: vec3f) -> vec3f { return vec3f(dot(g.seat[0].xyz, n), dot(g.seat[1].xyz, n), dot(g.seat[2].xyz, n)); }
fn seatPoint(p: vec3f) -> vec3f { return seatDir(p) + vec3f(g.seat[0].w, g.seat[1].w, g.seat[2].w); }
fn unseat(p: vec3f) -> vec3f { let q = p - vec3f(g.seat[0].w, g.seat[1].w, g.seat[2].w); return g.seat[0].xyz*q.x + g.seat[1].xyz*q.y + g.seat[2].xyz*q.z; }
fn turnPoint(p: vec3f) -> vec3f { return seatPoint(turnOnly(p)); }
fn turnNormal(n: vec3f, p: vec3f) -> vec3f { return seatDir(turnOnlyNormal(n, p)); }

fn shadowCoord(p: vec3f) -> vec3f { let c = g.lightProjection * vec4f(p, 1.0); return vec3f(c.x*0.5 + 0.5, 0.5 - c.y*0.5, c.z); }
fn shadow(p: vec3f, n: vec3f, radius: f32) -> f32 {
  let c = shadowCoord(p + n*0.10 + g.keyDir.xyz*0.05); var s = 0.0;
  for (var y = -2; y <= 2; y++) { for (var x = -2; x <= 2; x++) {
    s += textureSampleCompareLevel(shadowMap, shadowSampler, c.xy + vec2f(f32(x), f32(y))*radius*0.77/2048.0, c.z - g.keyDir.w);
  } }
  // Outside the light's box there is no shadow information, so treat it as lit.
  let edge = max(abs(c.x - 0.5), abs(c.y - 0.5));
  return mix(s/25.0, 1.0, smoothstep(0.45, 0.49, edge));
}
fn hemisphere(n: vec3f) -> vec3f { return mix(g.ground.rgb, g.sky.rgb, n.y*0.5 + 0.5); }
fn ggx(n: vec3f, v: vec3f, l: vec3f, rough: f32, f0: f32) -> f32 {
  let h = normalize(v + l); let nh = saturate(dot(n, h)); let nl = saturate(dot(n, l)); let nv = max(dot(n, v), 0.05);
  let a = rough*rough; let d = nh*nh*(a*a - 1.0) + 1.0; let k = (rough + 1.0)*(rough + 1.0)/8.0;
  let f = f0 + (1.0 - f0)*pow(1.0 - saturate(dot(v, h)), 5.0);
  return a*a/(3.14159*d*d) * f / (4.0*(nl*(1.0 - k) + k)*(nv*(1.0 - k) + k)) * nl;
}
fn display(c: vec3f) -> vec4f { let x = vec3f(1.0) - exp(-c*1.15); return vec4f(pow(max(x, vec3f(0.0)), vec3f(1.0/2.2)), 1.0); }
fn linear(c: vec3f) -> vec3f { return pow(c, vec3f(2.2)); }
