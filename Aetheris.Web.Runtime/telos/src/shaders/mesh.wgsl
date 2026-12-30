// Appended to frame.wgsl. One record per occurrence; `drawn` lists the records that survived culling.
struct Surface { model: mat4x4<f32>, normal: mat4x4<f32>, color: vec4<f32>, parameters: vec4<f32> }
@group(1) @binding(0) var<storage, read> surfaces: array<Surface>;
@group(1) @binding(1) var<storage, read> drawn: array<u32>;
struct Output {
  @builtin(position) position: vec4<f32>, @location(0) normal: vec3<f32>, @location(1) world: vec3<f32>,
  @location(2) @interpolate(flat) surface: u32,
}
@vertex fn vertex(@builtin(instance_index) instance: u32, @location(0) position: vec3<f32>, @location(1) normal: vec3<f32>) -> Output {
  let index = drawn[instance]; let state = surfaces[index];
  var out: Output; out.position = telos.viewProjection * state.model * vec4(position, 1);
  out.normal = (state.normal * vec4(normal, 0)).xyz; out.world = (state.model * vec4(position, 1)).xyz; out.surface = index; return out;
}

// GGX distribution, Schlick Fresnel and the polynomial environment term follow Stride's BRDFMicrofacet (MIT).
fn distribution(alpha: f32, nh: f32) -> f32 {
  let a2 = alpha * alpha; let d = max(nh * nh * (a2 - 1.0) + 1.0, 0.0001); return a2 / (3.14159265 * d * d);
}
fn visibility(alpha: f32, nl: f32, nv: f32) -> f32 {
  let a2 = alpha * alpha;
  return 0.5 / max(nl * sqrt(nv * nv * (1.0 - a2) + a2) + nv * sqrt(nl * nl * (1.0 - a2) + a2), 0.0001);
}
fn environment(f0: vec3<f32>, alpha: f32, nv: f32) -> vec3<f32> {
  let x = 1.0 - alpha; let y = nv;
  let bias = saturate(min(-0.1688 * x + 1.895 * x * x, 0.9903 - 4.853 * y + 8.404 * y * y - 5.069 * y * y * y));
  let delta = saturate(0.6045 + 1.699 * x - 0.5228 * y - 3.603 * x * x + 1.404 * x * y + 0.1939 * y * y + 2.661 * x * x * x);
  return f0 * (delta - bias) + vec3(bias * saturate(50.0 * f0.y));
}
fn physical(base: vec3<f32>, roughness: f32, metallic: f32, n: vec3<f32>, v: vec3<f32>, key: vec3<f32>, fill: vec3<f32>, lit: f32) -> vec3<f32> {
  let alpha = max(roughness * roughness, 0.01); let nv = max(dot(n, v), 0.001);
  let f0 = mix(vec3(0.04), base, metallic); let diffuse = base * (1.0 - metallic);
  var light = diffuse * (telosHemisphere(n) + vec3(telos.tuning.x))
    + environment(f0, alpha, nv) * (telosHemisphere(reflect(-v, n)) + vec3(telos.tuning.x));
  for (var i = 0; i < 2; i++) {
    let l = select(fill, key, i == 0);
    let power = select(telos.fillColor.rgb * telos.fill.w * 0.6, telos.keyColor.rgb * telos.key.w * 0.5 * lit, i == 0);
    let h = normalize(l + v); let nl = max(dot(n, l), 0.0);
    let fresnel = f0 + (vec3(1.0) - f0) * pow(1.0 - max(dot(v, h), 0.0), 5.0);
    light += (diffuse * (vec3(1.0) - fresnel) + fresnel * distribution(alpha, max(dot(n, h), 0.0)) * visibility(alpha, nl, nv) * 3.14159265) * nl * power;
  }
  return light;
}
@fragment fn fragment(input: Output, @builtin(front_facing) front: bool) -> @location(0) vec4<f32> {
  let state = surfaces[input.surface];
  if (telos.tuning.w > 0.5 && state.parameters.z < 0.5) {
    let n = select(-normalize(input.normal),normalize(input.normal),front);
    let v = normalize(telos.camera.xyz-input.world); let key = normalize(telos.key.xyz); let fill = normalize(telos.fill.xyz);
    let roughness = clamp(state.parameters.x,0.08,1.0); let metallic = clamp(state.parameters.y,0.0,1.0);
    let lit = telosShadow(input.world, n);
    let rim = pow(1.0-max(dot(n,v),0.0),3.0)*telos.rim.w*0.32;
    if (telos.tuning.z > 0.5) {
      return vec4(telosDisplay(physical(state.color.rgb, roughness, metallic, n, v, key, fill, lit) + telos.rim.rgb*rim), state.color.a);
    }
    let light = telosHemisphere(n) + vec3(telos.tuning.x) + telos.keyColor.rgb*max(dot(n,key),0.0)*telos.key.w*0.5*lit
      + telos.fillColor.rgb*max(dot(n,fill),0.0)*telos.fill.w*0.6;
    let spec = pow(max(dot(n,normalize(key+v)),0.0),mix(120.0,4.0,roughness))*mix(0.10,0.55,metallic)*telos.key.w*lit;
    let reflectance = mix(vec3(1),state.color.rgb,metallic);
    return vec4(telosDisplay(state.color.rgb*light + reflectance*telos.keyColor.rgb*spec + telos.rim.rgb*rim), state.color.a);
  }
  let n = normalize(input.normal); let light = normalize(vec3<f32>(0.3, 0.8, 0.6));
  let diffuse = 0.28 + 0.72 * abs(dot(n, light));
  let roughness = clamp(state.parameters.x, 0.04, 1.0); let metallic = clamp(state.parameters.y, 0.0, 1.0);
  let specular = pow(abs(dot(n, normalize(light + vec3<f32>(0,0,1)))), mix(64.0, 2.0, roughness)) * (0.05 + metallic * 0.2);
  let linear = select(state.color.rgb * diffuse + vec3<f32>(specular), state.color.rgb, state.parameters.z > 0.5);
  return vec4(pow(max(linear, vec3<f32>(0)), vec3<f32>(1.0 / 2.2)), state.color.a);
}

// Screen-space bounds at the nearest candidate depth. The query pass never
// writes color or depth, so waiting components cannot occlude each other.
@vertex fn visibilityProxy(@builtin(vertex_index) i: u32,
    @location(0) rect: vec4<f32>, @location(1) depth: f32) -> @builtin(position) vec4<f32> {
  let x = select(rect.x, rect.z, (i & 1u) != 0u);
  let y = select(rect.y, rect.w, (i & 2u) != 0u);
  return vec4<f32>(x, y, depth, 1.0);
}
