// Hair is grown here, not stored: every strand follows its clump's cubic Bezier guide.
const STEPS = 7u;
const LIFT = 1.0;
const SHEEN = 1.0;
struct Strand { p: vec3f, t: vec3f }
fn grow(strand: u32, s: f32) -> vec3f {
  let r = roots[strand]; let bits = bitcast<u32>(r.w); let clump = (bits & 0xffffu)*4u; let len = f32((bits >> 16u) & 255u)/255.0*1.6; let rnd = f32(bits >> 24u)/255.0;
  let a = guides[clump].xyz; let b = guides[clump + 1u].xyz; let c = guides[clump + 2u].xyz; let d = guides[clump + 3u].xyz; let q = 1.0 - s;
  let along = (3.0*q*q*s)*(b - a) + (3.0*q*s*s)*(c - a) + (s*s*s)*(d - a);          // guide, relative to its root
  let frizz = vec3f(sin(rnd*91.0 + s*4.0), sin(rnd*57.0 + s*5.0), sin(rnd*131.0 + s*3.0))*0.055*s*s*length(d - a);
  return turnPoint(a + along*len + (r.xyz - a)*(1.0 - g.hair.y*pow(s, 1.2)) + frizz);           // strands gather toward the tip
}
fn hairCentre(p: vec3f) -> vec3f { return turnPoint(vec3f(0.0, 163.0, 0.5)); }
fn placeLoft(p: vec3f, lock: u32, t: f32) -> vec3f { return turnPoint(p); }
// Short hair: darker near the skin.
fn openness(strand: u32, s: f32) -> f32 { return mix(0.22, 1.0, smoothstep(0.0, 0.8, s)); }
const BACKLIGHT = vec3f(1.0);
