// Mara as one Telos pass. The host owns the device, camera, backdrop and depth, so she stands in the same scene as any model.
import { Locks } from "./locks.js";
import { Body } from "./body.js";

const text = async (u) => { const r = await fetch(u); if (!r.ok) throw new Error(`${u}: HTTP ${r.status}`); return r.text(); };
async function bytes(u, onBytes) {
  const r = await fetch(u); if (!r.ok) throw new Error(`${u}: HTTP ${r.status}`);
  if (!r.body) { const b = await r.arrayBuffer(); onBytes(b.byteLength); return b; }
  const reader = r.body.getReader(), parts = []; let n = 0;
  for (;;) { const { done, value } = await reader.read(); if (done) break; parts.push(value); n += value.length; onBytes(value.length); }
  const out = new Uint8Array(n); let o = 0; for (const p of parts) { out.set(p, o); o += p.length; } return out.buffer;
}
/** Data files start with a 16-byte text label. */
async function data(u, add) {
  if (!("packed" in document.documentElement.dataset)) return (await bytes(u, add)).slice(16);
  // Some hosts will not serve .bin files to everyone, so `pipeline/pack.py` can store them as compressed text instead.
  const text = new TextDecoder().decode(await bytes(u.replace(/\.bin$/, ".txt"), add)), raw = Uint8Array.from(atob(text), (c) => c.charCodeAt(0));
  return (await new Response(new Blob([raw]).stream().pipeThrough(new DecompressionStream("gzip"))).arrayBuffer()).slice(16);
}
const TYPES = { int16: Int16Array, uint8: Uint8Array, uint16: Uint16Array, uint32: Uint32Array };
export const TOTAL_BYTES = 18_000_000;

