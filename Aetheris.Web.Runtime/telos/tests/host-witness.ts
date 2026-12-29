// Browser check of what unit tests cannot see: shared draws, culling, custom passes and shadows on a real WebGPU device.
import { BoxGeometry, Matrix4 } from "three";
import { TelosHost, materialFromAppearance } from "../src/index.js";
import type { TelosMesh, TelosLine, TelosPass, TelosPresentation } from "../src/index.js";

declare global { interface Window { telosHost: unknown } }
const errors: string[] = [], results: Record<string, unknown> = {};
const check = (value: unknown, message: string) => { if (!value) throw new Error(message); };
const presentation: TelosPresentation = {
  id: "witness", backdrop: { kind: "studio", base: [0.08, 0.1, 0.12], accent: [0.2, 0.3, 0.35], intensity: 0.4, vignette: 0.2 },
  lighting: { ambient: 0.05, exposure: 0.8, sky: [0.6, 0.7, 0.9], ground: [0.2, 0.18, 0.15], hemisphere: 0.5, key: [0.5, 1, 0.4], keyColor: [1, 0.95, 0.9], keyIntensity: 1.4,
    fill: [-0.7, 0.3, 0.2], fillColor: [0.5, 0.6, 1], fillIntensity: 0.2, rim: [0.6, 0.8, 1], rimIntensity: 0.2, selection: [1, 0.6, 0.1] },
  grid: { minor: [0.4, 0.4, 0.4], major: [0.6, 0.6, 0.6], minorOpacity: 0.1, majorOpacity: 0.2, majorStep: 5, targetCells: 12, maxLines: 20, extentScale: 1, offset: 0 },
};
/** A lit square above the model. Each `broken` value sabotages one stage. */
function square(id: string, broken?: "setup" | "wgsl" | "format" | "draw" | "binding"): TelosPass {
  let color: GPURenderPipeline, depth: GPURenderPipeline, group: GPUBindGroup, uniform: GPUBuffer;
  return {
    id,
    bounds: () => ({ minimum: [-2, 2, -2], maximum: [2, 2.01, 2] }),
    setup({ resources }) {
      if (broken === "setup") throw new Error("setup refused");
      uniform = resources.buffer(new Float32Array([2, 2, 0, 0]), GPUBufferUsage.UNIFORM);
    },
    pipelines({ device, frameCode, frameLayout, format, depthFormat, sampleCount }) {
      const module = device.createShaderModule({ code: frameCode + (broken === "wgsl" ? "fn nonsense( {" : "") + `
        @group(1) @binding(0) var<uniform> size: vec4<f32>;
        struct V { @builtin(position) clip: vec4<f32>, @location(0) world: vec3<f32> }
        @vertex fn vertex(@builtin(vertex_index) i: u32) -> V {
          let q = array<vec2<f32>, 6>(vec2(-1.0), vec2(1.0, -1.0), vec2(1.0), vec2(-1.0), vec2(1.0), vec2(-1.0, 1.0))[i];
          let world = vec3(q.x * size.x, 2.0, q.y * size.x); return V(telos.viewProjection * vec4(world, 1.0), world); }
        @fragment fn fragment(v: V) -> @location(0) vec4<f32> {
          return vec4(telosDisplay(vec3(0.8, 0.2, 0.1) * (telosHemisphere(vec3(0.0, 1.0, 0.0)) + telos.keyColor.rgb * telosShadow(v.world, vec3(0.0, 1.0, 0.0)))), 1.0); }` });
      const own = device.createBindGroupLayout({ entries: [{ binding: 0, visibility: GPUShaderStage.VERTEX, buffer: {} }] });
      const layout = device.createPipelineLayout({ bindGroupLayouts: [frameLayout, own] });
      const depthStencil: GPUDepthStencilState = { format: depthFormat, depthWriteEnabled: true, depthCompare: "less" };
      color = device.createRenderPipeline({ layout, vertex: { module, entryPoint: "vertex" }, depthStencil, multisample: { count: sampleCount },
        fragment: { module, entryPoint: "fragment", targets: [{ format: broken === "format" ? "rgba16float" : format }] } });
      depth = device.createRenderPipeline({ layout, vertex: { module, entryPoint: "vertex" }, depthStencil });
      group = device.createBindGroup({ layout: own, entries: [{ binding: 0, resource: { buffer: uniform } }] });
    },
    draw(pass) {
      if (broken === "draw") throw new Error("draw refused");
      pass.setPipeline(color);
      if (broken !== "binding") pass.setBindGroup(1, group);
      pass.draw(6);
    },
    castShadow(pass) { pass.setPipeline(depth); pass.setBindGroup(1, group); pass.draw(6); },
    dispose({ resources }) { if (uniform) resources.release(uniform); },
  };
}
try {
  const host = await TelosHost.create(document.querySelector("canvas")!, (message) => errors.push(message));
  host.invalidate = () => {};
  host.resize(512, 384, 1);
  host.camera.position.set(9, 9, 13);
  host.camera.near = 0.1; host.camera.far = 200;
  host.camera.update();
  const cube = new BoxGeometry(1, 1, 1);
  const definition = (id: string, x: number, y: number, z: number) => ({ id, positions: cube.attributes.position.array.map((v, i) => v * [x, y, z][i % 3]),
    normals: cube.attributes.normal.array, indices: cube.index!.array });
  const bolt = definition("bolt", 0.5, 1, 0.5), meshes: TelosMesh[] = [], lines: TelosLine[] = [];
  meshes.push({ definition: definition("plate", 12, 0.2, 12), transform: new Matrix4().makeTranslation(0, -0.6, 0).elements, identity: { occurrenceId: "plate" }, material: materialFromAppearance({ color: "#999" }) });
  for (let i = 0; i < 100; i++) {
    const transform = new Matrix4().makeTranslation((i % 10) - 4.5, 0, Math.floor(i / 10) - 4.5).elements, identity = { occurrenceId: "bolt" + i };
    meshes.push({ definition: bolt, transform, identity, material: materialFromAppearance({ color: i % 2 ? "#6a7f9a" : "#9a7f6a" }), selected: i === 7 });
    for (let edge = 0; edge < 4; edge++) lines.push({ id: `${i}:${edge}`, points: [-0.25, edge / 4, 0.25, 0.25, edge / 4, 0.25], transform, identity: { ...identity, edgeId: edge } });
  }
  const shoot = async () => { host.render(); const pixels = host.readPixels(); await host.owner.device.queue.onSubmittedWorkDone(); return pixels; };
  const differs = (a: Uint8Array, b: Uint8Array) => a.reduce((n, v, i) => n + (Math.abs(v - b[i]) > 2 ? 1 : 0), 0);
  const settle = async () => { await host.owner.device.queue.onSubmittedWorkDone(); await new Promise((done) => setTimeout(done, 50)); };

  host.setPresentation(presentation);
  host.setScene({ meshes, lines, fields: [] });
  const plain = await shoot();
  results.batched = { draws: host.metrics.draws, instances: host.metrics.instances, occurrences: meshes.length, lines: lines.length };
  check(host.metrics.draws === 3, "two definitions and one line style must take three draws, took " + host.metrics.draws);

  const { bounds } = (host as unknown as { surfaces: { bounds: unknown[] } }).surfaces;
  host.camera.position.set(1, 1, 2); host.camera.target.set(0, 0, -4); host.camera.update();
  const culled = await shoot(), skipped = host.metrics.culled;
  bounds.fill(undefined);
  host.camera.position.x += 1e-9; host.camera.update();
  const everything = await shoot();
  results.culling = { skipped };
  check(skipped > 20 && host.metrics.culled === 0, "culling did not engage");
  check(differs(culled, everything) === 0, "culling changed the picture");
  host.setScene({ meshes, lines, fields: [] });
  host.camera.position.set(9, 9, 13); host.camera.target.set(0, 0, 0); host.camera.update();

  const failures: Record<string, unknown> = {};
  for (const broken of ["setup", "wgsl", "format", "draw", "binding"] as const) {
    const handle = host.addPass(square(broken, broken));
    await handle.ready;
    host.render();
    await settle();
    failures[broken] = handle.error?.split("\n")[0];
    check(handle.status === "failed" && handle.error, broken + " was not contained");
    check(!host.owner.stopped && differs(plain, await shoot()) === 0, broken + " disturbed the viewport");
  }
  results.failures = failures;

  const handle = host.addPass(square("square"));
  check((await handle.ready) === "active", "a sound pass must run: " + handle.error);
  const drawn = await shoot();
  check(differs(plain, drawn) > 1000, "the custom pass drew nothing");
  host.setPresentation({ ...presentation, shadows: { strength: 1 } });
  const shaded = await shoot();
  let darker = 0, lighter = 0;
  for (let i = 0; i < shaded.length; i += 4) { const d = shaded[i + 1] - drawn[i + 1]; if (d < -8) darker++; if (d > 8) lighter++; }
  results.shadows = { darker, lighter };
  check(darker > 1500 && lighter === 0, "shadows must darken, and only darken");
  host.setPresentation({ ...presentation, shadows: { strength: 1 }, shading: "physical" });
  check(differs(shaded, await shoot()) > 1000, "physical shading had no effect");
  host.setPresentation(presentation);
  host.setAA("None"); await settle();
  check(handle.status === "active", "a pass must survive an antialiasing change");
  host.setAA("SpatialOnly"); await settle();
  check(differs(drawn, await shoot()) === 0, "returning to four samples changed the picture");
  handle.remove();
  check(differs(plain, await shoot()) === 0, "removing the pass left something behind");
  const { resources } = host.owner;
  host.dispose();
  check(resources.buffers.size === 0 && resources.textures.size === 0, "resources retained after disposal");
  check(!errors.length, errors.join("\n"));
  window.telosHost = { status: "PASS", results };
} catch (error) {
  window.telosHost = { status: "FAIL", error: String(error), results, errors };
}
document.querySelector("pre")!.textContent = JSON.stringify(window.telosHost, null, 2);
