// Appended to frame.wgsl. One record per line; every segment names its line, so lines share a draw.
struct Stroke { model: mat4x4<f32>, color: vec4<f32>, style: vec4<f32> }   // style: width, depth bias, fade ends, hidden
@group(1) @binding(0) var<storage, read> strokes: array<Stroke>;
struct LineOutput {
  @builtin(position) position: vec4<f32>,
  @location(0) lateral: f32,
  @location(1) along: f32,
  @location(2) @interpolate(flat) stroke: u32,
}
@vertex fn vertex(@builtin(vertex_index) vertex: u32, @location(0) start: vec3<f32>, @location(1) end: vec3<f32>, @location(2) index: u32) -> LineOutput {
  let state = strokes[index];
  if (state.style.w > 0.5) { return LineOutput(vec4<f32>(2,2,2,1), 0.0, 0.0, index); }
  var a = telos.viewProjection * state.model * vec4(start,1); var b = telos.viewProjection * state.model * vec4(end,1);
  // Clip before dividing by w: segments crossing the near plane remain finite.
  if (a.z < 0 && b.z >= 0) { a = mix(a,b, -a.z / (b.z-a.z)); }
  if (b.z < 0 && a.z >= 0) { b = mix(b,a, -b.z / (a.z-b.z)); }
  if (a.z < 0 && b.z < 0) { return LineOutput(vec4<f32>(2,2,2,1), 0.0, 0.0, index); }
  let delta = (b.xy/b.w-a.xy/a.w) * telos.viewport.xy;
  let direction = delta / max(length(delta), 0.00001);
  let perpendicular = vec2(-direction.y, direction.x);
  let corners = array<vec2<f32>,6>(vec2(0,-1),vec2(1,-1),vec2(0,1),vec2(0,1),vec2(1,-1),vec2(1,1));
  let corner = corners[vertex]; var p = mix(a,b,corner.x);
  let paddedHalfWidth = state.style.x * 0.5 + 1.0;
  p = vec4(p.xy + perpendicular * corner.y * (2.0 * paddedHalfWidth) / telos.viewport.xy * p.w, p.z - state.style.y * p.w, p.w);
  return LineOutput(p, corner.y * paddedHalfWidth, corner.x, index);
}
@fragment fn fragment(input: LineOutput) -> @location(0) vec4<f32> {
  let state = strokes[input.stroke];
  let halfWidth = state.style.x * 0.5;
  let filterWidth = max(fwidth(input.lateral), 0.0001);
  let coverage = 1.0 - smoothstep(halfWidth - filterWidth * 0.5, halfWidth + filterWidth * 0.5, abs(input.lateral));
  let endFade = smoothstep(0.0, 0.16, input.along) * (1.0 - smoothstep(0.84, 1.0, input.along));
  return vec4<f32>(state.color.rgb, state.color.a * coverage * select(1.0, endFade, state.style.z > 0.5));
}
