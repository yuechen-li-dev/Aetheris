// Shared by every Telos shader and offered to custom passes: camera, lights and the optional shadow map.
struct TelosFrameState {
  viewProjection: mat4x4<f32>,
  camera: vec4<f32>,     // position
  viewport: vec4<f32>,   // CSS width, CSS height, device pixel ratio, seconds
  up: vec4<f32>,
  key: vec4<f32>, keyColor: vec4<f32>, fill: vec4<f32>, fillColor: vec4<f32>,   // directions carry intensity in w
  sky: vec4<f32>, ground: vec4<f32>, rim: vec4<f32>,
  tuning: vec4<f32>,     // ambient, exposure, physically based, themed
  shadow: vec4<f32>,     // strength, normal offset in world units, filter radius in texels, depth bias
  shadowMatrix: mat4x4<f32>,
}
@group(0) @binding(0) var<uniform> telos: TelosFrameState;
@group(0) @binding(1) var telosShadowMap: texture_depth_2d;
@group(0) @binding(2) var telosShadowSampler: sampler_comparison;

/** Key light reaching a point: 1 lit, 0 in full shadow. Always 1 while shadows are off. */
fn telosShadow(world: vec3<f32>, normal: vec3<f32>) -> f32 {
  if (telos.shadow.x <= 0.0) { return 1.0; }
  let clip = telos.shadowMatrix * vec4(world + normal * telos.shadow.y, 1.0);
  let uv = vec2(clip.x * 0.5 + 0.5, 0.5 - clip.y * 0.5);
  if (any(uv < vec2(0.0)) || any(uv > vec2(1.0)) || clip.z > 1.0) { return 1.0; }
  let step = telos.shadow.z / vec2<f32>(textureDimensions(telosShadowMap));
  var lit = 0.0; var total = 0.0;
  for (var y = -1; y <= 1; y++) { for (var x = -1; x <= 1; x++) {
    let weight = f32((2 - abs(x)) * (2 - abs(y)));
    lit += weight * textureSampleCompareLevel(telosShadowMap, telosShadowSampler, uv + vec2(f32(x), f32(y)) * step, clip.z - telos.shadow.w);
    total += weight;
  } }
  return mix(1.0, lit / total, telos.shadow.x);
}
fn telosHemisphere(n: vec3<f32>) -> vec3<f32> {
  return mix(telos.ground.rgb, telos.sky.rgb, dot(n, telos.up.xyz) * 0.5 + 0.5) * telos.sky.w * 0.5;
}
/** Exposed linear light to display colour. */
fn telosDisplay(light: vec3<f32>) -> vec3<f32> {
  let c = light * telos.tuning.y;
  let mapped = clamp((c * (2.51 * c + vec3(0.03))) / (c * (2.43 * c + vec3(0.59)) + vec3(0.14)), vec3(0), vec3(1));
  return pow(mapped, vec3(1.0 / 2.2));
}
