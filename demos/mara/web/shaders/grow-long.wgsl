// Long hair: every strand follows a guide of 14 points that the sway pass has already moved.
const STEPS = 26u;
const POINTS = 14u;
const LIFT = 1.35;                                 // a touch lighter, and shinier: long hair lies in parallel
const SHEEN = 2.4;
struct Strand { p: vec3f, t: vec3f }
fn grow(strand: u32, s: f32) -> vec3f {
  let r = roots[strand]; let bits = bitcast<u32>(r.w); let first = (bits & 0xffffu)*POINTS; let rnd = f32(bits >> 24u)/255.0;
  let t = s*f32((bits >> 16u) & 255u)/255.0; let k = pow(max(t, 0.0), 1.0/1.35)*f32(POINTS - 1u); let i = min(u32(k), POINTS - 2u); let f = k - f32(i);
  let b = guides[first + i].xyz; let c = guides[first + i + 1u].xyz; let a = select(2.0*b - c, guides[first + max(i, 1u) - 1u].xyz, i > 0u); let d = select(2.0*c - b, guides[first + min(i + 2u, POINTS - 1u)].xyz, i + 2u < POINTS);
  let p = 0.5*(2.0*b + (c - a)*f + (2.0*a - 5.0*b + 4.0*c - d)*f*f + (3.0*b - a - 3.0*c + d)*f*f*f);                      // smooth curve through the points
  let own = (turnPoint(r.xyz) - guides[first].xyz)*(1.0 - g.hair.y*1.15*smoothstep(0.02, 0.45, t));                        // strands gather as they fall
  let loose = select(0.07, 0.75, rnd > 0.978); let q = fract(rnd*61.7 + f32(strand & 1023u)*0.618);
  return p + own + vec3f(sin(q*91.0 + t*13.0), 0.6*sin(q*57.0 + t*9.0), sin(q*131.0 + t*11.0))*loose*smoothstep(0.0, 0.5, t);
}
fn hairCentre(p: vec3f) -> vec3f { return turnPoint(vec3f(0.0, clamp(unseat(p).y, 148.0, 163.0), 0.0)); }
fn placeLoft(p: vec3f, lock: u32, t: f32) -> vec3f {                                                                       // here the guides slot holds each lock's displacement
  let k = pow(t, 1.0/1.35)*f32(POINTS - 1u); let i = min(u32(k), POINTS - 2u); return turnPoint(p) + seatDir(mix(guides[lock*POINTS + i].xyz, guides[lock*POINTS + i + 1u].xyz, k - f32(i)));
}
// Long hair: darker where other hair lies over it, and just at the roots.
fn openness(strand: u32, s: f32) -> f32 {
  let bits = bitcast<u32>(roots[strand].w); let first = (bits & 0xffffu)*POINTS; let t = s*f32((bits >> 16u) & 255u)/255.0; let k = pow(max(t, 0.0), 1.0/1.35)*f32(POINTS - 1u); let i = min(u32(k), POINTS - 2u);
  return mix(guides[first + i].w, guides[first + i + 1u].w, clamp(k - f32(i), 0.0, 1.0))*mix(0.55, 1.0, smoothstep(0.0, 0.05, t));
}
const BACKLIGHT = vec3f(0.80, 0.66, 0.50);             // the cool back light picks up the hair's own warmth
