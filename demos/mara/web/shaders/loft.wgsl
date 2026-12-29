// The locks themselves: the Aetheris B-spline surfaces the hair is grown inside.
struct V { @builtin(position) clip: vec4f, @location(0) world: vec3f, @location(1) normal: vec3f, @location(2) at: vec2f }
@vertex fn vertex(@location(0) p: vec3f, @location(1) n: vec3f, @location(2) at: vec3f) -> V {
  let l = u32(at.x); let w = placeLoft(p, l, at.z); return V(g.viewProjection*vec4f(w, 1.0), w, placeLoft(p + n, l, at.z) - w, at.xy);
}
@fragment fn fragment(i: V) -> @location(0) vec4f {
  let v = normalize(g.camera.xyz - i.world); var n = normalize(i.normal); if (dot(n, v) < 0.0) { n = -n; }
  let pick = fract(sin(floor(i.at.x)*12.9898)*43758.5453); let base = mix(vec3f(0.23, 0.11, 0.075), vec3f(0.42, 0.25, 0.17), pick);
  let s = shadow(i.world, n, 3.0);
  var c = base*(saturate(dot(n, g.keyDir.xyz)*0.85 + 0.15)*s*g.keyColor.rgb + saturate(dot(n, g.rimDir.xyz))*g.rimColor.rgb + saturate(dot(n, g.sideDir.xyz))*g.sideColor.rgb + hemisphere(n)*1.2);
  c += ggx(n, v, g.keyDir.xyz, 0.42, 0.04)*g.keyColor.rgb*s*1.5;
  let ring = abs(fract(i.at.y + 0.5) - 0.5)/max(fwidth(i.at.y), 1e-4);                 // a thin line at each authored section
  c = mix(c, vec3f(0.65, 0.95, 1.0)*(0.25 + 0.5*saturate(n.z*0.5 + 0.5)), (1.0 - smoothstep(0.6, 1.5, ring))*0.75*step(1e-5, fwidth(i.at.y)));
  return display(c);
}
