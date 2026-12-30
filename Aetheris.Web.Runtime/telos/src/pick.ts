import {
  Box3,
  Frustum,
  BufferGeometry,
  BufferAttribute,
  Mesh,
  MeshBasicMaterial,
  DoubleSide,
  Matrix4,
  Raycaster,
  Vector3,
} from "three";
import type { Intersection } from "three";
import type { TelosCamera } from "./camera.js";
import type {
  TelosScene,
  TelosLine,
  Pixel,
  TelosHit,
  TelosMesh,
  TelosField,
  TelosGeometry,
} from "./contracts.js";

// Consecutive edges normally share a placement. Bound short runs so a single
// large part still benefits, retaining source order for equal-depth ties.
function edgeRuns(lines: readonly TelosLine[]) {
  const local = new Map<TelosLine["points"], Box3>();
  const runs = [];
  const matrix = new Matrix4();
  for (let first = 0; first < lines.length;) {
    const { transform } = lines[first];
    const bounds = new Box3();
    let end = first, overlay = false, radius = 4;
    while (end < lines.length && end < first + 32 && lines[end].transform === transform) {
      const line = lines[end++];
      overlay ||= !!line.identity.overlayId;
      radius = Math.max(radius, (line.widthPixels ?? 1) / 2 + 2);
      let box = local.get(line.points);
      if (!box) {
        box = new Box3().setFromArray(line.points);
        local.set(line.points, box);
      }
      bounds.union(box);
    }
    if (transform) bounds.applyMatrix4(matrix.fromArray(transform));
    runs.push({ first, end, bounds, overlay, radius });
    first = end;
  }
  return runs;
}

