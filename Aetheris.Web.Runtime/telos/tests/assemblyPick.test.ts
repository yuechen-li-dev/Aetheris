import { test } from "node:test";
import assert from "node:assert/strict";
import { Matrix4 } from "three";
import { TelosCamera, TelosPick, materialFromAppearance, type TelosLine, type TelosMesh } from "../dist/index.js";
import { fieldRect } from "../dist/fieldRect.js";

function top() {
  const camera = new TelosCamera();
  camera.position.set(0, 0, 100);
  camera.target.set(0, 0, 0);
  camera.mode = "orthographic";
  camera.span = 200;
  camera.resize(300, 200);
  return camera;
}

test("Auto leaves a small face center accessible without shrinking explicit edge picks", () => {
  const camera = top(), picker = new TelosPick(camera);
  const mesh: TelosMesh = {
    identity: { occurrenceId: "stock", faceId: "top" }, material: materialFromAppearance(),
    definition: { id: "plate", positions: [-1,-1,0, 1,-1,0, 1,1,0, -1,1,0],
      indices: [0,1,2, 0,2,3], normals: [] },
  };
  const edge = { id: "rim", identity: { occurrenceId: "stock", edgeId: "rim" }, points: [-1,1,0, 1,1,0] };
  picker.setScene({ meshes: [mesh], lines: [edge], fields: [] });
  assert.equal(picker.pick([150,100], "auto")?.faceId, "top");
  assert.equal(picker.pick([150,100], "edge")?.edgeId, "rim");
  assert.equal(picker.pick([150,99.1], "auto")?.edgeId, "rim");
  assert.equal(picker.pick([150,99.1], "face")?.faceId, "top");
  const behind = { ...edge, transform: new Matrix4().makeTranslation(0,0,-30).elements };
  picker.setScene({ meshes: [mesh], lines: [behind], fields: [] });
  assert.equal(picker.pick([150,99.1], "edge"), null);
  mesh.visible = false;
  assert.equal(picker.pick([150,99.1], "edge")?.edgeId, "rim");
  mesh.visible = true;
  mesh.transform = new Matrix4().makeTranslation(20,0,0).elements;
  picker.setScene({ meshes: [mesh], lines: [], fields: [] });
  assert.equal(picker.pick([150,100]), null);
  assert.equal(picker.pick([170,100])?.faceId, "top");
  picker.dispose();
});

test("cropped edge search agrees with an exhaustive dynamic pass through view and pose changes", () => {
  const camera = top(), indexed = new TelosPick(camera), exhaustive = new TelosPick(camera);
  const points = [-8,0,0, 0,5,0, 8,0,0];
  const lines: TelosLine[] = Array.from({length: 110}, (_, i) => ({
    id: String(i), identity: { occurrenceId: String(i), edgeId: "rim" },
    points, widthPixels: i % 4 ? 1 : 18, visible: i % 7 !== 0, pickable: i % 9 !== 0,
    transform: new Matrix4().makeRotationZ(i).setPosition((i%11-5)*21, (Math.floor(i/11)-5)*17, i%5).elements,
  }));
  for (const mode of ["orthographic", "perspective"] as const) {
    camera.mode = mode;
    camera.position.set(25,-15,200);
    camera.update();
    lines[1].transform = new Matrix4().makeTranslation(0,0,mode === "perspective" ? 10 : 0).elements;
    indexed.setScene({ meshes: [], fields: [], lines });
    exhaustive.dynamicLines = lines;
    for (let y = 0; y <= 200; y += 7) for (let x = 0; x <= 300; x += 9)
      assert.deepEqual(indexed.pick([x,y], "edge"), exhaustive.pick([x,y], "edge"));
  }
  const handle = { ...lines[1], points: [-8,0,0, 8,0,0], transform: undefined, identity: { occurrenceId: "handle", overlayId: "snap" } };
  indexed.dynamicLines = [handle];
  assert.equal(indexed.pick([150,100], "auto")?.overlayId, "snap");
  indexed.dispose();
  exhaustive.dispose();
});

test("field scissors include the projected box, clip offscreen and retain eye-plane crossings", () => {
  const camera = top();
  const bounds = { minimum: [-1,-1,-1], maximum: [1,1,1] } as const;
  const rect = fieldRect(bounds, camera.viewProjection, 600, 400);
  assert.ok(rect.x <= 298 && rect.x + rect.width >= 302 && rect.width < 10);
  assert.ok(rect.y <= 198 && rect.y + rect.height >= 202 && rect.height < 10);
  assert.ok(fieldRect(bounds, camera.viewProjection.clone().multiply(new Matrix4().makeTranslation(300,0,0)), 600, 400).width <= 0);
  camera.mode = "perspective";
  camera.position.set(0,0,0.5);
  camera.update();
  assert.deepEqual(fieldRect(bounds, camera.viewProjection, 600, 400), { x: 0, y: 0, width: 600, height: 400 });
});

test("independent loading chords never pick an imaginary connecting segment", () => {
  const picker = new TelosPick(top());
  const line: TelosLine = {
    id: "chords", identity: { occurrenceId: "panel" }, segments: true,
    points: new Float64Array([-30,-10,0,-30,10,0, 30,-10,0,30,10,0]),
  };
  picker.setScene({ meshes: [], lines: [line], fields: [] });
  assert.equal(picker.pick([150,100],"auto"), null);
  assert.equal(picker.pick([120,100],"auto")?.occurrenceId, "panel");
  assert.equal(picker.pick([180,100],"auto")?.occurrenceId, "panel");
  picker.dispose();
});