export class Character {
  id = "mara"; stage = "opaque";
  /** Load her and join a TelosHost. Resolves once she is drawable; rejects with the reason if the graphics card refuses her. */
  static async join(host, onProgress = () => {}) {
    const mara = await Character.load(onProgress); mara.host = host; mara.handle = host.addPass(mara);
    if (await mara.handle.ready !== "active") throw new Error(mara.handle.error ?? "removed"); return mara;
  }
  static async load(onProgress) {
    let got = 0; const add = (n) => onProgress(Math.min(1, (got += n) / TOTAL_BYTES));
    const [meta, face, guides, roots, locks, lguides, lroots, llocks, body, skin, detail, eye, bskin, bdetail, ...code] = await Promise.all([
      text("data/mara.json").then(JSON.parse), data(`data/face.bin`, add), data(`data/guides.bin`, add), data(`data/roots.bin`, add), data(`data/locks.bin`, add), data(`data/long-guides.bin`, add), data(`data/long-roots.bin`, add), data(`data/long-locks.bin`, add), data(`data/body.bin`, add),
      bytes("data/skin.jpg", add), bytes("data/detail.jpg", add), bytes("data/eye.jpg", add), bytes("data/bskin.jpg", add), bytes("data/bdetail.jpg", add),
      ...["common", "face-compute", "face", "eye", "hair", "loft", "grow-short", "grow-long", "sway", "body"].map((n) => text(`shaders/${n}.wgsl`))]);
    const images = await Promise.all([skin, detail, eye, bskin, bdetail].map((b) => createImageBitmap(new Blob([b], { type: "image/jpeg" }), { colorSpaceConversion: "none" })));
    return new Character(meta, { face, guides, roots, locks, lguides, lroots, llocks, body }, images, code);
  }
  constructor(meta, data, images, code) { Object.assign(this, { meta, assets: { data, images, code }, input: null, count: 0 }); }
  bounds() { const f = this.meta.body.floor; return { minimum: [-80, f, -40], maximum: [80, f + 175, 40] }; }
  setup({ owner }) {
    const { meta, assets: { data, images, code: [common, compute, face, eye, hair, loft, growShort, growLong, sway, bodyCode] } } = this;
    const { resources: R, device: D } = owner, S = GPUBufferUsage.STORAGE, U = GPUBufferUsage.UNIFORM, F = GPUShaderStage.FRAGMENT, V = GPUShaderStage.VERTEX, C = GPUShaderStage.COMPUTE;
    this.owner = owner; this.code = { common, face, eye, hair, loft, growShort, bodyCode };
    const arr = (n) => { const [t, o, c] = meta.arrays[n]; return new TYPES[t](data.face, o, c); }, K = meta.names.length, N = meta.pool, [cx, cy, cz] = meta.center;
    const decode = (src, i, out, o) => { out[o] = src[i] * meta.qp + cx; out[o + 1] = src[i + 1] * meta.qp + cy; out[o + 2] = src[i + 2] * meta.qp + cz; };

    // face points and slider offsets
    const pos = arr("pos"), ao = arr("ao"), base = new Float32Array(N * 4); for (let i = 0; i < N; i++) { decode(pos, i * 3, base, i * 4); base[i * 4 + 3] = ao[i] / 255; }
    const deltas = new Uint32Array(N * K * 2); for (let k = 0; k < K; k++) { const ix = arr(`ki${k}`), d = arr(`kd${k}`); ix.forEach((p, j) => { const o = (k * N + p) * 2; deltas[o] = (d[j * 3] & 0xffff) | (d[j * 3 + 1] << 16); deltas[o + 1] = d[j * 3 + 2] & 0xffff; }); }
    this.positions = R.buffer(base, S); this.normals = R.buffer(new Float32Array(N * 4), S); this.weights = R.buffer(new Float32Array(28), U);
    this.weightData = new Float32Array(28); new Uint32Array(this.weightData.buffer).set([N, K, meta.surf]);
    const u32 = (a) => new Uint32Array(a.buffer.slice(a.byteOffset, a.byteOffset + a.byteLength));
    const cm = R.module("mara-compute/1", compute), cl = D.createBindGroupLayout({ entries: [{ binding: 0, visibility: C, buffer: { type: "uniform" } }, ...[1, 2, 3, 4, 5].map((binding) => ({ binding, visibility: C, buffer: { type: "read-only-storage" } })), ...[6, 7].map((binding) => ({ binding, visibility: C, buffer: { type: "storage" } }))] });
    this.computeGroup = D.createBindGroup({ layout: cl, entries: [this.weights, R.buffer(base, S), R.buffer(deltas, S), R.buffer(u32(arr("tris")), S), R.buffer(u32(arr("csro")), S), R.buffer(u32(arr("csri")), S), this.positions, this.normals].map((buffer, binding) => ({ binding, resource: { buffer } })) });
    this.blend = ["blend", "normal"].map((entryPoint) => D.createComputePipeline({ layout: D.createPipelineLayout({ bindGroupLayouts: [cl] }), compute: { module: cm, entryPoint } }));

    // drawable face: point id + kind, uv
    const rp = arr("rvp"), ruv = arr("rvuv"), rm = arr("rvm"), rv = new Uint32Array(rp.length * 3); for (let i = 0; i < rp.length; i++) { rv[i * 3] = rp[i]; rv[i * 3 + 1] = ruv[i * 2] | (ruv[i * 2 + 1] << 16); rv[i * 3 + 2] = rm[i]; }
    this.faceVertices = R.buffer(rv, GPUBufferUsage.VERTEX); const ix = u32(arr("index")); this.faceIndex = R.buffer(ix, GPUBufferUsage.INDEX); this.faceCount = ix.length;

    // the body below the neck, its skeleton, and the shape corrections that belong to each pose
    const Bm = meta.body, BA = Bm.arrays, cutOut = (n) => data.body.slice(BA[n][0], BA[n][0] + BA[n][1] * (n === "index" ? 4 : 1)); this.body = new Body(Bm); this.bodyCount = BA.index[1];
    this.bodyVertices = R.buffer(new Uint8Array(cutOut("verts")), GPUBufferUsage.VERTEX); this.bodyIndex = R.buffer(new Uint32Array(cutOut("index")), GPUBufferUsage.INDEX); this.extra = new Float32Array(Bm.count * 3); this.bodyExtra = R.buffer(this.extra, GPUBufferUsage.VERTEX); this.joints = R.buffer(this.body.matrices, S);
    this.fixes = Object.fromEntries(Object.keys(Bm.poses).map((n) => { const [a, c] = BA["ci " + n], [b, d] = BA["cd " + n]; return [n, { at: new (Bm.count < 65536 ? Uint16Array : Uint32Array)(data.body, a, c), by: new Int16Array(data.body, b, d) }]; })); this.mix = {};

    // hair styles. Crop: a cubic Bezier per clump. Long: 14 points per clump, moved each frame with its locks.
    const vec = (src, count, stride) => { const o = new Float32Array(count * 4); for (let i = 0; i < count; i++) decode(src, i * stride, o, i * 4); return o; };
    const rootsOf = (buffer, n) => { const r16 = new Int16Array(buffer), roots = vec(r16, n, 6), rb = new Uint32Array(roots.buffer); for (let i = 0; i < n; i++) rb[i * 4 + 3] = (r16[i * 6 + 3] & 0xffff) | ((r16[i * 6 + 4] & 0xffff) << 16); return roots; };
    const L = meta.long, NP = L.points, words = 59, g16 = new Int16Array(data.lguides), g8 = new Uint8Array(data.lguides), rest = new Float32Array(L.clumps * NP * 4), pairs = new Uint32Array(L.clumps);
    for (let i = 0; i < L.clumps; i++) { for (let k = 0; k < NP; k++) { const o = (i * NP + k) * 4; decode(g16, i * words + k * 3, rest, o); rest[o + 3] = g8[i * words * 2 + NP * 7 + 6 + k] + g8[i * words * 2 + NP * 6 + 4 + k] / 256; } pairs[i] = (g16[i * words + NP * 3] & 0xffff) | (g16[i * words + NP * 3 + 1] << 16); }
    const spine = new Int16Array(data.llocks, 0, L.locks * NP * 3), spine4 = vec(spine, L.locks * NP, 3); this.locks = new Locks(spine4, L.locks, NP, L.t, L.body);
    this.moved = R.buffer(new Float32Array(L.locks * NP * 4), S); this.posed = R.buffer(rest, S); this.swayUniform = R.buffer(new Float32Array(20), U);
    { const m = R.module("mara-sway/1", sway), l = D.createBindGroupLayout({ entries: [{ binding: 0, visibility: C, buffer: { type: "uniform" } }, ...[1, 2, 3].map((binding) => ({ binding, visibility: C, buffer: { type: "read-only-storage" } })), { binding: 4, visibility: C, buffer: { type: "storage" } }] });
      this.swayPipe = D.createComputePipeline({ layout: D.createPipelineLayout({ bindGroupLayouts: [l] }), compute: { module: m, entryPoint: "sway" } }); this.swayGroup = D.createBindGroup({ layout: l, entries: [this.swayUniform, R.buffer(rest, S), R.buffer(pairs, S), this.moved, this.posed].map((buffer, binding) => ({ binding, resource: { buffer } })) }); this.swayPoints = L.clumps * NP; }
    // the Aetheris lofts each style was grown in: one tube of points per lock, plus its tip
    const lofts = (src, { locks: N, along: T, around: A }, sections, rowT) => { const P = new Float32Array(N * T * A * 3), vs = [], ix = []; for (let i = 0; i < N * T * A; i++) decode(src, i * 3, P, i * 3);
      for (let l = 0; l < N; l++) { const at = (t, a) => { const o = ((l * T + t) * A + (a + A) % A) * 3; return [P[o], P[o + 1], P[o + 2]]; }, first = vs.length / 9;
        for (let t = 0; t < T; t++) for (let a = 0; a < A; a++) { const p = at(t, a), u = at(t, a + 1), v = at(t, a - 1), w = at(Math.min(T - 1, t + 1), a), x = at(Math.max(0, t - 1), a), e = u.map((q, i) => q - v[i]), f = w.map((q, i) => q - x[i]), n = [e[1] * f[2] - e[2] * f[1], e[2] * f[0] - e[0] * f[2], e[0] * f[1] - e[1] * f[0]], h = Math.hypot(...n) || 1; vs.push(...p, n[0] / h, n[1] / h, n[2] / h, l + .5, t / (T - 1) * sections, rowT(t / (T - 1) * sections));
          if (t < T - 1) { const i = first + t * A, b = (a + 1) % A; ix.push(i + a, i + b, i + A + a, i + b, i + A + b, i + A + a); } }
        const o = at(T - 1, 0), u = at(T - 1, Math.floor(A / 3)), w = at(T - 1, Math.floor(2 * A / 3)), e = u.map((q, i) => q - o[i]), f = w.map((q, i) => q - o[i]), n = [e[1] * f[2] - e[2] * f[1], e[2] * f[0] - e[0] * f[2], e[0] * f[1] - e[1] * f[0]], h = Math.hypot(...n) || 1, c = vs.length / 9; for (let a = 0; a < A; a++) { vs.push(...at(T - 1, a), n[0] / h, n[1] / h, n[2] / h, l + .5, sections - .5, 1); if (a > 1) ix.push(c, c + a - 1, c + a); } }
      return { loftVertices: R.buffer(new Float32Array(vs), GPUBufferUsage.VERTEX), loftIndex: R.buffer(new Uint32Array(ix), GPUBufferUsage.INDEX), loftCount: ix.length }; };
    const cuts = [0, 1.2, 3, 5.5, 8.5, 12, 16, 20, 24, 28, 32], cut = (q) => { const i = Math.min(9, Math.floor(q)); return (cuts[i] + (cuts[i + 1] - cuts[i]) * (q - i)) / 32; };
    this.styles = {
      crop: { ...meta.hair, steps: 7, guides: R.buffer(vec(new Int16Array(data.guides), data.guides.byteLength / 6, 3), S), roots: R.buffer(rootsOf(data.roots, meta.hair.strands), S), grow: growShort, shadow: .45, width: 1, ...lofts(new Int16Array(data.locks), meta.hair, 3, (q) => q / 3) },
      long: { ...L, steps: 26, guides: this.posed, roots: R.buffer(rootsOf(data.lroots, L.strands), S), grow: growLong, shadow: .4, width: 1.5, sways: true, ...lofts(new Int16Array(data.llocks, L.locks * NP * 6), L, 10, cut) } };
    this.buildEyes();

    // textures, with mips for the big ones
    const tex = images.map((im) => this.texture(im)); this.shadow = R.texture({ label: "Mara shadow", size: [2048, 2048], format: "depth32float", usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING });
    const blank = R.texture({ size: [1, 1], format: "depth32float", usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.RENDER_ATTACHMENT });
    this.scene = R.buffer(new Float32Array(128), U); this.lit = R.buffer(new Float32Array(128), U); this.sceneData = new Float32Array(128);
    const gl = D.createBindGroupLayout({ entries: [{ binding: 0, visibility: V | F, buffer: { type: "uniform" } }, ...[1, 2, 3, 4].map((binding) => ({ binding, visibility: V, buffer: { type: "read-only-storage" } })), { binding: 5, visibility: F, texture: { sampleType: "depth" } }, { binding: 6, visibility: F, sampler: { type: "comparison" } }, { binding: 7, visibility: F, sampler: {} }, ...[8, 9, 10].map((binding) => ({ binding, visibility: F, texture: {} })), { binding: 11, visibility: V | F, buffer: { type: "read-only-storage" } }] });
    const linear = D.createSampler({ magFilter: "linear", minFilter: "linear", mipmapFilter: "linear", maxAnisotropy: 8, addressModeU: "repeat" }), cmp = D.createSampler({ compare: "less", magFilter: "linear", minFilter: "linear" });
    const group = (depth, guides, roots, maps = tex.slice(0, 3), scene = this.scene) => D.createBindGroup({ layout: gl, entries: [...[scene, this.positions, this.normals, guides, roots].map((buffer, binding) => ({ binding, resource: { buffer } })), { binding: 5, resource: depth.createView() }, { binding: 6, resource: cmp }, { binding: 7, resource: linear }, ...maps.map((t, i) => ({ binding: 8 + i, resource: t.createView() })), { binding: 11, resource: { buffer: this.joints } }] });
    for (const y of Object.values(this.styles)) { y.group = group(this.shadow, y.guides, y.roots); y.shadowGroup = group(blank, y.guides, y.roots); y.casterGroup = group(blank, y.guides, y.roots, undefined, this.lit); y.loftGroup = y.sways ? group(this.shadow, this.moved, y.roots) : y.group; }
    this.bodyGroup = group(this.shadow, this.styles.crop.guides, this.styles.crop.roots, [tex[3], tex[4], tex[2]]);
    const sl = D.createBindGroupLayout({ entries: [{ binding: 0, visibility: V, buffer: { type: "uniform" } }] });
    this.sets = [meta.brow, meta.lash].map(([first, count, steps], kind) => ({ count, steps, group: D.createBindGroup({ layout: sl, entries: [{ binding: 0, resource: { buffer: R.buffer(new Uint32Array([first, count, steps, kind]), U) } }] }) }));

    this.layouts = [gl, sl];
  }
  pipelines({ device: D, resources: R, format, sampleCount }) {
    const { common, face, eye, hair, loft, growShort, bodyCode } = this.code, [gl, sl] = this.layouts, Bm = this.meta.body;
    const one = D.createPipelineLayout({ bindGroupLayouts: [gl] }), two = D.createPipelineLayout({ bindGroupLayouts: [gl, sl] }), mod = (id, c) => R.module(`mara-${id}/1`, common + c);
    const faceLayout = [{ arrayStride: 12, attributes: [{ shaderLocation: 0, offset: 0, format: "uint32" }, { shaderLocation: 1, offset: 4, format: "unorm16x2" }, { shaderLocation: 2, offset: 8, format: "uint32" }] }], eyeLayout = [{ arrayStride: 24, attributes: [{ shaderLocation: 0, offset: 0, format: "float32x3" }, { shaderLocation: 1, offset: 12, format: "float32x3" }] }];
    const make = (key, module, vs, fs, buffers, { strip = false, layout = one, soft = false, fade = soft } = {}) => R.pipeline(JSON.stringify(["mara-" + key, fs ? sampleCount : 1]), () => D.createRenderPipeline({
      label: key, layout, vertex: { module, entryPoint: vs, buffers }, fragment: fs ? { module, entryPoint: fs, targets: [{ format, ...(fade ? { blend: { color: { srcFactor: "src-alpha", dstFactor: "one-minus-src-alpha" }, alpha: { srcFactor: "one", dstFactor: "one" } } } : {}) }] } : undefined, primitive: { topology: strip ? "triangle-strip" : "triangle-list", cullMode: "none" },
      multisample: { count: fs ? sampleCount : 1 }, depthStencil: { format: "depth32float", depthWriteEnabled: !soft, depthCompare: "less", ...(fs || strip ? {} : { depthBias: 2, depthBiasSlopeScale: 2 }) } }));
    const mf = mod("face", face), mb = mod("body", `const BODY_STEP = ${Bm.qp}; const BODY_CENTRE = vec3f(${Bm.center.join(", ")});\n` + face + bodyCode), me = mod("eye", eye), mh = mod("hair-crop", growShort + hair), hairOpt = { strip: true };
    const bodyLayout = [{ arrayStride: 24, attributes: [["sint16x4", 0], ["snorm8x4", 8], ["unorm16x2", 12], ["uint8x4", 16], ["unorm8x4", 20]].map(([format, offset], shaderLocation) => ({ shaderLocation, offset, format })) }, { arrayStride: 12, attributes: [{ shaderLocation: 5, offset: 0, format: "float32x3" }] }];
    this.pipes = { body: make("body", mb, "bodyVertex", "bodyFragment", bodyLayout), bodyShadow: make("bodyShadow", mb, "bodyShadow", null, bodyLayout), floor: make("floor", mb, "floorVertex", "floorFragment", [], { soft: true }), box: make("box", mb, "boxVertex", "boxFragment", []), boxShadow: make("boxShadow", mb, "boxShadow", null, []), face: make("face", mf, "vertex", "fragment", faceLayout), faceShadow: make("faceShadow", mf, "shadowVertex", null, faceLayout), eye: make("eye", me, "vertex", "fragment", eyeLayout), fine: make("fine", mh, "faceStrand", "faceStrandFragment", [], { ...hairOpt, layout: two, soft: true }) };

    for (const [name, y] of Object.entries(this.styles)) { const m = name === "crop" ? mh : mod("hair-" + name, y.grow + hair);
      y.hair = make("hair-" + name, m, "vertex", "fragment", [], hairOpt); y.hairShadow = make("hairShadow-" + name, m, "shadowVertex", null, [], { strip: true });
      y.loft = make("loft-" + name, mod("loft-" + name, y.grow + loft), "vertex", "fragment", [{ arrayStride: 36, attributes: [0, 12, 24].map((offset, shaderLocation) => ({ shaderLocation, offset, format: "float32x3" })) }]); }
  }
  /** Eyeball with a raised cornea, built around its own gaze axis (+Z). */
  buildEyes() {
    const R0 = 1.265, A = 72, B = 64, out = [], ix = [], rad = (t) => R0 + 0.012 + 0.09 * Math.cos(Math.min(t / (Math.PI / 6), 1) * Math.PI / 2) ** 1.4, at = (t, f) => [rad(t) * Math.sin(t) * Math.cos(f), rad(t) * Math.sin(t) * Math.sin(f), rad(t) * Math.cos(t)];
    for (let i = 0; i <= A; i++) for (let j = 0; j <= B; j++) { const t = (i / A) ** 1.3 * 2.2, f = (j / B) * 2 * Math.PI, e = 1e-3, d = (rad(t + e) - rad(Math.max(0, t - e))) / (t < e ? e + t : 2 * e) / rad(t), nt = Math.sin(t) - d * Math.cos(t), nz = Math.cos(t) + d * Math.sin(t), l = Math.hypot(nt, nz); out.push(...at(t, f), nt / l * Math.cos(f), nt / l * Math.sin(f), nz / l); if (i < A && j < B) { const a = i * (B + 1) + j; ix.push(a, a + B + 1, a + 1, a + 1, a + B + 1, a + B + 2); } }
    this.eyeVertices = this.owner.resources.buffer(new Float32Array(out), GPUBufferUsage.VERTEX); this.eyeIndex = this.owner.resources.buffer(new Uint32Array(ix), GPUBufferUsage.INDEX); this.eyeCount = ix.length;
    this.eyeRest = this.meta.eyes.map((e) => { const z = e.slice(3), l = Math.hypot(z[0], z[2]), x = [z[2] / l, 0, -z[0] / l]; return { c: e.slice(0, 3), x, y: [z[1] * x[2] - z[2] * x[1], z[2] * x[0] - z[0] * x[2], z[0] * x[1] - z[1] * x[0]], z }; });
  }
  texture(image) {
    const D = this.owner.device, levels = Math.floor(Math.log2(Math.max(image.width, image.height))) + 1, format = "rgba8unorm", t = this.owner.resources.texture({ size: [image.width, image.height], format, mipLevelCount: levels, usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST | GPUTextureUsage.RENDER_ATTACHMENT });
    D.queue.copyExternalImageToTexture({ source: image }, { texture: t }, [image.width, image.height]);
    this.mip ??= (() => { const m = this.owner.resources.module("mara-mip/1", `@group(0) @binding(0) var t: texture_2d<f32>; @group(0) @binding(1) var s: sampler; struct O { @builtin(position) p: vec4f, @location(0) u: vec2f }
      @vertex fn v(@builtin(vertex_index) i: u32) -> O { let c = vec2f(f32((i << 1u) & 2u), f32(i & 2u)); return O(vec4f(c*vec2f(2.0, -2.0) + vec2f(-1.0, 1.0), 0.0, 1.0), c); } @fragment fn f(i: O) -> @location(0) vec4f { return textureSample(t, s, i.u); }`); return { p: D.createRenderPipeline({ layout: "auto", vertex: { module: m, entryPoint: "v" }, fragment: { module: m, entryPoint: "f", targets: [{ format }] } }), s: D.createSampler({ magFilter: "linear", minFilter: "linear" }) }; })();
    const e = D.createCommandEncoder(); for (let l = 1; l < levels; l++) { const p = e.beginRenderPass({ colorAttachments: [{ view: t.createView({ baseMipLevel: l, mipLevelCount: 1 }), loadOp: "clear", storeOp: "store" }] }); p.setPipeline(this.mip.p); p.setBindGroup(0, D.createBindGroup({ layout: this.mip.p.getBindGroupLayout(0), entries: [{ binding: 0, resource: t.createView({ baseMipLevel: l - 1, mipLevelCount: 1 }) }, { binding: 1, resource: this.mip.s }] })); p.draw(3); p.end(); }
    D.queue.submit([e.finish()]); return t;
  }
  /** Blend the pose corrections: only touched while the mix of poses is changing. */
  correct(mix) {
    if (Object.keys(this.fixes).every((n) => Math.abs((mix[n] ?? 0) - (this.mix[n] ?? 0)) < 1e-4)) return; this.mix = { ...mix }; this.extra.fill(0);
    for (const [n, { at, by }] of Object.entries(this.fixes)) { const w = (mix[n] ?? 0) / 4000; if (w < 1e-7) continue; for (let i = 0; i < at.length; i++) { const o = at[i] * 3; this.extra[o] += w * by[i * 3]; this.extra[o + 1] += w * by[i * 3 + 1]; this.extra[o + 2] += w * by[i * 3 + 2]; } }
    this.owner.device.queue.writeBuffer(this.bodyExtra, 0, this.extra);
  }
  /** weights: one number per slider. state: gaze, head turn, light angle, hair settings. Returns how many hairs were grown. */
  render(weights, state, time) { this.input = { weights, state, time }; this.host.render(); return this.count; }
  prepare({ camera, projection, encoder, width, height, dpr, device }) {
    if (!this.input) return; const { weights, state, time } = this.input, F = { width: width * dpr, height: height * dpr }, q = device.queue, s = this.sceneData, norm = (a) => { const l = Math.hypot(...a); return a.map((x) => x / l); };
    this.weightData.set(weights, 4); q.writeBuffer(this.weights, 0, this.weightData);
    const a = state.light, dir = (yaw, y, z = 1) => norm([Math.sin(yaw) * z, y, Math.cos(yaw) * z]), key = dir(a, 0.62), rim = dir(a + 3.0, 0.45), side = dir(a + 1.5, -0.05), back = dir(a - 1.7, 0.7);
    // orthographic light camera around the head
    const x = norm([key[2], 0, -key[0]]), y = [key[1] * x[2] - key[2] * x[1], key[2] * x[0] - key[0] * x[2], key[0] * x[1] - key[1] * x[0]], far = Math.max(0, Math.min(1, (Math.hypot(camera.position.x - camera.target.x, camera.position.y - camera.target.y, camera.position.z - camera.target.z) - 130) / 170)), h = 22 + 73 * far, deep = 60 + 190 * far, seat = state.seat = this.body.update(state.pose), carried = [0, 1, 2].map((r) => seat.d[r * 3 + 1] * 154 + seat.d[r * 3 + 2] * 2 + seat.t[r]), c = carried.map((v, i) => v + ([0, 98, 2][i] - v) * far), o = [x, y, key].map((v) => v[0] * c[0] + v[1] * c[1] + v[2] * c[2]);
    s.set(projection.elements, 0); s.set([x[0] / h, y[0] / h, -key[0] / deep, 0, x[1] / h, y[1] / h, -key[1] / deep, 0, x[2] / h, y[2] / h, -key[2] / deep, 0, -o[0] / h, -o[1] / h, 0.5 + o[2] / deep, 1], 16);
    const cut = this.styles[state.style] ?? this.styles.crop, count = Math.max(1, Math.round(cut.strands * state.hair)), P = camera.position;
    s.set([P.x, P.y, P.z, state.mouth, F.width, F.height, F.height / (2 * Math.tan(camera.fov * Math.PI / 360)), time, state.yaw, state.pitch, state.roll, cut.sways ? 1 : 0, ...key, (.036 + .12 * far) / deep, 2.0, 1.72, 1.46, 0, ...rim, 0, 0.72, 0.9, 1.15, 0, ...(state.fill ? side : back), 0, 0.30, 0.34, 0.42, 0, 0.27, 0.30, 0.36, 0, 0.10, 0.085, 0.08, 0, 0.0115 * cut.width / Math.sqrt(state.hair) * state.width, state.clump, 260 * deep / 60, 1 / deep], 32);
    this.eyeRest.forEach((e, i) => { const cy = Math.cos(state.gaze[0]), sy = Math.sin(state.gaze[0]), cp = Math.cos(state.gaze[1]), sp = Math.sin(state.gaze[1]), r = (v) => { const p = [v[0], cp * v[1] - sp * v[2], sp * v[1] + cp * v[2]]; return [cy * p[0] + sy * p[2], p[1], -sy * p[0] + cy * p[2]]; }; s.set([...e.c, 0, ...r(e.x), 0, ...r(e.y), 0, ...r(e.z), 0], 80 + i * 16); });
    const rows = [0, 1, 2].flatMap((r) => [...seat.d.slice(r * 3, r * 3 + 3), seat.t[r]]), sit = state.sit ?? 0; s.set([...rows, this.meta.body.floor, this.meta.body.seatHeight * sit, -4, 0], 112); q.writeBuffer(this.joints, 0, this.body.matrices); this.correct(state.mix);
    q.writeBuffer(this.scene, 0, s);

    const e = encoder, cp = e.beginComputePass(); cp.setBindGroup(0, this.computeGroup); cp.setPipeline(this.blend[0]); cp.dispatchWorkgroups(Math.ceil(this.meta.pool / 64)); cp.setPipeline(this.blend[1]); cp.dispatchWorkgroups(Math.ceil(this.meta.surf / 64));
    if (cut.sways) { this.locks.arms(this.body.bars(), this.body.restBars); this.locks.step(state, time); q.writeBuffer(this.moved, 0, this.locks.offset); const u = new Float32Array([state.yaw, state.pitch, state.roll, 0, 0, 0, 0, 0, ...rows]); new Uint32Array(u.buffer).set([this.swayPoints, this.meta.long.points], 4); q.writeBuffer(this.swayUniform, 0, u); cp.setBindGroup(0, this.swayGroup); cp.setPipeline(this.swayPipe); cp.dispatchWorkgroups(Math.ceil(this.swayPoints / 64)); }
    cp.end();
    this.count = count; this.now = { cut, sit, count, lofts: state.lofts };
    const sp = e.beginRenderPass({ colorAttachments: [], depthStencilAttachment: { view: this.shadow.createView(), depthClearValue: 1, depthLoadOp: "clear", depthStoreOp: "store" } }); this.depthOnly(sp, cut.shadowGroup); sp.end();
  }
  depthOnly(p, group) {
    const { cut, sit, count } = this.now; p.setBindGroup(0, group);
    p.setPipeline(this.pipes.faceShadow); p.setVertexBuffer(0, this.faceVertices); p.setIndexBuffer(this.faceIndex, "uint32"); p.drawIndexed(this.faceCount);
    p.setPipeline(this.pipes.bodyShadow); p.setVertexBuffer(0, this.bodyVertices); p.setVertexBuffer(1, this.bodyExtra); p.setIndexBuffer(this.bodyIndex, "uint32"); p.drawIndexed(this.bodyCount);
    if (sit > .01) { p.setPipeline(this.pipes.boxShadow); p.draw(36); } p.setPipeline(cut.hairShadow); p.draw(cut.steps * 2, Math.min(count, Math.round(cut.strands * cut.shadow)));
  }
  /** Onto the host's own shadow map, so she shades the models around her. */
  castShadow(p, { projection, device }) {
    if (!this.now) return; const s = this.sceneData.slice(); s.set(projection.elements, 16); device.queue.writeBuffer(this.lit, 0, s); this.depthOnly(p, this.now.cut.casterGroup);
  }
  draw(p) {
    if (!this.now) return; const { cut, sit, count, lofts } = this.now;
    p.setBindGroup(0, this.bodyGroup); if (!this.host.presentation?.shadows) { p.setPipeline(this.pipes.floor); p.draw(6); } if (sit > .01) { p.setPipeline(this.pipes.box); p.draw(36); }
    p.setPipeline(this.pipes.body); p.setVertexBuffer(0, this.bodyVertices); p.setVertexBuffer(1, this.bodyExtra); p.setIndexBuffer(this.bodyIndex, "uint32"); p.drawIndexed(this.bodyCount); p.setBindGroup(0, cut.group);
    p.setPipeline(this.pipes.face); p.setVertexBuffer(0, this.faceVertices); p.setIndexBuffer(this.faceIndex, "uint32"); p.drawIndexed(this.faceCount);
    p.setPipeline(this.pipes.eye); p.setVertexBuffer(0, this.eyeVertices); p.setIndexBuffer(this.eyeIndex, "uint32"); p.drawIndexed(this.eyeCount, 2);
    p.setPipeline(this.pipes.fine); for (const f of this.sets) { p.setBindGroup(1, f.group); p.draw(f.steps * 2, f.count); }
    if (lofts) { p.setBindGroup(0, cut.loftGroup); p.setPipeline(cut.loft); p.setVertexBuffer(0, cut.loftVertices); p.setIndexBuffer(cut.loftIndex, "uint32"); p.drawIndexed(cut.loftCount); } else { p.setPipeline(cut.hair); p.draw(cut.steps * 2, count); }
  }
}