/** CPU engineering proxy; field objects may supply the same mesh proxy without drawing it. */
export class TelosPick {
  camera: TelosCamera;
  proxies: Mesh[];
  lines: readonly TelosLine[];
  dynamicLines: readonly TelosLine[] = [];
  raycaster: Raycaster;
  constructor(camera: TelosCamera) {
    this.camera = camera;
    this.proxies = [];
    this.lines = [];
    this.raycaster = new Raycaster();
  }
  // Do not turn a hover over empty space into a full assembly CPU tessellation.
  // The cap encloses every column. Round to the same precision as the pick mesh.
  private bounds = new WeakMap<TelosGeometry, Box3>();
  private buffers = new WeakMap<TelosGeometry, { position: BufferAttribute; index: BufferAttribute }>();
  private populate(geometry: BufferGeometry, definition: TelosGeometry) {
    let shared = this.buffers.get(definition);
    if (!shared) {
      shared = { position: new BufferAttribute(Float32Array.from(definition.positions), 3),
        index: new BufferAttribute(Uint32Array.from(definition.indices), 1) };
      this.buffers.set(definition, shared);
    }
    geometry.setAttribute("position", shared.position);
    geometry.setIndex(shared.index);
  }
  private lazyProxy(mesh: Mesh, definition: TelosGeometry) {
    const plan = definition.residentPrism!;
    let bounds = this.bounds.get(definition);
    if (!bounds) {
      bounds = new Box3().setFromArray(Float32Array.from(plan.positions));
      bounds.max.z = Math.fround(plan.topZ);
      this.bounds.set(definition, bounds);
    }
    const box = bounds;
    const raycast = mesh.raycast;
    mesh.raycast = (caster, hits) => {
      const ray = caster.ray.clone().applyMatrix4(new Matrix4().copy(mesh.matrixWorld).invert());
      if (!ray.intersectsBox(box)) return;
      this.populate(mesh.geometry, definition);
      mesh.raycast = raycast;
      mesh.raycast(caster, hits);
    };
  }
  private runs = edgeRuns([]);
  private *candidates(pixel: Pixel, edges: boolean) {
    yield* this.dynamicLines;
    // Crop the view to the full pick aperture. WebGL's [-1,1] depth
    // encloses Telos's [0,1]. Exact segment tests below still decide hits.
    const { width, height, viewProjection } = this.camera;
    const frusta = new Map<number, Frustum>();
    for (const run of this.runs) {
      if (!edges && !run.overlay) continue;
      let frustum = frusta.get(run.radius);
      if (!frustum) {
        const r = run.radius + 1e-6;
        const crop = new Matrix4().set(
          width / (2*r), 0, 0, (width/2 - pixel[0]) / r,
          0, height / (2*r), 0, (pixel[1] - height/2) / r,
          0, 0, 1, 0,
          0, 0, 0, 1,
        );
        frustum = new Frustum().setFromProjectionMatrix(crop.multiply(viewProjection));
        frusta.set(run.radius, frustum);
      }
      if (!frustum.intersectsBox(run.bounds)) continue;
      for (let i = run.first; i < run.end; i++) yield this.lines[i];
    }
  }
  setScene(scene: TelosScene) {
    const previous = new Map(
      this.proxies.map((mesh) => [
        JSON.stringify([
          mesh.userData.item.identity.occurrenceId,
          mesh.userData.item.identity.overlayId,
          mesh.userData.definition.id,
          mesh.userData.item.triangleRange?.startTriangle,
        ]),
        mesh,
      ]),
    );
    this.proxies = [];
    // Progressive scene updates retain immutable definitions and their pick buffers.
    const boxes = this.bounds;
    this.lines = scene.lines ?? [];
    this.runs = edgeRuns(this.lines);
    for (const item of [
      ...(scene.meshes ?? []),
      ...(scene.fields ?? []).filter((field) => field.proxy),
    ]) {
      const definition = "definition" in item ? item.definition : item.proxy!;
      const key = JSON.stringify([
        item.identity.occurrenceId,
        item.identity.overlayId,
        definition.id,
        "triangleRange" in item ? item.triangleRange?.startTriangle : undefined,
      ]);
      let mesh = previous.get(key);
      if (
        mesh && mesh.userData.definition !== definition &&
        (mesh.userData.definition.residentPrism || definition.residentPrism ||
          mesh.userData.definition.positions !== definition.positions ||
          mesh.userData.definition.indices !== definition.indices)
      )
        mesh = undefined;
      if (!mesh) {
        const geometry = new BufferGeometry();
        mesh = new Mesh(geometry, new MeshBasicMaterial({ side: DoubleSide }));
        if (definition.residentPrism) this.lazyProxy(mesh, definition);
        else this.populate(geometry, definition);
      } else previous.delete(key);
      mesh.matrixAutoUpdate = false;
      const range = "triangleRange" in item ? item.triangleRange : undefined;
      mesh.geometry.setDrawRange(range ? range.startTriangle * 3 : 0,
        range ? range.triangleCount * 3 : Infinity);
      mesh.matrix.fromArray(item.transform ?? new Matrix4().elements);
      mesh.updateMatrixWorld(true);
      let box = boxes.get(definition);
      if (!box) {
        if (definition.residentPrism) box = this.bounds.get(definition)!;
        else {
          mesh.geometry.computeBoundingBox();
          box = mesh.geometry.boundingBox!;
        }
        boxes.set(definition, box);
      }
      // Pad only the broad phase for roundoff at shared edges. The exact
      // ray/triangle intersection still determines visibility and identity.
      const world = box.clone().applyMatrix4(mesh.matrixWorld);
      const padding = 32 * Number.EPSILON * Math.max(1, world.min.length(), world.max.length());
      mesh.userData = { item, definition, bounds: world.expandByScalar(padding) };
      this.proxies.push(mesh);
    }
    for (const mesh of previous.values()) {
      mesh.geometry.dispose();
      if (!Array.isArray(mesh.material)) mesh.material.dispose();
    }
  }
  pick(pixel: Pixel, mode = "face"): TelosHit | null {
    const ray = this.camera.worldRay(pixel);
    this.raycaster.ray.set(ray.origin, ray.direction);
    const intersections = this.raycaster.intersectObjects(
      this.proxies.filter((mesh) => mesh.userData.item.visible !== false && mesh.userData.item.pickable !== false &&
        this.raycaster.ray.intersectsBox(mesh.userData.bounds)),
      false,
    );
    // Explicit authoring surfaces take priority over model faces. Equal priority uses distance.
    const nearestModel = intersections.find(
      (hit) => !hit.object.userData.item.identity.overlayId,
    );
    const overlay = intersections.find(
      (hit) =>
        hit.object.userData.item.identity.overlayId &&
        (hit.object.userData.item.depthMode === "always-on-top" ||
          !nearestModel ||
          hit.distance <= nearestModel.distance),
    );
    const closest = overlay ?? intersections[0];
    const faceHit = closest ? this.hit(closest) : null;
    if (overlay?.object.userData.item.depthMode === "always-on-top")
      return faceHit;
    const edges: { hit: TelosHit; pixels: number }[] = [];
    let closestPixels = Infinity, priority = -1;
    const includeEdges = mode === "edge" || mode === "auto";
    // Keep the center of small parts accessible in Auto. Explicit Edges
    // and authoring overlays retain their full acquisition radius.
    let autoRadius = Infinity;
    if (mode === "auto" && closest && !overlay) {
      // A quarter of the smaller projected extent, converted from NDC.
      const mesh = closest.object as Mesh;
      if (!mesh.geometry.boundingBox) mesh.geometry.computeBoundingBox();
      const box = mesh.geometry.boundingBox!.clone().applyMatrix4(
        new Matrix4().multiplyMatrices(this.camera.viewProjection, mesh.matrixWorld));
      autoRadius = Math.min((box.max.x - box.min.x) * this.camera.width,
        (box.max.y - box.min.y) * this.camera.height) / 8;
    }
    for (const line of this.candidates(pixel, includeEdges)) {
      if (
        line.visible === false || line.pickable === false ||
        (!includeEdges && !line.identity.overlayId)
      )
        continue;
      const transform = new Matrix4().fromArray(
        line.transform ?? new Matrix4().elements,
      );
      const points = line.points;
      const linePriority = this.dynamicLines.includes(line)
        ? 2
        : line.identity.overlayId
          ? 1
          : 0;
      for (let i = 3; i < points.length; i += line.segments ? 6 : 3) {
        const a = new Vector3(
          points[i - 3],
          points[i - 2],
          points[i - 1],
        ).applyMatrix4(transform);
        const b = new Vector3(
          points[i],
          points[i + 1],
          points[i + 2],
        ).applyMatrix4(transform);
        const pa = this.camera.project(a.toArray()),
          pb = this.camera.project(b.toArray());
        if (pa[2] < 0 || pb[2] < 0 || pa[2] > 1 || pb[2] > 1) continue;
        const dx = pb[0] - pa[0],
          dy = pb[1] - pa[1],
          length = dx * dx + dy * dy;
        const t = length
          ? Math.max(
              0,
              Math.min(
                1,
                ((pixel[0] - pa[0]) * dx + (pixel[1] - pa[1]) * dy) / length,
              ),
            )
          : 0;
        const pixels = Math.hypot(
          pixel[0] - pa[0] - t * dx,
          pixel[1] - pa[1] - t * dy,
        );
        if (!linePriority && pixels > autoRadius) continue;
        if (pixels > Math.max(4, (line.widthPixels ?? 1) / 2 + 2)) continue;
        const onRay = new Vector3(),
          onSegment = new Vector3();
        this.raycaster.ray.distanceSqToSegment(a, b, onRay, onSegment);
        const d = onRay.distanceTo(ray.origin);
        const tolerance =
          Math.max(this.camera.span / this.camera.height, d * 0.001) * 3;
        if (line.depthMode !== "always-on-top" && closest && d > closest.distance + tolerance)
          continue;
        if (linePriority < priority) continue;
        if (linePriority > priority) {
          edges.length = 0;
          closestPixels = Infinity;
          priority = linePriority;
        }
        closestPixels = Math.min(closestPixels, pixels);
        edges.push({
          pixels,
          hit: {
            ...line.identity,
            worldPosition: onSegment.toArray(),
            worldNormal: null,
            distance: d,
          },
        });
      }
    }
    const edge = edges.filter(candidate => candidate.pixels <= closestPixels + 0.5)
      .sort((a, b) => a.hit.distance - b.hit.distance || a.pixels - b.pixels)[0];
    return edge?.hit ?? (mode === "edge" ? null : faceHit);
  }
  hit(hit: Intersection): TelosHit {
    const { item, definition } = hit.object.userData as {
      item: TelosMesh | TelosField;
      definition: TelosGeometry;
    };
    const triangleIndex = hit.faceIndex ?? 0;
    const range = definition.ranges?.find(
      (range) =>
        triangleIndex >= range.startTriangle &&
        triangleIndex < range.startTriangle + range.triangleCount,
    );
    return {
      ...item.identity,
      faceId: range?.faceId ?? item.identity.faceId,
      triangleIndex,
      worldPosition: hit.point.toArray(),
      worldNormal: hit
        .face!.normal.clone()
        .transformDirection(
          new Matrix4().copy(hit.object.matrixWorld).invert().transpose(),
        )
        .toArray(),
      distance: hit.distance,
    };
  }
  dispose() {
    this.lines = [];
    this.dynamicLines = [];
    this.runs = [];
    this.buffers = new WeakMap();
    this.bounds = new WeakMap();
    for (const mesh of this.proxies) {
      mesh.geometry.dispose();
      if (!Array.isArray(mesh.material)) mesh.material.dispose();
    }
    this.proxies = [];
  }
}
