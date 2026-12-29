// Thin strands cover random antialiasing samples, so many faint hairs add up to solid hair.
fn cover(at: vec2f, seed: f32, alpha: f32) -> u32 {
  var h = u32(at.x)*1973u + u32(at.y)*9277u + u32(seed*65521.0)*26699u; var mask = 0u;
  for (var k = 0u; k < 4u; k++) { h = (h ^ 61u) ^ (h >> 16u); h *= 9u; h ^= h >> 4u; h *= 0x27d4eb2du; h ^= h >> 15u; if (f32(h & 0xffffu)/65536.0 < alpha) { mask |= 1u << k; } }
  return mask;
}
struct Pixel { @location(0) color: vec4f, @builtin(sample_mask) mask: u32 }
struct V { @builtin(position) clip: vec4f, @location(0) world: vec3f, @location(1) tangent: vec3f, @location(2) data: vec4f }
fn ribbon(p: vec3f, q: vec3f, side: f32, width: f32, eye: vec3f, minPixels: f32) -> vec4f {
  let t = normalize(q - p); let v = eye - p; let x = normalize(cross(t, v)); let pixel = length(v)/g.screen.z;
  return vec4f(x*side*max(width, pixel*minPixels)*0.5, min(1.0, width/(pixel*minPixels)));
}
@vertex fn vertex(@builtin(vertex_index) i: u32, @builtin(instance_index) k: u32) -> V {
  let s = f32(i/2u)/f32(STEPS - 1u); let side = f32(i & 1u)*2.0 - 1.0; let p0 = grow(k, s); let p = p0; let q = grow(k, s + 0.04);
  let rnd = f32(bitcast<u32>(roots[k].w) >> 24u)/255.0; let o = ribbon(p, q, side, g.hair.x*(1.0 - 0.75*s), g.camera.xyz, 0.75); let w = p + o.xyz;
  return V(g.viewProjection*vec4f(w, 1.0), w, normalize(q - p), vec4f(s, fract(rnd + f32(k)*0.61803), o.w, f32(bitcast<u32>(roots[k].w) & 0xffffu) + 0.98*clamp(openness(k, s), 0.0, 1.0)));
}
@vertex fn shadowVertex(@builtin(vertex_index) i: u32, @builtin(instance_index) k: u32) -> @builtin(position) vec4f {
  let s = f32(i/2u)/f32(STEPS - 1u); let side = f32(i & 1u)*2.0 - 1.0; let p = grow(k, s); let q = grow(k, s + 0.04);
  return g.lightProjection*vec4f(p + normalize(cross(normalize(q - p), g.keyDir.xyz))*side*0.02, 1.0);
}
fn lobe(t: vec3f, v: vec3f, l: vec3f, shift: f32, power: f32, n: vec3f) -> f32 { let h = normalize(v + l); let a = dot(normalize(t + n*shift), h); return smoothstep(-1.0, 0.0, a)*pow(sqrt(max(0.0, 1.0 - a*a)), power); }
fn through(p: vec3f) -> f32 { // light fades with the depth of hair it crosses, instead of stopping dead
  let c = shadowCoord(p); var sum = 0.0;
  for (var k = 0; k < 4; k++) { let o = vec2i(k & 1, k >> 1)*3 - 1; let d = textureLoad(shadowMap, vec2i(c.xy*2048.0) + o, 0); sum += exp(-max(0.0, c.z - d - 0.06*g.hair.w)*g.hair.z); }
  return sum*0.25;
}
@fragment fn fragment(i: V) -> Pixel {
  let v = normalize(g.camera.xyz - i.world); let t = normalize(i.tangent); let centre = hairCentre(i.world); var n = normalize(i.world - centre); n = normalize(n - t*dot(n, t));
  let tone = 0.75 + 0.5*i.data.y; let lock = fract(sin(floor(i.data.w)*12.9898)*43758.5453); let base = mix(vec3f(0.0125, 0.0085, 0.0065), vec3f(0.027, 0.0175, 0.0125), lock)*tone*LIFT;
  let s = through(i.world); let deep = fract(i.data.w)/0.98;
  var c = base*hemisphere(n)*1.5*deep; let jitter = (i.data.y - 0.5)*0.16;
  for (var k = 0; k < 3; k++) {
    var l = g.keyDir.xyz; var col = g.keyColor.rgb*s; if (k == 1) { l = g.rimDir.xyz; col = g.rimColor.rgb*BACKLIGHT*deep; } if (k == 2) { l = g.sideDir.xyz; col = g.sideColor.rgb*deep; }
    let lit = saturate(dot(n, l)*0.75 + 0.25); let d = sqrt(max(0.0, 1.0 - dot(t, l)*dot(t, l)));
    c += col*lit*(base*d*1.1 + vec3f(0.016, 0.0145, 0.0135)*SHEEN*lobe(t, v, l, 0.10 + jitter, 90.0, n) + base*2.2*lobe(t, v, l, -0.14 + jitter, 16.0, n));
    c += col*base*2.5*pow(saturate(dot(-v, l)), 6.0)*d;                                 // glow through thin edges
  }
  return Pixel(display(c), cover(i.clip.xy, i.data.y + i.data.x*0.013, i.data.z));
}
// Brows and lashes: short strands whose points are moved by the expression pass.
struct Set { first: u32, count: u32, steps: u32, kind: u32 }
@group(1) @binding(0) var<uniform> set_: Set;
@vertex fn faceStrand(@builtin(vertex_index) i: u32, @builtin(instance_index) k: u32) -> V {
  let j = min(i/2u, set_.steps - 1u); let a = set_.first + k*set_.steps; let side = f32(i & 1u)*2.0 - 1.0; let p0 = facePos[a + j].xyz;
  let u = facePos[a + max(j, 1u) - 1u].xyz; let w = facePos[a + max(j, 1u)].xyz; let p = turnPoint(p0); let d = turnPoint(p0 + (w - u)); let s = f32(j)/f32(set_.steps - 1u);
  let o = ribbon(p, d, side, select(0.0100, 0.0125, set_.kind == 1u)*(1.0 - 0.8*s), g.camera.xyz, 0.7); let q = p + o.xyz;
  return V(g.viewProjection*vec4f(q, 1.0), q, normalize(d - p), vec4f(s, fract(sin(f32(k)*12.9898)*43758.5453), o.w, 0.0));
}
@fragment fn faceStrandFragment(i: V) -> @location(0) vec4f {
  let v = normalize(g.camera.xyz - i.world); let n = vec3f(0.0, 0.0, 1.0); let base = vec3f(0.018, 0.012, 0.010)*(0.7 + 0.6*i.data.y);
  let c = base*(g.keyColor.rgb*0.6 + hemisphere(n)*1.5) + g.keyColor.rgb*0.012*lobe(normalize(i.tangent), v, g.keyDir.xyz, 0.05, 30.0, n);
  return vec4f(display(c).rgb, i.data.z);
}
