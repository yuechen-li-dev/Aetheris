import { test } from "node:test";
import assert from "node:assert/strict";
import { BoxGeometry, Matrix4, Vector3 } from "three";
import { materialFromAppearance, modelViewScene, modelViewGroup, disposeModelView } from "../dist/index.js";
import type { TelosScene, TelosMesh } from "../dist/index.js";

function cube(id: string, side: number, x = 0): TelosMesh {
  const box = new BoxGeometry(side, side, side);
  return { identity: { occurrenceId: id }, definition: { id: "box", positions: box.attributes.position.array,
    normals: box.attributes.normal.array, indices: box.index!.array }, material: materialFromAppearance(),
    transform: new Matrix4().makeTranslation(x, 0, 0).elements };
}

test("explosion moves repeated instances, including coincident centers, with their edges and resets exactly", () => {
  const first = cube("a", 10);
  const scene: TelosScene = { meshes: [first, { ...first, identity: { occurrenceId: "b" } }], lines: [
    { id: "a:e", points: [0, 0, 0, 1, 0, 0], widthPixels: 1, identity: { ...first.identity, edgeId: "e" } }
  ], fields: [] };
  for (const axis of ["auto", 0, 1, 2] as const) {
    const moved = modelViewScene(scene, { mode: "explode", axis, amount: 0.5 });
    assert.notDeepEqual(moved.meshes[0].transform, moved.meshes[1].transform);
    assert.deepEqual(moved.lines[0].transform, moved.meshes[0].transform);
    assert.equal(moved.meshes[1].definition, first.definition);
    assert.equal(first.transform![12], 0);
    assert.equal(modelViewScene(scene, null), scene);
  }
  const cut = modelViewScene(scene, { mode: "section", axis: 0, amount: 0.5, flip: false });
  assert.equal(new Set(cut.meshes.map(m => m.definition.id)).size, 4);
});

test("sequence moves one occurrence at a time, reversibly, in world coordinates", () => {
  const first = cube("a", 2);
  first.transform = new Matrix4().makeRotationX(Math.PI / 2).elements;
  const scene: TelosScene = { meshes: [first, cube("b", 2, 4), cube("fixed", 2, 7)], fields: [],
    lines: [{ id: "a:e", identity: { occurrenceId: "a", edgeId: "e" }, widthPixels: 1,
      transform: first.transform, points: [0,0,0,1,0,0] }] };
  const plan = { status: "Complete", base: "fixed", message: "", steps: [
    { id: "a", path: "a", direction: "+Z", offsetMm: [0,0,10] },
    { id: "b", path: "b", direction: "-X", offsetMm: [-10,0,0] }] } as const;
  for (const [amount,z,x] of [[1,10,-6],[0.75,10,-1],[0.5,10,4],[0.25,5,4],[0,0,4],[1,10,-6]]) {
    const frame = modelViewScene(scene, { mode: "sequence", axis: "auto", amount, plan });
    assert.equal(frame.meshes[0].transform![14], z);
    assert.equal(frame.meshes[1].transform![12], x);
    assert.deepEqual(frame.lines[0].transform, frame.meshes[0].transform);
    assert.deepEqual(frame.meshes[2].transform, scene.meshes[2].transform);
    assert.equal(first.transform![14], 0);
  }
});

test("tool view uses the compiler's axis, hides prior removals and keeps the blocker visible", () => {
  const scene: TelosScene = { meshes: [cube("bolt", 2), cube("guard", 2), cube("removed", 2)], lines: [], fields: [] };
  const check = { part: "bolt", tool: "BoxWrench", status: "Blocked", message: "",
    witness: { id: "bolt", obstacleId: "guard", removedIds: ["removed"],
      centerMm: [10,20,30], direction: "-X", dimensions: { outerDiameter: 20, engagement: 4,
        handleLength: 70, handleWidth: 8, thickness: 5, start: -45, swing: 90 } } } as const;
  const draw = (amount: number) => modelViewScene(scene,{mode:"tool",axis:"auto",amount,check});
  const frame = draw(0.5);
  assert.equal(frame.meshes.length,2);
  assert.ok(frame.lines.every(line => line.color?.[3] === 1));
  assert.notDeepEqual(frame.meshes[1].material,scene.meshes[1].material);
  assert.deepEqual(Array.from(frame.lines[0].points).slice(0,3),[14,30,30]);
  assert.notDeepEqual(draw(0).lines.at(-1)!.points,draw(1).lines.at(-1)!.points);
  assert.equal(scene.meshes.length,3);
});

test("cross sections preserve voids, flip winding and clip world-space edges on every axis", () => {
  const scene: TelosScene = { meshes: [cube("a", 10, 17), cube("a", 4, 17)], fields: [],
    lines: [{ id: "edge", identity: { occurrenceId: "a", edgeId: "e" }, widthPixels: 1,
      transform: new Matrix4().makeTranslation(17, 0, 0).elements, points: [-5,-5,-5,5,5,5] }] };
  for (const axis of [0, 1, 2] as const) for (const flip of [false, true]) {
    const sliced = modelViewScene(scene, { mode: "section", axis, flip, amount: 0.55 });
    const plane = axis === 0 ? 17.5 : 0.5;
    const cap = sliced.meshes.find(m => m.unlit)!;
    assert.equal(cap.pickable, false);
    const { positions, indices } = cap.definition;
    let area = 0;
    for (let i = 0; i < indices.length; i += 3) {
      const [a,b,c] = [0,1,2].map(j => new Vector3().fromArray(positions, 3 * indices[i+j]));
      assert.equal(a.getComponent(axis), plane);
      const signed = b.sub(a).cross(c.sub(a)).getComponent(axis) / 2;
      assert.ok(flip ? signed < 0 : signed > 0);
      area += Math.abs(signed);
    }
    assert.equal(area, 100 - 16);
    assert.equal(sliced.lines[0].points[axis + (flip ? 0 : 3)], plane);
    const group = modelViewGroup(sliced);
    assert.equal(sliced.lines.length, 3); // source edge plus outer and inner cut contours
    assert.equal(group.children.length, sliced.meshes.length + sliced.lines.length);
    disposeModelView(group);
  }
});

test("open cuts never receive a fictitious cap", () => {
  const mesh = cube("a", 10);
  mesh.definition.indices = Array.from(mesh.definition.indices).slice(6);
  const cut = modelViewScene({ meshes: [mesh], lines: [], fields: [] }, { mode: "section", amount: 0.5, axis: 2, flip: false });
  assert.ok(cut.meshes.length && !cut.meshes.some(m => m.unlit));
});
