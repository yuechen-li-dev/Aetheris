// The kernel admits complete straight extrusions and owns boundary sampling,
// face identity and the constrained cap triangulation. Batch all independent
// side strips for a model into one dispatch and one readback.
async function devicePipeline() {
  const adapter = await globalThis.navigator?.gpu?.requestAdapter({ powerPreference: 'high-performance' });
  if (!adapter || adapter.info?.isFallbackAdapter) throw new Error('No hardware WebGPU adapter');
  const response = await fetch(new URL('./prism.wgsl', import.meta.url));
  if (!response.ok) throw new Error('Cannot load extrusion shader');
  const code = await response.text();
  const timestamps = adapter.features.has('timestamp-query');
  const device = await adapter.requestDevice({ requiredFeatures: timestamps ? ['timestamp-query'] : [] });
  try {
    const pipeline = await device.createComputePipelineAsync({
      layout: 'auto',
      compute: { module: device.createShaderModule({ code }), entryPoint: 'extrude' }
    });
    return { device, pipeline, timestamps };
  } catch (error) {
    device.destroy();
    throw error;
  }
}

async function dispatch({ device, pipeline, timestamps }, input, size, stats) {
  const count = input.byteLength / 32;
  if (
    Math.max(input.byteLength, size) > device.limits.maxStorageBufferBindingSize ||
    Math.ceil(count / 64) > device.limits.maxComputeWorkgroupsPerDimension
  )
    throw new Error('Extrusion batch exceeds device limits');
  const resources = [];
  function buffer(size, usage) {
    const b = device.createBuffer({ size, usage });
    resources.push(b);
    return b;
  }
  const t = performance.now();
  device.pushErrorScope('validation');
  try {
    const source = buffer(input.byteLength, GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_DST);
    const output = buffer(size, GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_SRC);
    const offset = Math.ceil(size / 8) * 8;
    const bytes = offset + (timestamps ? 16 : 0);
    const read = buffer(bytes, GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ);
    const group = device.createBindGroup({
      layout: pipeline.getBindGroupLayout(0),
      entries: [source, output].map((buffer, binding) => ({ binding, resource: { buffer } }))
    });
    const encoder = device.createCommandEncoder();
    let timestampWrites;
    if (timestamps) {
      const querySet = device.createQuerySet({ type: 'timestamp', count: 2 });
      resources.push(querySet);
      timestampWrites = { querySet, beginningOfPassWriteIndex: 0, endOfPassWriteIndex: 1 };
    }
    device.queue.writeBuffer(source, 0, input);
    const pass = encoder.beginComputePass({ timestampWrites });
    pass.setPipeline(pipeline);
    pass.setBindGroup(0, group);
    pass.dispatchWorkgroups(Math.ceil(count / 64));
    pass.end();
    encoder.copyBufferToBuffer(output, 0, read, 0, size);
    if (timestampWrites) {
      const query = buffer(16, GPUBufferUsage.QUERY_RESOLVE | GPUBufferUsage.COPY_SRC);
      encoder.resolveQuerySet(timestampWrites.querySet, 0, 2, query, 0);
      encoder.copyBufferToBuffer(query, 0, read, offset, 16);
    }
    device.queue.submit([encoder.finish()]);
    await read.mapAsync(GPUMapMode.READ);
    const mapped = read.getMappedRange();
    if (timestamps) {
      const [a, b] = new BigUint64Array(mapped, offset, 2);
      stats.gpuMilliseconds = Number(b - a) / 1e6;
    }
    const result = mapped.slice(0, size);
    read.unmap();
    stats.dispatchAndReadbackMilliseconds = performance.now() - t;
    return result;
  } finally {
    for (const resource of resources) resource.destroy();
    const error = await device.popErrorScope();
    if (error) throw new Error(error.message);
  }
}

function cpu(input, size) {
  const out = new ArrayBuffer(size);
  const src = new Float32Array(input),
    meta = new Uint32Array(input);
  const count = src.length / 8,
    data = new Float32Array(out),
    indices = new Uint32Array(out, count * 48);
  for (let i = 0; i < count; i++) {
    const k = i * 8,
      p = i * 6,
      n = count * 6 + p;
    const inv = 1 / Math.hypot(src[k + 2], src[k + 3]);
    data[p] = data[p + 3] = src[k];
    data[p + 1] = data[p + 4] = src[k + 1];
    data[p + 2] = src[k + 4];
    data[p + 5] = src[k + 5];
    data[n] = data[n + 3] = src[k + 3] * inv;
    data[n + 1] = data[n + 4] = -src[k + 2] * inv;
    const j = meta[k + 6],
      v = meta[k + 7];
    if (j === 0xffffffff) continue;
    indices[j] = v;
    indices[j + 1] = v + 2;
    indices[j + 2] = indices[j + 3] = v + 1;
    indices[j + 4] = v + 2;
    indices[j + 5] = v + 3;
  }
  return out;
}

