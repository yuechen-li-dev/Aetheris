import { BufferGeometry, Color, Float32BufferAttribute, Group, Line, LineBasicMaterial, Mesh, MeshBasicMaterial, MeshStandardMaterial } from "three";
import type { TelosScene } from "./contracts.js";

/** WebGL fallback uses exactly the same display triangles and cut contours as WebGPU. */
export function modelViewGroup(scene: TelosScene) {
  const group = new Group();
  for (const m of scene.meshes) {
    const g = new BufferGeometry();
    g.setAttribute("position", new Float32BufferAttribute(m.definition.positions, 3));
    g.setAttribute("normal", new Float32BufferAttribute(m.definition.normals, 3));
    g.setIndex(Array.from(m.definition.indices));
    const color = new Color().fromArray(m.material.baseColor);
    const mesh = new Mesh(g, m.unlit ? new MeshBasicMaterial({ color }) :
      new MeshStandardMaterial({ color, roughness: m.material.roughness, metalness: m.material.metallic }));
    if (m.transform) mesh.applyMatrix4(mesh.matrix.clone().fromArray(m.transform));
    group.add(mesh);
  }
  for (const l of scene.lines) {
    const g = new BufferGeometry();
    g.setAttribute("position", new Float32BufferAttribute(l.points, 3));
    const line = new Line(g, new LineBasicMaterial({ color: new Color().fromArray(l.color ?? [0.08, 0.09, 0.1]) }));
    if (l.transform) line.applyMatrix4(line.matrix.clone().fromArray(l.transform));
    group.add(line);
  }
  return group;
}

export function disposeModelView(group: Group) {
  group.removeFromParent();
  for (const child of group.children) if (child instanceof Mesh || child instanceof Line) {
    child.geometry.dispose();
    child.material.dispose();
  }
}
