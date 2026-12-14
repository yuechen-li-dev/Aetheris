import assert from 'node:assert/strict';
import test from 'node:test';
import { createPrismTessellator } from '../src/prism.js';

// Two strips from separate faces must not join across the corner.
function section() {
  return {
    positions: [0, 0, 1, 0, 1, 1, 1, 0, 1],
    indices: [0, 1, 2],
    ranges: [1, 1, 2, 2, 2].map((triangleCount) => ({ triangleCount })),
    prism: { topZ: 4, columns: [0, 0, 1, 0, 1, 0, 1, 0, 1, 0, -1, 1, 0, 1, -1, 1, 0, 1, 0, -1, 0, 0, 0, -1] }
  };
}

test('CPU strip expansion produces a closed prism and isolates batched definitions', async () => {
  const model = { mesh: { definitions: [section(), { retained: true }, section()] }, timings: {} };
  await createPrismTessellator('cpu')(model);
  const [a, , b] = model.mesh.definitions;
  assert.deepEqual(a, b);
  assert.equal(a.indices.length, 24);
  assert.deepEqual([...a.indices.slice(0, 6)], [0, 1, 2, 3, 5, 4]);
  assert.deepEqual([...a.normals.slice(18, 21)], [0, -1, 0]);
  const point = (i) => a.positions.slice(i * 3, i * 3 + 3).join(',');
  const edges = new Set();
  for (let i = 0; i < a.indices.length; i += 3)
    for (let j = 0; j < 3; j++) {
      const u = point(a.indices[i + j]),
        v = point(a.indices[i + ((j + 1) % 3)]);
      assert.notEqual(u, v);
      assert(!edges.has(u + '|' + v));
      edges.add(u + '|' + v);
    }
  for (const e of edges) assert(edges.has(e.split('|').reverse().join('|')));
});

test('WebGPU unavailable falls back to the same CPU mesh', async (t) => {
  const descriptor = Object.getOwnPropertyDescriptor(globalThis, 'navigator');
  Object.defineProperty(globalThis, 'navigator', { value: {}, configurable: true });
  t.after(() =>
    descriptor ? Object.defineProperty(globalThis, 'navigator', descriptor) : delete globalThis.navigator
  );
  const model = () => ({ mesh: { definitions: [section()] }, timings: {} });
  const expected = model(),
    actual = model();
  await createPrismTessellator('cpu')(expected);
  await createPrismTessellator('webgpu')(actual);
  assert.deepEqual(actual.mesh, expected.mesh);
  assert.equal(actual.timings.prism.backend, 'cpu');
  assert.match(actual.timings.prism.fallback, /No hardware/);
});
