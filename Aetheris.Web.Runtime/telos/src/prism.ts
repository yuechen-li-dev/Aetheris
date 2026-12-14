import type { TelosDevice } from "./device.js";
import type { ResidentPrism } from "./contracts.js";
import { loadPrismShader } from "./shaderSources.js";

export async function prismPipeline(owner: TelosDevice) {
  if (owner.adapter.info?.isFallbackAdapter) return;
  const code = await loadPrismShader();
  const device = owner.device;
  device.pushErrorScope("validation");
  try {
    const module = owner.resources.module("telos-prism", code);
    return await device.createComputePipelineAsync({
      layout: "auto", compute: { module, entryPoint: "resident" },
    });
  } finally {
    await device.popErrorScope();
  }
}

export function prismLayout(plan: ResidentPrism, limits: GPUSupportedLimits) {
  const columns = plan.input.byteLength / 32;
  const vertices = plan.positions.length / 3;
  const triangles = plan.indices.length / 3;
  const groups = Math.ceil(Math.max(vertices, triangles, columns) / 64);
  const capWords = 2 + plan.positions.length + plan.indices.length;
  const stride = (vertices + columns) * 6 * 4;
  const count = plan.indices.length * 2 + plan.sideIndices;
  const size = 2 * stride + count * 4;
  if (![columns, vertices, triangles, plan.sideIndices / 6].every(n => Number.isSafeInteger(n) && n > 0)
      || groups > limits.maxComputeWorkgroupsPerDimension
      || Math.max(plan.input.byteLength, capWords * 4, size) >
        Math.min(limits.maxBufferSize, limits.maxStorageBufferBindingSize)) return;
  return { groups, capWords, stride, count, size };
}

/** Queue before the first render. Only the combined output lives past submission.
 * No mapping, device handoff, or queue fence in the display path. */
export function dispatchPrism(owner: TelosDevice, pipeline: GPUComputePipeline,
  plan: ResidentPrism, failed: (message: string) => void) {
  const { device, resources } = owner;
  const layout = prismLayout(plan, device.limits);
  if (!layout) return;
  const { groups, capWords, stride, count, size } = layout;
  const cap = new Uint32Array(capWords);
  cap[0] = plan.positions.length / 3;
  cap[1] = plan.indices.length;
  new Float32Array(cap.buffer, 8).set(plan.positions);
  cap.set(plan.indices, 2 + plan.positions.length);
  let source: GPUBuffer | undefined, base: GPUBuffer | undefined, output: GPUBuffer | undefined;
  device.pushErrorScope("out-of-memory");
  device.pushErrorScope("validation");
  try {
    source = resources.buffer(new Uint32Array(plan.input), GPUBufferUsage.STORAGE);
    base = resources.buffer(cap, GPUBufferUsage.STORAGE);
    output = device.createBuffer({
      label: "telos-prism", size,
      usage: GPUBufferUsage.STORAGE | GPUBufferUsage.VERTEX | GPUBufferUsage.INDEX,
    });
    const group = device.createBindGroup({
      layout: pipeline.getBindGroupLayout(0),
      entries: [source, output, base].map((buffer, binding) => ({ binding, resource: { buffer } })),
    });
    const encoder = device.createCommandEncoder();
    const pass = encoder.beginComputePass();
    pass.setPipeline(pipeline);
    pass.setBindGroup(0, group);
    pass.dispatchWorkgroups(groups);
    pass.end();
    device.queue.submit([encoder.finish()]);
    resources.buffers.add(output);
    return { positions: output, normals: output, indices: output, stride, count,
      uploadBytes: plan.input.byteLength + cap.byteLength };
  } catch (error) {
    output?.destroy();
    queueMicrotask(() => failed(String(error)));
    return;
  } finally {
    if (source) resources.release(source);
    if (base) resources.release(base);
    void Promise.all([device.popErrorScope(), device.popErrorScope()]).then(errors => {
      const error = errors.find(Boolean);
      if (error) failed(error.message);
    }).catch(error => failed(String(error)));
  }
}
