export type Vec3 = readonly [number, number, number];
export type Pixel = readonly [number, number];
export type NumericArray = ArrayLike<number>;
/** Coordinates are world space; line thickness and projected DOM placements use CSS pixels. */
export type TelosDepthMode = "depth-tested" | "depth-biased" | "always-on-top";
export interface TelosIdentity {
  occurrenceId: string;
  bodyId?: string;
  definitionId?: string;
  faceId?: string | number;
  edgeId?: string | number;
  overlayId?: string;
}
export interface TelosMaterial {
  baseColor: readonly number[];
  roughness: number;
  metallic: number;
  opacity: number;
}
export interface MeshRange {
  startTriangle: number;
  triangleCount: number;
  faceId: string | number;
}
/** SDK section packet, held by reference only on the original immutable definition. */
export interface ResidentPrism {
  input: ArrayBuffer;
  topZ: number;
  positions: Float64Array;
  indices: Uint32Array;
  sideIndices: number;
  readonly expanded: boolean;
}
export interface TelosGeometry {
  readonly deferredMesh?: boolean;
  readonly residentPrism?: ResidentPrism;
  id: string;
  /** Immutable geometry content identity supplied by the compiler/projector. */
  geometryRevision?: string | null;
  positions: NumericArray;
  normals: NumericArray;
  indices: NumericArray;
  ranges?: readonly MeshRange[];
}
export interface TelosMesh {
  /** Presentation witnesses must not intercept engineering face/edge picks. */
  pickable?: boolean;
  definition: TelosGeometry;
  identity: TelosIdentity;
  transform?: NumericArray;
  material: TelosMaterial;
  selected?: boolean;
  hovered?: boolean;
  overlay?: boolean;
  visible?: boolean;
  depthMode?: TelosDepthMode;
  unlit?: boolean;
  /** Draw/pick a source triangle range while sharing the complete immutable geometry. */
  triangleRange?: { startTriangle: number; triangleCount: number };
}
export interface TelosLine {
  /** Independent start/end pairs, with no connector between unrelated segments. */
  segments?: boolean;
  /** Finite annotations participate in whole-model framing; reference grids do not. */
  includeInFit?: boolean;
  /** Presentation-only guides must not intercept engineering picks. */
  pickable?: boolean;
  /** Fade finite reference-grid endpoints without changing engineering edge coverage. */
  fadeEnds?: boolean;
  id: string;
  points: NumericArray;
  identity: TelosIdentity;
  transform?: NumericArray;
  widthPixels?: number;
  color?: readonly number[];
  selected?: boolean;
  overlay?: boolean;
  visible?: boolean;
  depthMode?: TelosDepthMode;
}
export interface TelosShaderArtifact {
  shaderId: string;
  wgsl: string;
  vertexEntryPoint: string;
  fragmentEntryPoint: string;
  bindings: readonly {
    group: number;
    binding: number;
    kind: "uniform" | "rgba32float" | "non-filtering";
    byteSize: number;
  }[];
  capabilities: readonly string[];
  sourceIdentity: string;
}
/** Rays/1 uses 72-byte vertices; rays/2 adds metallic at location 6 (76 bytes).
 * Both start with a 32-byte tint/roughness header. Parameter vectors follow at byte 32 or live in a separate texture. Rigid occurrences only. */
export interface TelosField {
  artifact: TelosShaderArtifact;
  parameters?: readonly number[] | null;
  identity: TelosIdentity;
  bounds: { minimum: Vec3; maximum: Vec3 };
  transform?: NumericArray;
  material: TelosMaterial;
  proxy?: TelosGeometry;
  visible?: boolean;
  /** Normal mesh fallback while executable GPU state is pending or rejected. */
  fallback?: TelosMesh;
  selected?: boolean;
}
export interface TelosScene {
  meshes: readonly TelosMesh[];
  lines: readonly TelosLine[];
  fields: readonly TelosField[];
  projectionDiagnostics?: readonly {
    definitionId: string;
    qualification?: string;
    status: string;
    shaderId?: string;
    reason?: string | null;
  }[];
}
export interface TelosHit extends TelosIdentity {
  triangleIndex?: number;
  worldPosition: number[];
  worldNormal: number[] | null;
  distance: number;
}
export interface ConceptDisplayWire {
  readonly id: string;
  readonly owner: string;
  readonly kind: string;
  readonly points: readonly number[];
  readonly provenance: string;
}
export interface DisplayPacket {
  removalPlan?: import("./modelView.js").RemovalPlan | null;
  definitions: readonly (TelosGeometry & {
    concepts?: readonly ConceptDisplayWire[];
    edges?: readonly {
      edgeId: string;
      points: readonly (readonly number[])[];
      closed: boolean;
    }[];
    cir?: {
      qualification: string;
      structuralIdentity?: string | null;
      parameters?: readonly number[] | null;
      minimumMm?: readonly number[] | null;
      maximumMm?: readonly number[] | null;
    } | null;
    shader?: {
      artifact?: TelosShaderArtifact | null;
      status: string;
      reason?: string | null;
    } | null;
  })[];
  occurrences: readonly {
    concepts?: readonly ConceptDisplayWire[];
    id: string;
    definitionId?: string;
    semanticEntityId: string;
    transform: NumericArray;
    material?: TelosMaterial | null;
  }[];
}
