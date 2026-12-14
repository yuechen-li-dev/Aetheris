import { test } from "node:test";
import assert from "node:assert/strict";
import { prismLayout } from "../dist/prism.js";

test("resident packet sizes cover both caps and the side band, or decline before allocation", () => {
  const plan = { input: new ArrayBuffer(6 * 32), positions: new Float64Array(9),
    indices: new Uint32Array(3), topZ: 1, sideIndices: 18, expanded: false };
  const limits = { maxStorageBufferBindingSize: 528, maxBufferSize: 528,
    maxComputeWorkgroupsPerDimension: 1 } as GPUSupportedLimits;
  assert.deepEqual(prismLayout(plan, limits),
    { groups: 1, capWords: 14, stride: 216, count: 24, size: 528 });
  assert.equal(prismLayout(plan, { ...limits, maxBufferSize: 527 }), undefined);
  assert.equal(prismLayout(plan, { ...limits, maxStorageBufferBindingSize: 527 }), undefined);
  assert.equal(prismLayout(plan, { ...limits, maxComputeWorkgroupsPerDimension: 0 }), undefined);
  assert.equal(prismLayout({ ...plan, input: new ArrayBuffer(31) }, limits), undefined);
});
