// Expressions: blend every slider into the face, then rebuild its normals.
struct Weights { count: vec4u, w: array<vec4f, 6> }
@group(0) @binding(0) var<uniform> weights: Weights;         // points, sliders, surface points
@group(0) @binding(1) var<storage, read> base: array<vec4f>;
@group(0) @binding(2) var<storage, read> deltas: array<vec2u>; // 16-bit xyz per point per slider
@group(0) @binding(3) var<storage, read> triangles: array<u32>;
@group(0) @binding(4) var<storage, read> starts: array<u32>;
@group(0) @binding(5) var<storage, read> around: array<u32>;
@group(0) @binding(6) var<storage, read_write> positions: array<vec4f>;
@group(0) @binding(7) var<storage, read_write> normals: array<vec4f>;
fn delta(v: vec2u) -> vec3f { let a = bitcast<i32>(v.x); return vec3f(f32((a << 16u) >> 16u), f32(a >> 16u), f32((bitcast<i32>(v.y) << 16u) >> 16u))/6000.0; }
@compute @workgroup_size(64) fn blend(@builtin(global_invocation_id) id: vec3u) {
  let i = id.x; if (i >= weights.count.x) { return; }
  var p = base[i].xyz;
  for (var k = 0u; k < weights.count.y; k++) { let w = weights.w[k/4u][k%4u]; if (abs(w) > 0.0005) { p += w*delta(deltas[k*weights.count.x + i]); } }
  positions[i] = vec4f(p, base[i].w);
}
@compute @workgroup_size(64) fn normal(@builtin(global_invocation_id) id: vec3u) {
  let i = id.x; if (i >= weights.count.z) { return; }
  var n = vec3f(0.0);
  for (var j = starts[i]; j < starts[i + 1u]; j++) {
    let t = around[j]*3u; let a = positions[triangles[t]].xyz;
    n += cross(positions[triangles[t + 1u]].xyz - a, positions[triangles[t + 2u]].xyz - a);
  }
  normals[i] = vec4f(normalize(n + vec3f(0.0, 0.0, 1e-9)), 0.0);
}
