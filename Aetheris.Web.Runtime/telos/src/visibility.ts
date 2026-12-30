import type { TelosFrame } from "./device.js";

// Optional scheduling hints. Query after opaque geometry, before topology,
// grid, selection and annotations. Only a bit per occurrence crosses back.
export function recordVisibility(frame: TelosFrame, bounds: Float32Array<ArrayBuffer>) {
  const { device, resources, sampleCount, shaders } = frame.owner;
  const count = bounds.length / 5;
  const pipeline = resources.pipeline(JSON.stringify(["visibility", sampleCount]), () =>
    device.createRenderPipeline({
      layout: "auto",
      vertex: {
        module: resources.module("telos-mesh/2", shaders.frame + shaders.mesh),
        entryPoint: "visibilityProxy",
        buffers: [{ arrayStride: 20, stepMode: "instance", attributes: [
          { shaderLocation: 0, offset: 0, format: "float32x4" },
          { shaderLocation: 1, offset: 16, format: "float32" },
        ] }],
      },
      primitive: { topology: "triangle-strip" },
      multisample: { count: sampleCount },
      depthStencil: { format: "depth32float", depthWriteEnabled: false, depthCompare: "less-equal" },
    }));
  const queries = device.createQuerySet({ type: "occlusion", count });
  const vertices = device.createBuffer({ size: bounds.byteLength, usage: GPUBufferUsage.VERTEX | GPUBufferUsage.COPY_DST });
  const size = count * 8;
  const results = device.createBuffer({ size, usage: GPUBufferUsage.QUERY_RESOLVE | GPUBufferUsage.COPY_SRC });
  const copy = device.createBuffer({ size, usage: GPUBufferUsage.MAP_READ | GPUBufferUsage.COPY_DST });
  device.queue.writeBuffer(vertices, 0, bounds);
  const pass = frame.encoder.beginRenderPass({
    label: "Pending visibility", colorAttachments: [], occlusionQuerySet: queries,
    depthStencilAttachment: { view: frame.depthView, depthReadOnly: true },
  });
  pass.setPipeline(pipeline);
  pass.setVertexBuffer(0, vertices);
  for (let i = 0; i < count; i++) {
    pass.beginOcclusionQuery(i);
    pass.draw(4, 1, 0, i);
    pass.endOcclusionQuery();
  }
  pass.end();
  frame.encoder.resolveQuerySet(queries, 0, count, results, 0);
  frame.encoder.copyBufferToBuffer(results, 0, copy, 0, size);
  // Start mapping only after frame.end has submitted the copy.
  return async () => {
    try {
      await copy.mapAsync(GPUMapMode.READ);
      return Array.from(new BigUint64Array(copy.getMappedRange()), value => value !== 0n);
    } finally {
      copy.destroy();
      results.destroy();
      vertices.destroy();
      queries.destroy();
    }
  };
}
