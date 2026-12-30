// The body below the neck: each point follows up to four joints. Same skin as the face; cloth where the mask says so.
struct B { @builtin(position) clip: vec4f, @location(0) world: vec3f, @location(1) normal: vec3f, @location(2) uv: vec2f, @location(3) ao: f32 }
struct Posed { p: vec3f, n: vec3f }
fn pose(raw: vec4i, extra: vec3f, n: vec3f, j: vec4u, w: vec4f) -> Posed {
  let rest = vec3f(raw.xyz)*BODY_STEP + BODY_CENTRE + extra; let p = turnOnly(rest); let m = turnOnlyNormal(n, rest); var o = vec3f(0.0); var q = vec3f(0.0);
  for (var k = 0u; k < 4u; k++) { let a = joints[j[k]*3u]; let b = joints[j[k]*3u + 1u]; let c = joints[j[k]*3u + 2u]; o += w[k]*vec3f(dot(a.xyz, p) + a.w, dot(b.xyz, p) + b.w, dot(c.xyz, p) + c.w); q += w[k]*vec3f(dot(a.xyz, m), dot(b.xyz, m), dot(c.xyz, m)); }
  return Posed(o, normalize(q));
}
@vertex fn bodyVertex(@location(0) raw: vec4i, @location(1) n: vec4f, @location(2) uv: vec2f, @location(3) j: vec4u, @location(4) w: vec4f, @location(5) extra: vec3f) -> B {
  let q = pose(raw, extra, n.xyz, j, w); return B(g.viewProjection*vec4f(q.p, 1.0), q.p, q.n, uv, n.w);
}
@vertex fn bodyShadow(@location(0) raw: vec4i, @location(1) n: vec4f, @location(2) uv: vec2f, @location(3) j: vec4u, @location(4) w: vec4f, @location(5) extra: vec3f) -> @builtin(position) vec4f { return g.lightProjection*vec4f(pose(raw, extra, n.xyz, j, w).p, 1.0); }
@fragment fn bodyFragment(i: B) -> @location(0) vec4f {
  let mask = textureSample(detailMap, linearSampler, i.uv); let color = textureSample(skinMap, linearSampler, i.uv).rgb; let cloth = mask.b; let nail = mask.g*(1.0 - cloth);
  let v = normalize(g.camera.xyz - i.world); let n = normalize(i.normal); let du = dpdx(i.uv); let dv = dpdy(i.uv); let size = vec2f(textureDimensions(detailMap)); let kx = max(1.0, 1.5/max(length(du*size), 1e-4)); let ky = max(1.0, 1.5/max(length(dv*size), 1e-4));
  let dh = vec2f((textureSampleGrad(detailMap, linearSampler, i.uv + du*kx, du, dv).r - textureSampleGrad(detailMap, linearSampler, i.uv - du*kx, du, dv).r)/kx, (textureSampleGrad(detailMap, linearSampler, i.uv + dv*ky, du, dv).r - textureSampleGrad(detailMap, linearSampler, i.uv - dv*ky, du, dv).r)/ky)*0.5;
  let hem = vec2f(textureSampleGrad(detailMap, linearSampler, i.uv + du*kx, du, dv).b - textureSampleGrad(detailMap, linearSampler, i.uv - du*kx, du, dv).b, 0.0)/kx + vec2f(0.0, textureSampleGrad(detailMap, linearSampler, i.uv + dv*ky, du, dv).b - textureSampleGrad(detailMap, linearSampler, i.uv - dv*ky, du, dv).b)/ky;
  let detailed = bump(n, i.world, dh*mix(0.045, 0.07, cloth) + hem*0.03);
  var albedo = linear(color); let grey = dot(albedo, vec3f(0.3, 0.6, 0.1)); albedo = mix(max(mix(vec3f(grey), albedo, 1.16), vec3f(0.0))*1.2, albedo, cloth);
  let soft = normalize(mix(n, detailed, mix(0.35, 1.0, cloth))); let s = shadow(i.world, n, 4.0); let ao = mix(1.0, i.ao, 0.92);
  let skinLight = scatter(dot(soft, g.keyDir.xyz))*vec3f(pow(s, 0.95), s, pow(s, 1.03))*g.keyColor.rgb; let aoc = pow(vec3f(ao), vec3f(0.75, 1.05, 1.15));
  let clothLight = saturate(dot(soft, g.keyDir.xyz)*0.92 + 0.08)*s*g.keyColor.rgb;
  var c = albedo*(mix(skinLight, clothLight, cloth) + scatter(dot(soft, g.rimDir.xyz))*g.rimColor.rgb*aoc + scatter(dot(soft, g.sideDir.xyz))*g.sideColor.rgb*aoc + hemisphere(n)*aoc);
  let rough = 0.50 - 0.06*mask.r - 0.24*nail; let gloss = 1.0 - cloth;
  let spec = 0.75*ggx(detailed, v, g.keyDir.xyz, rough, 0.028) + 0.35*ggx(detailed, v, g.keyDir.xyz, rough*0.62, 0.028);
  c += (spec*s*g.keyColor.rgb + ggx(soft, v, g.rimDir.xyz, rough, 0.028)*smoothstep(0.0, 0.35, dot(n, g.rimDir.xyz))*g.rimColor.rgb*ao + ggx(soft, v, g.sideDir.xyz, rough + 0.08, 0.028)*smoothstep(0.0, 0.4, dot(n, g.sideDir.xyz))*g.sideColor.rgb*ao*0.6)*2.2*gloss;
  c += hemisphere(reflect(-v, detailed))*(0.02 + 0.22*pow(1.0 - saturate(dot(detailed, v)), 5.0))*ao*gloss;
  c += cloth*pow(1.0 - saturate(dot(soft, v)), 3.5)*0.10*(hemisphere(n)*2.0 + g.keyColor.rgb*s*saturate(dot(n, g.keyDir.xyz) + 0.3))*ao;   // fibres catch light at the edge
  return display(c);
}
// The floor only shows her shadow; the block appears when she sits.
struct P { @builtin(position) clip: vec4f, @location(0) world: vec3f, @location(1) normal: vec3f }
@vertex fn floorVertex(@builtin(vertex_index) k: u32) -> P { let q = array<vec2f, 6>(vec2f(-1.0), vec2f(1.0, -1.0), vec2f(1.0), vec2f(-1.0), vec2f(1.0), vec2f(-1.0, 1.0))[k]; let w = vec3f(q.x*170.0, g.stage.x, q.y*170.0); return P(g.viewProjection*vec4f(w, 1.0), w, vec3f(0.0, 1.0, 0.0)); }
@fragment fn floorFragment(i: P) -> @location(0) vec4f {
  var touch = 0.0; for (var k = 0u; k < 2u; k++) { let j = select(4u, 20u, k == 1u)*3u; let q = select(vec3f(10.6, 30.4, 6.0), vec3f(-10.6, 30.4, 6.0), k == 1u); let f = vec3f(dot(joints[j].xyz, q) + joints[j].w, dot(joints[j + 1u].xyz, q) + joints[j + 1u].w, dot(joints[j + 2u].xyz, q) + joints[j + 2u].w); let d = (i.world.xz - f.xz)/vec2f(7.0, 12.0); touch = max(touch, exp(-dot(d, d)*1.3)*exp(-max(0.0, f.y - 28.5)*0.25)); }
  let fade = smoothstep(170.0, 70.0, length(i.world.xz))*smoothstep(0.0, 12.0, g.camera.y - g.stage.x); let s = shadow(i.world, i.normal, 7.0);
  return vec4f(0.02, 0.022, 0.026, saturate((1.0 - s)*0.38 + touch*0.5)*fade);
}
fn boxPoint(k: u32) -> P {
  let face = k/6u; let q = array<vec2f, 6>(vec2f(-1.0), vec2f(1.0, -1.0), vec2f(1.0), vec2f(-1.0), vec2f(1.0), vec2f(-1.0, 1.0))[k%6u]; let s = select(-1.0, 1.0, (face & 1u) == 1u); var p = vec3f(q, s); var n = vec3f(0.0, 0.0, s); if (face/2u == 1u) { p = vec3f(s, q); n = vec3f(s, 0.0, 0.0); } if (face/2u == 2u) { p = vec3f(q.x, s, q.y); n = vec3f(0.0, s, 0.0); }
  let h = g.stage.y; let w = vec3f(p.x*24.0, g.stage.x + (p.y*0.5 + 0.5)*h, p.z*15.0 + g.stage.z); return P(vec4f(0.0), w, n);
}
@vertex fn boxVertex(@builtin(vertex_index) k: u32) -> P { var o = boxPoint(k); o.clip = g.viewProjection*vec4f(o.world, 1.0); return o; }
@vertex fn boxShadow(@builtin(vertex_index) k: u32) -> @builtin(position) vec4f { return g.lightProjection*vec4f(boxPoint(k).world, 1.0); }
@fragment fn boxFragment(i: P) -> @location(0) vec4f { let s = shadow(i.world, i.normal, 5.0); let up = (i.world.y - g.stage.x)/max(g.stage.y, 1.0); return display(vec3f(0.17, 0.18, 0.20)*(saturate(dot(i.normal, g.keyDir.xyz))*s*g.keyColor.rgb + saturate(dot(i.normal, g.sideDir.xyz))*g.sideColor.rgb + hemisphere(i.normal)*mix(0.55, 1.0, saturate(up*3.0)))); }
