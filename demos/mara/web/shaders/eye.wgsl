struct V { @builtin(position) clip: vec4f, @location(0) world: vec3f, @location(1) local: vec3f, @location(2) normal: vec3f, @location(3) @interpolate(flat) eye: u32 }
@vertex fn vertex(@location(0) p: vec3f, @location(1) n: vec3f, @builtin(instance_index) k: u32) -> V {
  let e = g.eyes[k]; let w = turnPoint(e.centre.xyz + p.x*e.x.xyz + p.y*e.y.xyz + p.z*e.z.xyz);
  return V(g.viewProjection*vec4f(w, 1.0), w, p, n, k);
}
@fragment fn fragment(i: V) -> @location(0) vec4f {
  let e = g.eyes[i.eye]; let ex = turnNormal(e.x.xyz, vec3f(0.0, 162.0, 0.0)); let ey = turnNormal(e.y.xyz, vec3f(0.0, 162.0, 0.0)); let ez = turnNormal(e.z.xyz, vec3f(0.0, 162.0, 0.0));
  let toWorld = mat3x3f(ex, ey, ez); let v = normalize(g.camera.xyz - i.world); let n = normalize(toWorld*i.normal); let vl = transpose(toWorld)*v; let nl = normalize(i.normal);
  // Look through the clear cornea: bend the view ray and find where it lands on the iris disc behind it.
  let r = refract(-vl, nl, 1.0/1.376); let plane = 1.075; let hit = i.local + r*max(0.0, (plane - i.local.z)/min(r.z, -0.05));
  let surface = acos(clamp(i.local.z/length(i.local), -1.0, 1.0)); let inside = 1.0 - smoothstep(0.455, 0.50, surface);
  let theta = mix(surface, atan2(length(hit.xy), plane), inside); let at = mix(i.local.xy, hit.xy, inside); let phi = atan2(at.y, at.x);
  let tex = textureSampleLevel(eyeMap, linearSampler, vec2f(fract(phi/6.28318 + 1.0), theta/3.14159*1.6), 0.0).rgb;
  // Lids and lashes throw a soft shade over the top of the ball.
  let up = dot(i.world - turnPoint(e.centre.xyz), turnNormal(vec3f(0.0, 1.0, 0.0), vec3f(0.0, 162.0, 0.0)));
  let shade = mix(0.30, 1.0, smoothstep(0.62, 0.02, up))*mix(0.55, 1.0, smoothstep(-0.75, -0.3, up))*mix(1.0, 0.45, smoothstep(0.75, 1.25, abs(i.local.x)));
  let s = shadow(i.world, n, 4.0); let flatN = normalize(mix(n, ez, 0.75*inside)); let ld = dot(flatN, g.keyDir.xyz);
  let bowl = 1.0 + inside*0.7*saturate(-dot(normalize(vec3f(at, 0.001)), normalize(vec3f(dot(g.keyDir.xyz, ex), dot(g.keyDir.xyz, ey), 0.001))));
  var c = linear(tex)*0.62*(saturate((ld + 0.25)/1.25)*g.keyColor.rgb*mix(0.35, 1.0, s)*bowl + saturate(dot(n, g.sideDir.xyz))*g.sideColor.rgb + saturate(dot(n, g.rimDir.xyz))*g.rimColor.rgb*0.4 + hemisphere(n)*1.4)*shade;
  // The key light is a window: a crisp soft-edged square in the reflection.
  let m = reflect(-v, n); let kx = normalize(cross(vec3f(0.0, 1.0, 0.0), g.keyDir.xyz)); let ky = cross(g.keyDir.xyz, kx); let q = vec2f(dot(m, kx), dot(m, ky))/max(dot(m, g.keyDir.xyz), 0.01);
  let pane = smoothstep(0.24, 0.19, abs(q.x))*smoothstep(0.30, 0.25, abs(q.y))*step(0.0, dot(m, g.keyDir.xyz)); let f = 0.03 + 0.97*pow(1.0 - saturate(dot(n, v)), 5.0);
  c += (pane*g.keyColor.rgb*9.0*mix(0.25, 1.0, s) + pow(saturate(dot(m, g.sideDir.xyz)), 260.0)*g.sideColor.rgb*22.0 + hemisphere(m)*0.9)*f*mix(0.35, 1.0, shade);
  return display(c);
}