function pack(defs, count) {
  const input = new ArrayBuffer(count * 32);
  const src = new Float32Array(input),
    meta = new Uint32Array(input);
  let column = 0,
    index = 0;
  const batches = defs.map((d) => {
    const first = column,
      offset = index,
      rail = d.prism.columns;
    for (const range of d.ranges.slice(2)) {
      const last = column + range.triangleCount / 2;
      for (; column <= last; column++) {
        const k = column * 8,
          j = (column - first) * 4;
        for (let l = 0; l < 4; l++) src[k + l] = rail[j + l];
        src[k + 4] = d.positions[2];
        src[k + 5] = d.prism.topZ;
        meta[k + 6] = column === last ? 0xffffffff : index;
        meta[k + 7] = 2 * (d.positions.length / 3 + column - first);
        if (column !== last) index += 6;
      }
    }
    if ((column - first) * 4 !== rail.length) throw new Error('Invalid prism face ranges');
    return { d, first, offset, length: column - first, indices: index - offset };
  });
  const size = count * 48 + index * 4;
  return { batches, input, size };
}

function expand(batches, output, count) {
  for (const { d, first, offset, length, indices } of batches) {
    const rows = d.positions.length,
      cap = d.indices.length;
    const xyz = new Float64Array(2 * rows + length * 6);
    const normals = new Float64Array(xyz.length);
    const triangles = new Uint32Array(2 * cap + indices);
    xyz.set(d.positions);
    xyz.set(d.positions, rows);
    for (let p = 2; p < rows; p += 3) {
      xyz[p + rows] = d.prism.topZ;
      normals[p] = -1;
      normals[p + rows] = 1;
    }
    triangles.set(d.indices);
    for (let p = 0; p < cap; p += 3) {
      triangles[cap + p] = d.indices[p] + rows / 3;
      triangles[cap + p + 1] = d.indices[p + 2] + rows / 3;
      triangles[cap + p + 2] = d.indices[p + 1] + rows / 3;
    }
    xyz.set(new Float32Array(output, first * 24, length * 6), 2 * rows);
    normals.set(new Float32Array(output, (count + first) * 24, length * 6), 2 * rows);
    triangles.set(new Uint32Array(output, count * 48 + offset * 4, indices), 2 * cap);
    d.positions = xyz;
    d.normals = normals;
    d.indices = triangles;
    delete d.prism;
  }
}

// The worker sends only the lower cap and packed strip commands. Install
// accessors after structured clone, so WebGL, picking and SDK callers can
// still ask for exactly the ordinary CPU arrays. Never clone the plan onto
// a derived mesh (e.g. a selection with a different index array).
export function attachResidentPrism(d) {
  if (!d.prism?.input) return;
  const { input, topZ, indices } = d.prism;
  const length = input.byteLength / 32;
  const base = { positions: d.positions, indices: d.indices, prism: { topZ } };
  delete d.prism;
  let expanded = false;
  Object.defineProperty(d, 'residentPrism', {
    value: { input, topZ, sideIndices: indices, positions: base.positions, indices: base.indices,
      get expanded() { return expanded; } }
  });
  for (const key of ['positions', 'normals', 'indices']) {
    Object.defineProperty(d, key, {
      enumerable: true,
      get() {
        if (!expanded) {
          const output = cpu(input, length * 48 + indices * 4);
          expand([{ d: base, first: 0, offset: 0, length, indices }], output, length);
          expanded = true;
        }
        return base[key];
      }
    });
  }
}

export function createPrismTessellator(mode) {
  let ready;
  async function complete(model) {
    const defs = model.mesh.definitions.filter((d) => d.prism);
    if (!defs.length) return;
    const start = performance.now();
    const count = defs.reduce((n, d) => n + d.prism.columns.length / 4, 0);
    const stats = { backend: 'cpu', definitions: defs.length, columns: count };
    if (mode === 'resident') {
      // Per-definition offsets let Telos retain and replace wheels independently.
      for (const d of defs) {
        const { input, batches } = pack([d], d.prism.columns.length / 4);
        d.prism = { input, topZ: d.prism.topZ, indices: batches[0].indices };
      }
      stats.backend = 'resident-plan';
      stats.totalMilliseconds = performance.now() - start;
      if (model.timings) model.timings.prism = stats;
      return;
    }
    const { input, size, batches } = pack(defs, count);
    let output;
    if (mode === 'webgpu') {
      try {
        const init = performance.now();
        ready ??= devicePipeline();
        const context = await ready;
        stats.setupMilliseconds = performance.now() - init;
        const result = await dispatch(context, input, size, stats);
        // Failed allocations or a lost device can produce zeroed buffers.
        // Do not publish those as a successful mesh.
        const values = new Float32Array(result, 0, count * 12);
        for (let j = count * 6; j < values.length; j += 6) {
          const length2 = values[j] ** 2 + values[j + 1] ** 2;
          if (!(Math.abs(length2 - 1) < 1e-4)) throw new Error('Invalid GPU strip normal');
        }
        output = result;
        stats.backend = 'webgpu';
      } catch (error) {
        stats.fallback = String(error);
      }
    }
    if (!output) {
      const t = performance.now();
      output = cpu(input, size);
      stats.cpuMilliseconds = performance.now() - t;
    }
    expand(batches, output, count);
    stats.totalMilliseconds = performance.now() - start;
    if (model.timings) model.timings.prism = stats;
  }
  complete.dispose = () =>
    ready?.then(
      (context) => context.device.destroy(),
      () => {}
    );
  return complete;
}
