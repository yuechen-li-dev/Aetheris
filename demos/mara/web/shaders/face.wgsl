struct V { @builtin(position) clip: vec4f, @location(0) world: vec3f, @location(1) normal: vec3f, @location(2) uv: vec2f, @location(3) ao: f32, @location(4) rest: vec3f, @location(5) @interpolate(flat) kind: u32 }
@vertex fn vertex(@location(0) point: u32, @location(1) uv: vec2f, @location(2) kind: u32) -> V {
  let p = facePos[point]; let w = turnPoint(p.xyz);
  return V(g.viewProjection*vec4f(w, 1.0), w, turnNormal(faceNrm[point].xyz, p.xyz), vec2f(uv.x, 1.0 - uv.y), p.w, p.xyz, kind);
}
@vertex fn shadowVertex(@location(0) point: u32) -> @builtin(position) vec4f { return g.lightProjection*vec4f(turnPoint(facePos[point].xyz), 1.0); }

// Light bleeds through skin: red travels furthest, so it wraps furthest round the terminator.
fn scatter(nl: f32) -> vec3f { let w = vec3f(0.34, 0.15, 0.09); let d = saturate((vec3f(nl) + w)/(1.0 + w)); return d*mix(vec3f(1.0), d, vec3f(0.25, 0.12, 0.08)); }
fn bump(n: vec3f, p: vec3f, dh: vec2f) -> vec3f { // Mikkelsen: bump from screen derivatives, no tangents needed
  let px = dpdx(p); let py = dpdy(p); let r1 = cross(py, n); let r2 = cross(n, px); let det = dot(px, r1);
  let grad = sign(det)*(dh.x*r1 + dh.y*r2); return normalize(abs(det)*n - grad);
}
@fragment fn fragment(i: V, @builtin(front_facing) front: bool) -> @location(0) vec4f {
  let height = textureSample(detailMap, linearSampler, i.uv).r; let color = textureSample(skinMap, linearSampler, i.uv).rgb;
  let v = normalize(g.camera.xyz - i.world); var n = normalize(i.normal);
  // Slope read from the texture itself, never closer than 1.5 texels, so close-ups stay smooth instead of blocky.
  let du = dpdx(i.uv); let dv = dpdy(i.uv); let size = vec2f(textureDimensions(detailMap)); let kx = max(1.0, 1.5/max(length(du*size), 1e-4)); let ky = max(1.0, 1.5/max(length(dv*size), 1e-4));
  let dh = vec2f((textureSampleGrad(detailMap, linearSampler, i.uv + du*kx, du, dv).r - textureSampleGrad(detailMap, linearSampler, i.uv - du*kx, du, dv).r)/kx, (textureSampleGrad(detailMap, linearSampler, i.uv + dv*ky, du, dv).r - textureSampleGrad(detailMap, linearSampler, i.uv - dv*ky, du, dv).r)/ky)*0.5;
  let detailed = bump(n, i.world, dh*0.045);
  if (i.kind == 0u && front) {
    var albedo = linear(color); let grey = dot(albedo, vec3f(0.3, 0.6, 0.1)); albedo = max(mix(vec3f(grey), albedo, 1.16), vec3f(0.0))*1.2;
    let dark = smoothstep(0.42, 0.22, max(color.r, color.g)); let scalp = saturate(smoothstep(165.8, 166.6, i.rest.y) + smoothstep(9.2, 7.6, i.rest.z)*smoothstep(150.0, 152.0, i.rest.y)); let back = smoothstep(4.5, 3.0, i.rest.z)*smoothstep(156.0, 158.0, i.rest.y)*smoothstep(7.0, 6.7, abs(i.rest.x));
    let ear = smoothstep(6.95, 7.3, abs(i.rest.x))*smoothstep(168.0, 166.5, i.rest.y)*smoothstep(153.0, 154.5, i.rest.y)*smoothstep(5.0, 3.5, i.rest.z);
    let hairy = max(dark*scalp, back)*(1.0 - ear); albedo = mix(albedo, max(albedo, vec3f(0.34, 0.19, 0.14)), ear);
    albedo = mix(albedo, mix(vec3f(0.016, 0.011, 0.009), vec3f(0.030, 0.020, 0.0145), g.head.w), hairy*0.85);  // scalp under the hair, matched to the style
    let soft = normalize(mix(n, detailed, 0.35)); let s = shadow(i.world, n, mix(9.0, 3.2, smoothstep(147.0, 154.0, i.rest.y)));
    let sh = vec3f(pow(s, 0.88), s, pow(s, 1.05)); let ao = mix(1.0, i.ao, 0.92); let aoc = pow(vec3f(ao), vec3f(0.75, 1.05, 1.15));
    var c = albedo*(scatter(dot(soft, g.keyDir.xyz))*sh*g.keyColor.rgb + scatter(dot(soft, g.rimDir.xyz))*g.rimColor.rgb*aoc + scatter(dot(soft, g.sideDir.xyz))*g.sideColor.rgb*aoc + hemisphere(n)*aoc);
    let lips = smoothstep(0.045, 0.11, albedo.r - albedo.g*1.75)*smoothstep(154.0, 154.8, i.rest.y)*smoothstep(158.6, 157.8, i.rest.y)*step(abs(i.rest.x), 3.2);
    let rough = mix(0.50, 0.34, lips) - 0.06*height; let gloss = (1.0 - hairy)*(1.0 - 0.8*scalp*smoothstep(0.62, 0.42, color.g));
    var spec = 0.0; spec = 0.75*ggx(detailed, v, g.keyDir.xyz, rough, 0.028) + 0.35*ggx(detailed, v, g.keyDir.xyz, rough*0.62, 0.028);
    c += (spec*s*g.keyColor.rgb + ggx(soft, v, g.rimDir.xyz, rough, 0.028)*smoothstep(0.0, 0.35, dot(n, g.rimDir.xyz))*g.rimColor.rgb*ao + ggx(soft, v, g.sideDir.xyz, rough + 0.08, 0.028)*smoothstep(0.0, 0.4, dot(n, g.sideDir.xyz))*g.sideColor.rgb*ao*0.6)*2.2*gloss;
    c += hemisphere(reflect(-v, detailed))*(0.02 + 0.22*pow(1.0 - saturate(dot(detailed, v)), 5.0))*ao*gloss;
    return display(c);
  }
  if (dot(n, v) < 0.0) { n = -n; }
  // Inside the mouth almost all light arrives between the lips, so fade with depth.
  let open = 0.18 + 0.82*smoothstep(0.02, 0.35, g.camera.w); let depth = exp(-max(0.0, 12.9 - i.rest.z)*0.62)*open;
  var base = vec3f(0.30, 0.075, 0.07); var rough = 0.34; var f0 = 0.035;
  if (i.kind == 2u) { base = vec3f(0.74, 0.69, 0.58); rough = 0.2; f0 = 0.045; }
  if (i.kind == 3u || i.kind == 0u) { base = vec3f(0.16, 0.035, 0.032); }
  var fade = depth; if (i.kind == 4u) { base = vec3f(0.50, 0.20, 0.17); fade = 0.8; rough = 0.25; }
  if (i.kind == 1u) { // tongue and gums: a groove down the middle, small bumps, wet, darker towards the throat
    let x = i.rest.x; let groove = exp(-x*x/0.03)*smoothstep(12.3, 11.9, i.rest.z); let q = i.rest*41.0; let r = i.rest*13.0;
    let slope = vec3f(sin(q.x + 1.7*sin(q.z*0.6))*cos(q.z*1.1) + 0.7*sin(r.x*1.3 + r.z), 0.0, cos(q.x*0.9)*sin(q.z + 1.3*sin(q.x*0.5)) + 0.7*cos(r.z*1.2 - r.x))*0.06;
    n = normalize(n + slope + vec3f(-x*groove*2.4, 0.0, 0.0)); let tip = smoothstep(8.0, 12.2, i.rest.z);
    base = mix(vec3f(0.30, 0.085, 0.08), vec3f(0.44, 0.15, 0.14), tip)*(1.0 - 0.35*groove)*(1.0 - 0.25*smoothstep(0.9, 1.9, abs(x))); fade = mix(0.30, 0.85, tip)*open; rough = 0.27; }
  let d = saturate(dot(n, g.keyDir.xyz)*0.6 + 0.4); let front2 = saturate(n.z*0.5 + 0.5);
  var c = base*(d*g.keyColor.rgb*0.55 + g.sideColor.rgb*0.4 + hemisphere(n) + vec3f(0.35)*front2)*fade;
  c += ggx(n, v, g.keyDir.xyz, rough, f0)*g.keyColor.rgb*fade*2.0;
  return display(c);
}
