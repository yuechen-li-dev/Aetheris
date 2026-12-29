import { test } from "node:test";
import assert from "node:assert/strict";
import { Matrix4, Vector3 } from "three";
import { TelosCamera, frustumPlanes, outsideFrustum, worldBounds, geometryBounds, shadowView } from "../dist/index.js";

const box = { id: "box", positions: [-1, -2, -3, 1, 2, 3], normals: [], indices: [] };

test("world boxes stay conservative under rotation and mirror", () => {
  const local = geometryBounds(box)!;
  const m = new Matrix4().makeRotationZ(0.7).scale(new Vector3(-1, 2, 1)).setPosition(5, 6, 7);
  const world = worldBounds(local, m.elements);
  for (const x of [-1, 1]) for (const y of [-2, 2]) for (const z of [-3, 3]) {
    const p = new Vector3(x, y, z).applyMatrix4(m).toArray();
    p.forEach((v, k) => assert.ok(Math.abs(v - world.center[k]) <= world.extent[k] + 1e-9));
  }
});
test("culling never drops a box with a visible corner, in either projection", () => {
  const camera = new TelosCamera();
  camera.resize(800, 500);
  camera.position.set(4, 3, 9);
  camera.near = 0.5; camera.far = 40; camera.span = 6;
  let kept = 0, dropped = 0, seed = 1;
  const random = () => (seed = (seed * 16807) % 2147483647) / 2147483647;
  for (const mode of ["perspective", "orthographic"] as const) {
    camera.mode = mode; camera.update();
    const planes = frustumPlanes(camera.viewProjection.elements);
    for (let i = 0; i < 2000; i++) {
      const center = [0, 0, 0].map(() => random() * 40 - 20) as [number, number, number], extent = [0, 0, 0].map(() => random() * 2) as [number, number, number];
      const outside = outsideFrustum(planes, { center, extent });
      const visible = [-1, 1].some((x) => [-1, 1].some((y) => [-1, 1].some((z) => {
        const p = new Vector3(center[0] + x * extent[0], center[1] + y * extent[1], center[2] + z * extent[2]);
        if (p.clone().applyMatrix4(camera.view).z > -camera.near) return false;
        p.applyMatrix4(camera.viewProjection);
        return Math.abs(p.x) < 1 && Math.abs(p.y) < 1 && p.z > 0 && p.z < 1;
      })));
      if (visible) assert.equal(outside, false);
      if (outside) dropped++; else kept++;
    }
  }
  assert.ok(kept > 100 && dropped > 1000);
});
test("definitions without a finite box are never culled", () => {
  assert.equal(geometryBounds({ ...box, positions: [] }), undefined);
  assert.equal(geometryBounds({ ...box, positions: [0, NaN, 0, 1, Infinity, 1] })?.extent.every(Number.isFinite) ?? true, true);
});
test("a resident prism is bounded without expanding its CPU mesh", () => {
  const prism = { ...box, residentPrism: { input: new ArrayBuffer(0), topZ: 9, positions: Float64Array.of(-1, -1, 0, 1, 1, 0), indices: new Uint32Array(), sideIndices: 0, expanded: false },
    get positions(): number[] { throw new Error("expanded"); } };
  assert.deepEqual(geometryBounds(prism), { center: [0, 0, 4.5], extent: [1, 1, 4.5] });
});
test("the shadow view contains every caster and puts nearer-to-light at smaller depth", () => {
  const bounds = [{ center: [0, 0, 0], extent: [5, 1, 5] }, { center: [30, 8, -4], extent: [1, 1, 1] }] as { center: [number, number, number]; extent: [number, number, number] }[];
  for (const light of [[0.4, 1, 0.3], [0, 1, 0], [0, -1, 0], [-1, 0.1, 0]]) {
    const { matrix } = shadowView(bounds, light, 1024)!;
    for (const { center, extent } of bounds) for (const s of [-1, 1]) {
      const p = new Vector3(...center.map((v, k) => v + s * extent[k]) as [number, number, number]).applyMatrix4(matrix);
      assert.ok(Math.abs(p.x) < 1 && Math.abs(p.y) < 1 && p.z > 0 && p.z < 1);
    }
    const at = new Vector3(...light as [number, number, number]).normalize();
    assert.ok(at.clone().applyMatrix4(matrix).z < at.clone().negate().applyMatrix4(matrix).z);
  }
  assert.equal(shadowView([], [0, 1, 0], 1024), undefined);
});
