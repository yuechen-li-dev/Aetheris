export type DiagnosticSeverity = 'info' | 'warning' | 'error';
export type Unit = 'mm' | 'cm' | 'm' | 'deg' | 'rad' | 's' | 'ms';
export interface SourceReference { readonly source: string; readonly line: number; readonly column: number; readonly start: number; readonly length: number }
export interface InputOrigin {
  readonly input: string;
  readonly kind: 'Argument' | 'Override' | 'Default' | 'PatternRow' | 'Capture' | 'Missing';
  readonly sourceSpan: { readonly start: number; readonly length: number } | null;
  readonly dependency: string | null;
}
export interface Diagnostic {
  readonly severity: DiagnosticSeverity;
  readonly code: string;
  readonly message: string;
  readonly source?: SourceReference;
  readonly details?: string;
  readonly applicationIdentity?: string | null;
  readonly inputOrigins?: readonly InputOrigin[];
}
export interface UnitValue { readonly value: number; readonly unit: Unit }
export interface EditableProperty { readonly id: string; readonly ownerEntityId: string; readonly name: string; readonly type: 'Length' | 'Angle' | 'Integer' | 'Number' | 'Boolean' | 'Enum'; readonly unit: Unit; readonly value: number; readonly writable: boolean; readonly source: SourceReference }
/** Named through-hole. Center is support-local, entry and exit are in world space. */
export interface HoleMeasurement {
  readonly featureId: string; readonly name: string; readonly kind: string; readonly support: string; readonly method: string;
  readonly centerMm: readonly number[]; readonly entryMm: readonly number[]; readonly exitMm: readonly number[]; readonly axis: readonly number[];
  readonly diameterMm: number; readonly depthMm: number;
  readonly counterboreDiameterMm?: number | null; readonly counterboreDepthMm?: number | null;
  readonly countersinkDiameterMm?: number | null; readonly countersinkDepthMm?: number | null;
}
export interface ModelTreeNode { readonly holeMeasurement?: HoleMeasurement | null; readonly id: string; readonly kind: string; readonly name: string; readonly parentId?: string; readonly children: readonly string[]; readonly visible: boolean; readonly source?: SourceReference; readonly holeDiameterMm?: number | null; readonly semanticConstruct?: string | null; /** A hole's support face, its center in that face's local frame, and the world point when resolved. */ readonly holePlacement?: { readonly face: string; readonly u: number; readonly v: number; readonly pointMm: readonly number[] | null } | null }
export interface ModelTree { readonly rootId: string; readonly nodes: readonly ModelTreeNode[] }
export type SourceAddressability = 'AuthoredStable' | 'DerivedStable' | 'ImportedStable' | 'RuntimeOnly' | 'Ambiguous' | 'Unstable';
export interface MeshRange { readonly startTriangle: number; readonly triangleCount: number; readonly faceId: string; readonly semanticEntityId: string | null; readonly semanticTopologyId?: string | null; readonly topologyKind?: 'Face'; readonly outputRole?: string | null; readonly originFeature?: string | null; readonly sourceAddressability?: SourceAddressability; readonly selector?: string | null; readonly selectorReason?: string | null; readonly source?: SourceReference | null; readonly buildRevision?: number }
export interface SelectionDescription { readonly semanticEntityId: string; readonly faceId: string; readonly occurrenceId: string; readonly definitionId: string; readonly semanticTopologyId: string | null; readonly topologyKind: string; readonly outputRole: string | null; readonly originFeature: string | null; readonly selector: string | null; readonly sourceAddressability: SourceAddressability; readonly selectorReason: string | null; readonly source: SourceReference | null; readonly buildRevision: number; readonly sourceAddressable: boolean }
export interface DisplayEdgePolyline { readonly edgeId: string; readonly points: readonly (readonly number[])[]; readonly closed: boolean; readonly semanticEntityId?: string; readonly semanticTopologyId?: string | null; readonly topologyKind?: 'Edge'; readonly outputRole?: string | null; readonly originFeature?: string | null; readonly sourceAddressability?: SourceAddressability; readonly selector?: string | null; readonly selectorReason?: string | null; readonly source?: SourceReference | null; readonly buildRevision?: number }
export interface CirRetention { readonly schema: 'aetheris/cir-retention/1'; readonly definitionId: string; readonly qualification: 'cir-qualified' | 'mesh'; readonly fallbackReason: string | null; readonly structuralIdentity: string | null; readonly fieldSource: string | null; readonly parameters?: readonly number[] | null; readonly minimumMm: readonly number[] | null; readonly maximumMm: readonly number[] | null }
export interface ResolvedDisplayMaterial { readonly baseColor: readonly number[]; readonly roughness: number; readonly metallic: number; readonly opacity: number; readonly emissive: readonly number[] }
export interface DisplayShaderArtifact { readonly schema: 'aetheris/display-shader/1'; readonly shaderId: string; readonly wgsl: string; readonly vertexEntryPoint: string; readonly fragmentEntryPoint: string; readonly bindings: readonly { readonly group: number; readonly binding: number; readonly kind: 'uniform' | 'rgba32float' | 'non-filtering'; readonly byteSize: number }[]; readonly capabilities: readonly string[]; readonly sourceIdentity: string; readonly compilerVersion: string }
/** Opaque, normalized geometry for another worker running this same SDK build. */
export interface StepInspectionPacket { readonly id: string; readonly root: number; readonly entities: string; readonly millimetresPerUnit: number; readonly accuracyMillimetres: number | null; readonly angleScale: number }
export interface StepInspectionPart {
  readonly equivalentTo?: string | null;
  readonly id: string; readonly name: string; readonly root: number | null;
  readonly lines: Float64Array | readonly number[]; readonly faces: number;
}
export interface AssemblyBom {
  readonly name: string; readonly provisional: boolean; readonly schema: 'aetheris/bom/1';
  readonly structure: readonly {id:string;parentId?:string|null;name:string;path:string;definition:string;definitionName:string;isPart:boolean;material?:string|null;partNumber?:string|null;revision?:string|null;unsupported:boolean}[];
  readonly items: readonly {item:number;definition:string;definitionName:string;description:string;material?:string|null;partNumber?:string|null;revision?:string|null;quantity:number;occurrences:readonly string[];unsupported:boolean}[];
}
export interface DisplayMesh { readonly bom?: AssemblyBom }
export interface StepInspection {
  readonly bom?: AssemblyBom;
  readonly sessionId: string; readonly parts: readonly StepInspectionPart[];
  readonly occurrences: readonly DisplayMeshOccurrence[]; readonly warnings: readonly string[];
}
export interface DisplayCamera { readonly name: string; readonly transform: readonly number[]; readonly lookAtMm?: readonly number[]; readonly fovDegrees: number }
export interface ConceptDisplayWire { readonly id: string; readonly owner: string; readonly kind: string; readonly points: readonly number[]; readonly provenance: string }
export interface DisplayMeshDefinition { readonly deferredMesh?: boolean; readonly concepts?: readonly ConceptDisplayWire[]; readonly id: string; readonly identity: string; readonly positions: Float64Array; readonly normals: Float64Array; readonly indices: Uint32Array; readonly ranges: readonly MeshRange[]; readonly edges?: readonly DisplayEdgePolyline[]; readonly cir?: CirRetention | null; readonly displayPath?: 'mesh' | 'cir'; readonly fallbackReason?: string | null; readonly shader?: { readonly artifact: DisplayShaderArtifact | null; readonly status: string; readonly reason: string | null; readonly cacheHit: boolean; readonly generationMilliseconds: number }; readonly geometryRevision?: string | null; readonly diagnostics?: readonly { readonly code: string; readonly message: string; readonly faceId?: string | null }[] }
export interface DisplayMeshOccurrence { readonly concepts?: readonly ConceptDisplayWire[]; readonly id: string; readonly path: string; readonly parentId?: string; readonly definitionId?: string; readonly semanticEntityId: string; readonly transform: readonly number[]; readonly material?: ResolvedDisplayMaterial | null; readonly kind?: string }
export interface DisplayBoundary { readonly path: string; readonly room: string; readonly kind: string; readonly frame: readonly number[]; readonly widthMm: number; readonly heightMm: number; readonly openings: readonly string[] }
export interface DisplayMesh { readonly schema: 'aetheris/display-mesh/1' | 'aetheris/assembly-display-mesh/1' | 'aetheris/scene-display-mesh/1'; readonly name: string; readonly units: 'mm'; readonly definitions: readonly DisplayMeshDefinition[]; readonly occurrences: readonly DisplayMeshOccurrence[]; readonly cameras?: readonly DisplayCamera[]; readonly minimumMm?: readonly number[]; readonly maximumMm?: readonly number[]; readonly boundaries?: readonly DisplayBoundary[]; readonly annotations?: readonly PmiDisplayAnnotation[] }
/** AP242-authoritative requirements and separate presentation curves, Z-up millimetres. */
export interface PmiDisplayAnnotation {
  readonly bundle?: string | null;
  readonly bundleView?: 'TOP' | 'FRONT' | 'RIGHT' | null;
  readonly id: string; readonly kind: string; readonly name: string; readonly text: string;
  readonly value: number | null; readonly tolerancePlus: number | null; readonly toleranceMinus: number | null;
  readonly stepFaceEntities: readonly number[]; readonly anchor: readonly number[];
  readonly labelPosition: readonly number[]; readonly textHeight: number;
  readonly lines: readonly (readonly (readonly number[])[])[];
  readonly placement?: PmiLabelPlacement | null;
  readonly target?: { readonly kind: 'PlanePatch' | 'CylinderWall'; readonly normal: readonly number[]; readonly stemLength: number; readonly surfaceOffset: number;
    readonly positions: readonly number[]; readonly normals: readonly number[]; readonly indices: readonly number[];
    readonly lines: readonly (readonly (readonly number[])[])[] } | null;
  /** The ASME drawing presentation (as exported to annotated GLB): drafting lines, filled glyphs and backing panels. */
  readonly drawing?: { readonly lines: readonly (readonly (readonly number[])[])[];
    readonly fill: { readonly positions: readonly number[]; readonly indices: readonly number[] } | null;
    readonly panel: { readonly positions: readonly number[]; readonly indices: readonly number[] } | null } | null;
}
/** World-space label bounds and movable spans in the drawing buffers. */
export interface PmiLabelPlacement {
  readonly key: string;
  readonly normal: readonly number[];
  readonly bounds: readonly (readonly number[])[] | null;
  readonly lineStart: number;
  readonly lineCount: number;
  readonly glyphStart: number;
  readonly glyphCount: number;
  readonly fillVertices: number;
  readonly panelVertices: number;
  readonly leaderLine: number | null;
  readonly alias: boolean;
}
export type PmiOffsets = Readonly<Record<string, readonly [number, number, number]>>;
export interface MeshRange { readonly surfaceKind?: string | null; readonly diameterMm?: number | null }
export interface SelectionDescription { readonly surfaceKind?: string | null; readonly diameterMm?: number | null }
export interface PlanarFaceSupport { readonly origin: readonly number[]; readonly x: readonly number[]; readonly y: readonly number[]; readonly normal: readonly number[]; readonly boundary: readonly (readonly number[])[]; readonly excludedDisks?: readonly { readonly center: readonly number[]; readonly radius: number }[] }
export interface SelectionDescription { readonly support?: PlanarFaceSupport | null }
/** Exactly one source-owned edge. Admission and positive dimensions are checked by Preview. */
export interface SingleEdgeFinishSelection { readonly body: string; readonly face: string; readonly target: string; readonly label: string; readonly filletSupported?: boolean }
export interface SelectionDescription { readonly edgeFinish?: SingleEdgeFinishSelection | null }
export interface SelectionDescription { readonly edgeFinishReason?: string | null }
export interface DisplayEdgePolyline { readonly edgeFinish?: SingleEdgeFinishSelection | null }
export interface DisplayEdgePolyline { readonly edgeFinishReason?: string | null }
/** The PMI `Reference` an edge can be labeled with. `between` and `target` name faces, which a toleranced `Distance` or
 * `HoleDiameter` can hold later; `edge` names only the edge, and `reason` says why. Without a `form`, `reason` says why not. */
export interface EdgeReference {
  readonly form: 'between' | 'target' | 'edge' | null;
  readonly measure: 'distance' | 'diameter' | 'radius' | 'edge length' | null;
  readonly valueMm: number | null;
  readonly selectors: readonly string[];
  readonly reason: string | null;
}
export interface SelectionDescription { readonly reference?: EdgeReference | null }
export interface DisplayEdgePolyline { readonly reference?: EdgeReference | null }
export interface MeshRange { readonly support?: PlanarFaceSupport | null }
/** Compiled part scope. Sites are local to a characteristic. Face numbers locate this build only. */
export interface CharacteristicPlan {
  readonly schema: 'aetheris/characteristics/1';
  readonly items: readonly {
    readonly item: {
      readonly name: string; readonly record: string; readonly kind: string; readonly suggestedMethod: string;
      readonly bundle: string | null; readonly featureId: string | null; readonly targets: readonly string[];
      readonly faces: readonly number[]; readonly quantity: number; readonly nominal: number | null;
      readonly plus: number | null; readonly minus: number | null; readonly basic: boolean;
      readonly requirement: { readonly source: string; readonly provenance: string | null; readonly minimum: number | null; readonly maximum: number | null } | null;
      readonly zoneForm: string | null; readonly zoneTolerance: number | null; readonly datumReferences: readonly string[];
      readonly modifiers: readonly string[]; readonly note: string | null;
    };
    readonly source: 'Design' | 'Overlay' | 'STEP';
    readonly sites: readonly { readonly target: string; readonly faces: readonly number[] }[];
    readonly review: string | null;
  }[];
}
export interface DisplayMesh { readonly characteristicPlan?: CharacteristicPlan | null }
export interface DisplayMesh { readonly removalPlan?: AssemblyRemovalPlan | null }
export interface AssemblySupportCheck {
  readonly removed?: string | null; readonly status: "Clear" | "Blocked" | "Unresolved";
  readonly part: string; readonly supports: readonly string[]; readonly marginMm?: number | null;
  readonly message: string;
}
export interface AssemblyRemovalPlan {
  readonly support?: {
    readonly gravity?: string | null; readonly states: readonly AssemblySupportCheck[];
    readonly failure?: AssemblySupportCheck | null;
  } | null;
  readonly orderChanges?: readonly {
    readonly movedFirst: string; readonly deferred: string; readonly reason: string;
    readonly previousCheck?: AssemblyToolCheck | null;
  }[];
  readonly toolChecks?: readonly AssemblyToolCheck[];
  readonly status: 'Complete' | 'Blocked' | 'Unresolved';
  readonly base: string;
  readonly message: string;
  readonly steps: readonly { readonly id: string; readonly path: string; readonly direction: string; readonly offsetMm: readonly number[] }[];
  readonly blocks: readonly { readonly part: string; readonly direction: string; readonly obstacle: string }[];
}
export interface AssemblyToolCheck {
  readonly decision?: {
    readonly inventory: string; readonly selectedIndex?: number | null;
    readonly alternatives: readonly {
      readonly name: string; readonly kind: string; readonly startDeg?: number | null;
      readonly status: "Clear" | "Blocked" | "Unresolved"; readonly phase: string;
      readonly obstacle?: string | null; readonly radialGapMm?: number | null; readonly reason: string;
    }[];
  } | null;
  readonly part: string; readonly tool: string; readonly phase: string; readonly status: 'Clear' | 'Blocked' | 'Unresolved';
  readonly obstacle?: string | null; readonly radialGapMm?: number | null; readonly requiredClearanceMm: number;
  readonly message: string;
  readonly witness?: {
    readonly id: string; readonly obstacleId?: string | null; readonly removedIds: readonly string[];
    readonly centerMm: readonly number[]; readonly direction: string;
    readonly dimensions: { readonly kind: string; readonly acrossFlats: number; readonly outerDiameter: number;
      readonly engagement: number; readonly clearance: number; readonly handleLength: number;
      readonly handleWidth: number; readonly thickness: number; readonly start: number; readonly swing: number };
  } | null;
}
export interface StepFinding { readonly code: string; readonly message: string }
export interface StepBoreProfile {
  readonly family: 'Shaft' | 'Counterbore' | 'Countersink'; readonly blindDepth?: number | null;
  readonly mouthDiameter?: number | null; readonly counterboreDepth?: number | null; readonly includedAngle?: number | null;
}
export interface StepHole {
  readonly profile?: StepBoreProfile; readonly sign?: number;
  readonly feature?: string | null; readonly faces: readonly number[];
  readonly openingWall?: number | null; readonly recessed: boolean;
  readonly id: string; readonly walls: readonly number[]; readonly entry: number;
  readonly center: readonly number[]; readonly axis: number; readonly diameter: number; readonly depth: number;
}
export interface StepOffsetGuide {
  readonly axis: number; readonly sign: number; readonly size: number; readonly minimumSize: number; readonly clearance: number;
  readonly through: number; readonly recesses: number; readonly blind: number; readonly limit: string; readonly anchor: readonly number[];
}
export interface StepOffsetChoice { readonly face: number; readonly entity: number; readonly guide?: StepOffsetGuide | null; readonly reason?: string | null }
export interface StepPrism {
  readonly entity: number; readonly cap: number; readonly walls: readonly number[]; readonly deck: number;
  readonly boss: boolean; readonly level: number; readonly bottom: number; readonly size: number; readonly bores: number;
  readonly profile: { readonly kind: 'Rect' | 'RoundedRect' | 'Circle' | 'Slot'; readonly x: number; readonly y: number;
    readonly width: number; readonly length: number; readonly radius: number };
}
export interface StepFinish {
  readonly entity: number; readonly faces: readonly number[]; readonly kind: 'Fillet' | 'Chamfer'; readonly size: number; readonly rim: boolean;
}
export interface StepCircularRim {
  readonly entity: number; readonly edgeSelector: boolean; readonly edges: readonly number[]; readonly faces: readonly number[];
  readonly hole: boolean; readonly x: number; readonly y: number; readonly z: number; readonly diameter: number;
  readonly kind?: StepFinish['kind'] | null; readonly size: number;
}
export interface StepSectionPattern {
  readonly entity: number; readonly members: readonly number[]; readonly boss: boolean;
  readonly centerX: number; readonly centerY: number; readonly columns: number; readonly rows: number;
  readonly pitchX: number; readonly pitchY: number;
}
export interface StepHolePattern {
  readonly entity: number; readonly faces: readonly number[]; readonly layout: 'Grid' | 'Row' | 'Circle';
  readonly count: number; readonly axis: number; readonly sign: number; readonly station: number;
  readonly centerU: number; readonly centerV: number; readonly columns: number; readonly rows: number;
  readonly pitchU: number; readonly pitchV: number; readonly circleDiameter: number; readonly phase: number;
  readonly diameter: number; readonly depth: number; readonly profile: StepBoreProfile;
}
export interface StepAsset {
  readonly sectionPatterns?: readonly StepSectionPattern[];
  readonly holePatterns?: readonly StepHolePattern[];
  readonly circularRims?: readonly StepCircularRim[];
  readonly finishes?: readonly StepFinish[];
  readonly sections?: readonly StepPrism[];
  readonly offsets?: readonly StepOffsetChoice[];
  readonly holes?: readonly StepHole[]; readonly importTolerance?: number;
  readonly path: string; readonly sha256: string; readonly evidence: string;
  readonly originatingSystem?: string | null; readonly exporter?: string | null; readonly organization?: string | null;
  readonly originalQualification?: StepAsset['qualification'];
  readonly qualification: {
    readonly status: string; readonly geometryStatus: string;
    readonly displayStatus?: string; readonly boundFaces?: number; readonly displayedFaces?: number | null;
    readonly sourceDistanceAccuracyMillimetres?: number | null; readonly maximumEndpointGapMillimetres?: number;
    readonly pcurveEvidence?: { readonly maximumReconstructionDeviation: number };
    readonly tolerances?: readonly StepFinding[]; readonly repairs?: readonly StepFinding[];
    readonly reasons?: readonly StepFinding[]; readonly displayReasons?: readonly StepFinding[];
  } | null
}
export interface DisplayMesh { readonly importedAsset?: StepAsset | null }
export interface ChangeSet { readonly changedEntityIds: readonly string[]; readonly addedEntityIds: readonly string[]; readonly removedEntityIds: readonly string[]; readonly meshChanged: boolean; readonly diagnosticsChanged: boolean }
export interface RebuildResult { readonly success: boolean; readonly revision: number; readonly diagnostics: readonly Diagnostic[]; readonly retainedPreviousGeometry: boolean; readonly changes?: ChangeSet }
export interface RuntimeCapabilities { readonly compile: boolean; readonly solidModeling: boolean; readonly assembly: boolean; readonly displayMesh: boolean; readonly propertyInspection: boolean; readonly parameterRebuild: boolean; readonly stepExport: boolean; readonly artifactExport?: boolean; readonly sheetMetal: boolean; readonly fea: boolean; readonly externalStepImport: boolean; readonly forgeSubprocess: boolean; readonly cancellation: boolean; readonly worker: boolean }
export interface RuntimeInfo { readonly packageVersion: string; readonly runtimeVersion: string; readonly sourceRevision?: string | null; readonly execution?: 'wasm' | 'dotnet'; readonly contractVersion: 'aetheris/web-editor-contract/1'; readonly language: 'Firmament'; readonly capabilities: RuntimeCapabilities }
export interface WorkerTiming { readonly operation: string; readonly executionMilliseconds: number; readonly transportMilliseconds: number; readonly payloadBytes: number; readonly initialization?: { readonly moduleImportMilliseconds: number; readonly runtimeCreateMilliseconds: number; readonly assemblyExportsMilliseconds: number } | null }
export interface OperationOptions { readonly signal?: AbortSignal; readonly sourceRevision?: string; readonly performance?: boolean }
export interface CompileOptions extends OperationOptions { readonly sourceName?: string; readonly projectDocuments?: Readonly<Record<string, string>> }
export interface LanguageOptions { readonly sourceName?: string; readonly sourceRevision: string; readonly projectDocuments?: Readonly<Record<string, string>>; readonly projectRoot?: string }
export interface LanguageField { readonly name: string; readonly spelling?: string; readonly type: string; readonly required: boolean; readonly meaning: string; readonly default?: string | null; readonly choices?: readonly string[] | null }
export interface LanguageEntry { readonly constructId: string; readonly name: string; readonly context: string; readonly source: string; readonly insertText?: string | null; readonly snippet?: string | null }
export interface LanguageSymbol { readonly name: string; readonly kind: string; readonly detail: string; readonly start: number; readonly length: number }
export interface LanguageCompletion { readonly document: string; readonly revision: string; readonly context: string; readonly replaceStart: number; readonly replaceLength: number; readonly fields: readonly LanguageField[]; readonly missingRequiredFields: readonly string[]; readonly entries?: readonly LanguageEntry[] | null; readonly values?: readonly string[] | null; readonly symbols?: readonly LanguageSymbol[] | null; readonly signature?: LanguageCallSignature | null }
export interface LanguageCallSignature { readonly name: string; readonly result?: string | null; readonly parameters: readonly { readonly name: string; readonly type: string }[]; readonly activeParameter: number }
export interface LanguageToken { readonly start: number; readonly length: number; readonly kind: 'keyword' | 'construct' | 'type' | 'identifier' | 'field' | 'number' | 'unit' | 'string' | 'comment' | 'punctuation' | 'selector' | 'value' }
export interface LanguageAnalysis { readonly document: string; readonly revision: string; readonly tokens: readonly LanguageToken[]; readonly diagnostics: readonly Diagnostic[] }
export interface OutlineSpan { readonly start: number; readonly length: number }
export interface OutlineField { readonly name: string; readonly text: string; readonly shape: 'quantity' | 'number' | 'string' | 'boolean' | 'version' | 'entityreference' | 'reference' | 'member' | 'sequence' | 'call' | 'specialization' | 'object' | 'expression' | 'other'; readonly span: OutlineSpan; readonly valueSpan: OutlineSpan }
/** One declaration. `id` is its name path (`MotorMount/Modify:Body/Pilot`): stable across edits that keep names, kinds and nesting. */
export interface TemplateValue {
  readonly path: string; readonly type: string; readonly text: string; readonly origin: string;
  readonly number: number | null; readonly unit: string | null; readonly minimum?: TemplateInputBound | null; readonly maximum?: TemplateInputBound | null;
}
export interface TemplatePreset {
  readonly path: string; readonly table: string; readonly rowType: string; readonly keyField: string | null; readonly row: number;
  readonly owner: string; readonly selectorSpan: OutlineSpan; readonly selectorText: string; readonly editable: boolean;
  readonly options: readonly { readonly selector: string; readonly fields: readonly TemplateValue[] }[];
}
export interface TemplateControls {
  readonly template: string; readonly inputs: readonly TemplateInput[]; readonly presets: readonly TemplatePreset[]; readonly values: readonly TemplateValue[];
  readonly issues: readonly { readonly input: string; readonly requirement: string; readonly message: string; readonly limit: number; readonly exclusive: boolean; readonly lower: boolean }[];
}
export interface ReferenceEvidence { readonly target: string; readonly faces: readonly number[]; readonly valueMm?: number | null; readonly problem?: string | null }
export interface ReferenceChange {
  readonly kind: string; readonly scope: string; readonly name: string; readonly status: 'Missing' | 'Retargeted' | 'Unresolved' | 'Added' | 'Preserved';
  readonly before?: ReferenceEvidence | null; readonly after?: ReferenceEvidence | null; readonly advice?: string | null;
}
export interface PresetReplayResult {
  readonly success: boolean; readonly references: readonly ReferenceChange[];
  readonly diagnostics: readonly { readonly revision: string; readonly code: string; readonly message: string }[];
}
export interface TemplateInputBound { readonly value: number; readonly exclusive: boolean; readonly requirement: string }
export interface TemplateInput { readonly insertPrefix?: string | null; readonly name: string; readonly type: 'Length' | 'Angle' | 'Int' | 'Float'; readonly unit: string; readonly value: number; readonly text: string; readonly valueSpan: OutlineSpan; readonly minimum?: TemplateInputBound | null; readonly maximum?: TemplateInputBound | null }
export interface OutlineNode { readonly templateControls?: TemplateControls | null; readonly id: string; readonly kind: string; readonly variant: string | null; readonly modifiers: readonly string[]; readonly name: string | null; readonly occurrence: boolean; readonly parentId: string | null; readonly order: number; readonly span: OutlineSpan; readonly nameSpan: OutlineSpan | null; readonly schemaId: string | null; readonly parameters: readonly string[]; readonly fields: readonly OutlineField[]; readonly children: readonly string[]; /** A bare call placed in a body (`MountHole(center: …)`): `kind` is the callee, `fields` its arguments (positional ones named `#1`…). */ readonly placementControls?: { readonly translationMm: readonly number[]; readonly axis: string; readonly angleDegrees: number; readonly readOnlyReason?: string | null } | null; readonly call?: boolean; /** The initializer of a value declaration (`Static Thickness: Length = 8mm`), named `=`. */ readonly value?: OutlineField | null; /** The declared type annotation, as written. */ readonly annotation?: string | null; /** Declared parameters with types and defaults (Feature, Template). */ readonly signature?: readonly OutlineParameter[] }
export interface OutlineParameter { readonly name: string; readonly type: string; readonly default: string | null }
/** A resolved name use from one declaration to another. `via` is `field:<Name>`, `clause:<Using|Over|On|From|Key>`, `target`, `body`, `argument:<Name|type>`, `annotation`, `result` or `initializer`; nested object fields append `.<Name>`. */
export interface OutlineEdge { readonly from: string; readonly to: string; readonly kind: 'reference' | 'call' | 'specialization' | 'modifies' | 'asserts' | 'recognizes'; readonly via: string; readonly member: string | null; readonly span: OutlineSpan; readonly ambiguous: boolean; readonly toDocument: string | null }
/** A name use no declaration answers: a builtin, a vocabulary word, or a declaration outside the given documents. */
export interface OutlineExternal { readonly from: string; readonly name: string; readonly member: string | null; readonly kind: string; readonly via: string; readonly span: OutlineSpan }
export interface LanguageOutline { readonly version: 'firmament-outline/1'; readonly document: string; readonly revision: string; readonly nodes: readonly OutlineNode[]; readonly edges: readonly OutlineEdge[]; readonly externals: readonly OutlineExternal[]; readonly diagnostics: readonly { readonly severity: string; readonly code: string; readonly message: string; readonly span: OutlineSpan | null }[] }
/** A declaration to write: `Modifiers Kind<Variant> Name { Field: Value ... }`. Values are Firmament source text. */
export interface DeclarationSpec { readonly kind: string; readonly variant?: string | null; readonly modifiers?: readonly string[] | null; readonly name?: string | null; readonly fields?: readonly { readonly name: string; readonly value: string }[] | null }
/** One structural edit, addressed by outline node ids. Operations apply in order; each later one sees the ids the earlier ones produced. */
export type LanguageEditOperation =
  | { readonly kind: 'setTablePreset' | 'setInstancePreset'; readonly node: string; readonly field: string; readonly value: string; readonly span?: OutlineSpan }
  | { readonly kind: 'setPatternSource' | 'setPatternBody'; readonly node: string; readonly value: string }
  | { readonly kind: 'setSetEntry'; readonly node: string; readonly field: string; readonly value: string }
  | { readonly kind: 'setValue'; readonly node: string; readonly value: string }
  | { readonly kind: 'setField'; readonly node: string; readonly field: string; readonly value: string }
  | { readonly kind: 'removeField'; readonly node: string; readonly field: string }
  | { readonly kind: 'insertDeclaration'; readonly parent: string | null; readonly declaration?: DeclarationSpec; readonly source?: string; readonly name?: string; readonly after?: string; readonly first?: boolean }
  | { readonly kind: 'removeDeclaration'; readonly node: string }
  | { readonly kind: 'renameDeclaration'; readonly node: string; readonly name: string }
  | { readonly kind: 'moveDeclaration'; readonly node: string; readonly after?: string; readonly first?: boolean }
  | { readonly kind: 'insertFeature'; readonly node: string; readonly source: string; readonly name?: string }
  | { readonly kind: 'extractFeature'; readonly node: string; readonly name: string; readonly parameters?: readonly string[] }
  | { readonly kind: 'nameFeature'; readonly node?: string; readonly span?: OutlineSpan; readonly name?: string }
  | { readonly kind: 'replaceDeclaration'; readonly node: string; readonly source: string }
  | { readonly kind: 'patternFeature'; readonly node: string; readonly name: string; readonly grid: { readonly columns: number; readonly rows: number; readonly pitchXmm: number; readonly pitchYmm: number } }
  | { readonly kind: 'extrudeProfile'; readonly node: string; readonly value: string; readonly name?: string }
  | { readonly kind: 'pocketProfile'; readonly node?: string; readonly parent: string; readonly value: string; readonly name?: string; readonly declaration?: DeclarationSpec }
  | { readonly kind: 'setPlacement'; readonly node: string; readonly placement: { readonly translationMm: readonly number[]; readonly axis: 'X' | 'Y' | 'Z'; readonly angleDegrees: number } };
/** The edited source and the single replacement `[start, start + length)` → `replacement` that produces it from the original. `nodes` holds the outline id each operation left behind (created, renamed or edited), in order; removals add none. */
export interface LanguageEdit { readonly document: string; readonly revision: string; readonly text: string; readonly changed: boolean; readonly edit: { readonly start: number; readonly length: number; readonly replacement: string }; readonly nodes: readonly string[]; readonly warnings: readonly string[] }
/** Something a visual editor can add. `placement` `model` inserts with `insertDeclaration`; `feature` with `insertFeature` on a body. `source` declares `nameStem`; pass a unique `name` with the insert. Every item is proven to build. */
export interface PaletteItem { readonly id: string; readonly label: string; readonly category: string; readonly description: string; readonly placement: 'model' | 'feature'; readonly nameStem: string; readonly source: string; readonly requiresEmptyModel?: boolean }
export interface LanguagePalette { readonly version: 'firmament-palette/1'; readonly items: readonly PaletteItem[] }
export interface PatternRow { readonly authored?: string | null; readonly key: string; readonly ordinal: number; readonly value: string; readonly coordinates: readonly number[] | null; readonly stableId: string | null; readonly generatedIds: readonly string[]; readonly span: OutlineSpan | null }
export interface PatternLayout { readonly node: string; readonly name: string; readonly elementType: string; readonly kind: string; readonly rows: readonly PatternRow[] }
export interface PatternApplication { readonly node: string; readonly name: string; readonly source: string | null; readonly body: string; readonly controls: readonly string[]; readonly consumers: readonly string[]; readonly readOnlyReason: string | null }
export interface PatternProjection { readonly version: 'firmament-patterns/1'; readonly document: string; readonly revision: string; readonly layouts: readonly PatternLayout[]; readonly patterns: readonly PatternApplication[]; readonly diagnostics: readonly { severity: string; code: string; message: string; span: OutlineSpan | null }[]; readonly validationLevel: 'LayoutResolvedNotBuilt' | 'Unresolved' }
export interface SketchControl { id: string; label: string; authored: string; value: number; unit: string; editable: boolean; parameter: string | null; readOnlyReason: string | null; span: { start: number; length: number } }
export interface SketchShape { id: string; name: string; kind: string; center: readonly number[]; controls: readonly SketchControl[] }
export interface SketchCurve {
  id: string; name: string; kind: string; points: readonly (readonly number[])[]; center: readonly number[] | null;
  radius: number; startAngle: number; sweep: number; minorRadius: number; rotation: number;
  /** Resolver evidence. Its sourceSpan can identify lowered source; use control spans for authored navigation. */
  provenance?: { stableId: string; conceptStableId: string; sourceSpan: string; derivation: string; sourceFrame: string; tracedFrom?: string | null; reversed: boolean; pipelineIndex?: number | null; invocationSourceRange?: string | null };
}
export interface SketchProjection {
  construction?: DraftConstruction; version: 'firmament-sketch/1'; document: string; revision: string; node: string | null;
  profiles: readonly { id: string; name: string }[]; emptyModels: readonly { id: string; name: string }[];
  openingReferences: readonly { id: string; name: string }[];
  frame: { name: string; origin: readonly number[]; x: readonly number[]; y: readonly number[]; normal: readonly number[] } | null;
  loops: readonly { name: string; isOuter: boolean; curves: readonly SketchCurve[] }[];
  shapes: readonly SketchShape[]; diagnostics: readonly { severity: string; code: string; message: string; span: { start: number; length: number } | null }[];
  validationLevel: 'ProfileResolvedNotBuilt' | 'Unresolved';
}
export interface SketchEditRequest { kind: 'dimensions' | 'create' | 'opening' | 'construction' | 'constructionDimensions'; construction?: DraftOperation; node?: string | null; shape?: string; changes?: readonly { control: string; value: number; /** An explicit source expression instead of a number, e.g. `rect1Width / 2`. */ expression?: string }[]; x?: number; y?: number; reference?: string; anchor?: string; diameter?: number; width?: number; height?: number }

export interface LanguageHover { readonly document: string; readonly revision: string; readonly start: number; readonly length: number; readonly title: string; readonly description: string }
export interface LanguageFormat { readonly document: string; readonly revision: string; readonly text: string; readonly changed: boolean }
export interface SemanticFieldSchema { readonly id: string; readonly name: string; readonly kind: string; readonly unit: 'None' | 'Length' | 'Angle'; readonly required: boolean; readonly default: string | null; readonly choices: readonly string[]; readonly variants?: readonly string[]; readonly description: string | null; readonly sourceEditable: boolean }
export interface SemanticOutputSchema { readonly id: string; readonly name: string; readonly kind: string; readonly sourceAddressable: boolean; readonly sourceRole: string | null }
export interface SemanticConstructSchema { readonly id: string; readonly name: string; readonly context: string | null; readonly entry: string | null; readonly description: string | null; readonly compatibilityAlias: string | null; readonly fields: readonly SemanticFieldSchema[]; readonly outputs: readonly SemanticOutputSchema[] }
export interface SemanticSchema { readonly version: 'firmament-semantic-schema/1'; readonly projectionVersion: 'firmament-field-projection/1'; readonly constructs: readonly SemanticConstructSchema[] }
export interface ProjectedValue { readonly valueKind: string; readonly text: string; readonly number?: number | null; readonly components?: readonly number[] | null; readonly unit?: string | null }
export interface FieldProjection { readonly fieldId: string; readonly name: string; readonly kind: string; readonly unit: string; readonly effectiveValue: ProjectedValue | null; readonly authoredValue: string | null; readonly origin: 'Authored' | 'Defaulted' | 'Derived' | 'Inherited' | 'Unavailable'; readonly declaration: SourceReference | null; readonly source: SourceReference | null; readonly editable: boolean; readonly readOnlyReason: string | null }
export interface ConstructProjection { readonly version: 'firmament-field-projection/1'; readonly constructId: string; readonly semanticId: string; readonly featureApplicationIdentity?: string | null; readonly sourceRevision: string; readonly buildRevision: number; readonly source: SourceReference | null; readonly fields: readonly FieldProjection[]; readonly outputs: readonly SemanticOutputSchema[] }
export interface FieldRewrite { readonly source: string; readonly sourceRevision: string; readonly replaced: SourceReference; readonly replacement: string }
export interface SelectorCandidate { readonly selector: string; readonly kind: string; readonly semanticKey: string | null; readonly outputRole: string | null; readonly source: SourceReference; readonly qualification: SourceAddressability; readonly buildRevision: number }
export interface AetherisOptions {
  /** Allow qualified parts to arrive with field, outlines and topology only.
   * Call ensureDisplayMesh() before triangle selection or raster fallback.
   * 'mesh' skips part shader generation. Omit to keep eager part proxies. */
  readonly fieldDisplay?: 'deferred' | 'deferred-texture' | 'mesh';
  /** Experimental straight-extrusion preview. Omit for the original kernel mesh. */
  readonly tessellation?: 'cpu' | 'webgpu' | 'resident';
  readonly worker?: boolean; readonly wasmUrl?: string | URL; readonly diagnostics?: (diagnostics: readonly Diagnostic[]) => void }
export class AetherisError extends Error { readonly code: string; readonly details?: string }
export interface StepAssemblyWorkspace { readonly root: string; readonly documents: Record<string, string>; readonly solidCount: number; readonly warnings: readonly string[] }
export interface CapabilityStudy {
  readings: { value: number; stream: string }[]; size: number; lower: number | null; upper: number | null;
  target: number | null; correctBias: boolean;
  policy: { minimumIndex: number; minimumCount: number; requireLower95: boolean };
  ordered: boolean; independent: boolean; distributionReviewed: boolean; sampling: string;
  measurementReview: string; reviewer: string; resolution: number | null;
}
export interface CapabilityIndices {
  sigma: number; potential: number | null; lower: number | null; upper: number | null; critical: number | null;
  lower95: number | null; belowPpm: number | null; abovePpm: number | null;
}
export interface ProcessChart {
  name: string; start: number; points: number[]; center: number; lcl: number; ucl: number;
  outside: number[]; runs: number[]; trends: number[];
}
export interface CapabilityResult {
  count: number; mean: number; below: number; above: number; cpm: number | null; adjustedAd: number | null;
  lagOne: number | null; within: CapabilityIndices; overall: CapabilityIndices; location: ProcessChart;
  spread: ProcessChart; holds: string[]; decision: string;
}
export interface CrossedStudy {
  parts: string[]; operators: string[]; trials: number; tolerance: number; keepInteraction: boolean;
  readings: { part: string; operator: string; trial: number; value: number }[];
}
export interface GageAnovaRow { source: string; df: number; ss: number; ms: number | null; f: number | null; p: number | null }
export interface CrossedResult {
  full: GageAnovaRow[]; reduced: GageAnovaRow[] | null;
  components: { source: string; rawVariance: number; variance: number; contribution: number | null;
    sd: number; studyVariation: number; percentStudy: number | null; percentTolerance: number }[];
  ndc: number | null; cells: { part: string; operator: string; mean: number; range: number }[];
  meanRange: number; lowerRange: number; upperRange: number; warnings: string[];
}
export interface FeaResult {
  analysis: string; body: string; mode: 'ProductionSolid' | 'LayeredPlate'; material: string;
  size: [number,number,number]; grid: [number,number,number];
  openings: { center: [number,number,number]; radius: number; spine: [number,number] }[];
  supports: string[]; loads: string[]; applied: number[]; reaction: number[]; residualN: number;
  iterations: number; messages: string[];
  /** Largest displacement at a point of the material, in mm. */
  maximumDisplacement: number;
  /** The refinement study of a solid; null for a layered plate. `error` is the estimated relative error of the peak stress. */
  study: { status: 'converged' | 'unresolved' | 'failed'; stopReason: string; error: number | null; cycles: number; unknowns: number } | null;
  /** Largest von Mises stress clear of rigid restraints, and the larger value beside one, if any. Lengths in mm. */
  peak: { mpa: number; at: [number,number,number]; supportsMpa: number | null; clearance: number } | null;
  /** [x,y,z,ux,uy,uz] mm at nodes, measured from the lower corner of the analysis domain. */
  displacement: [number,number,number,number,number,number][];
  /** [x,y,z] mm and von Mises MPa at recovered stress sites. */
  stress: [number,number,number,number][];
}
export interface RingResult {
  analysis: string; body: string; material: string; massGrams: number; support: 'free' | 'held';
  /** Named parts of the source when it holds several, and the one solved. */
  parts: string[]; part: string | null;
  /** Lowest first. `note` is the nearest one, as typed in Firmament: FSharp5. `error` is in cents. */
  tones: { hertz: number; error: number; note: string; cents: number }[];
  requirements: { name: string; text: string; verdict: 'Met' | 'NotMet' | 'Unresolved'; measured: number }[];
  lossFactor: number; lossFactorAssumed: boolean; unknowns: number; messages: string[];
  /** The surface in mm, and how each tone moves each vertex, for unit modal mass. */
  positions: number[]; indices: number[]; shapes: number[][];
  /** Where the source strikes the part, or where a player would. */
  strike: { at: [number, number, number]; along: [number, number, number] };
  /** Seconds that a medium mallet stays on the part. */
  contact: number;
}
export interface QuoteOffer {
  directUsd: number | null; days: number | null; reference?: string;
  makeMinutes?: number; geometry?: boolean; problem?: string;
}
export interface QuoteLot { dueDays: number | null; make: QuoteOffer; buy: QuoteOffer; subcontract: QuoteOffer }
export type QuoteRoute = 'Make' | 'Buy' | 'Subcontract';
export interface QuoteDecision {
  policyVersion: string; winner: { id: QuoteRoute; value: QuoteRoute } | null; runnerUp: QuoteRoute | null; tieBroken: boolean;
  candidates: {
    id: QuoteRoute; admissible: boolean; totalScore: number | null;
    rules: { id: string; result: { passed: boolean; code: string; measured: number; limit: number; evidence: string } }[];
    scores: { id: string; weight: number; result: { utility: number; rawValue: number; unit: string; evidence: string } }[];
  }[];
}
/** One difference between two revisions: a line taken out and a line put in. Face ids name ranges of that side's mesh. */
export interface RevisionChange {
  readonly id: string;
  readonly subject: 'Size' | 'Hole' | 'Slot' | 'Boss' | 'Flat' | 'Round' | 'Surface' | 'Datum' | 'Dimension' | 'Tolerance' | 'Note';
  readonly kind: 'Added' | 'Removed' | 'Changed';
  readonly feature: string; readonly summary: string; readonly before: string | null; readonly after: string | null;
  readonly facesBefore: readonly string[]; readonly facesAfter: readonly string[]; readonly at: readonly number[] | null;
}
export interface RevisionComparison {
  readonly before: string; readonly after: string; readonly same: boolean; readonly changes: readonly RevisionChange[];
  readonly unchangedFaces: number; /** Same surface, edges moved by a neighbour's change. */ readonly retrimmedFaces: number;
  readonly unchangedRequirements: number; readonly shift: readonly number[] | null; readonly tolerance: number; readonly notes: readonly string[];
  /** The same report as `aetheris diff` prints. */ readonly patch: string;
  readonly mesh: { readonly before: DisplayMeshDefinition; readonly after: DisplayMeshDefinition };
}
export class Aetheris {
  /** Compares two STEP files of one part by holes, faces, datums and tolerances. */
  compareParts(before: { name: string; step: string }, after: { name: string; step: string }): Promise<RevisionComparison>;
  /** A dimensioned plan view in a text DXF as a parametric part. `source` is null when the drawing cannot be read as one part; `problems` says why. */
  readDxf(text: string, name: string, thickness: number, options?: {
    layer?: string; /** For a drawing that does not state its unit. */ millimetresPerUnit?: number;
    /** ISO 2768-1 class for sizes without their own tolerance. */ generalTolerance?: 'f' | 'm' | 'c' | 'v'; /** Datum letter of the back face. */ backDatum?: string
  }): Promise<{ source: string | null; layers: string[]; /** Null when the drawing does not state it. */ millimetresPerUnit: number | null; problems: string[];
    findings: { kind: 'LeftOut' | 'NotDimensioned' | 'Refused'; message: string }[] }>;
  draftFea(source: string): Promise<{ source: string; generated: boolean }>;
  solveFea(source: string): Promise<FeaResult>;
  /** The natural tones of the part in an Analysis Vibration. */
  ring(source: string, options?: { /** One of several named parts; the first by default. */ part?: string }): Promise<RingResult>;
  capabilityStudy(capability: CapabilityStudy): Promise<CapabilityResult>;
  crossedGage(study: CrossedStudy): Promise<CrossedResult>;
  /** Review draft only. Bind part.firmament and shop.firmament and verify with buildCnc. */
  contourReview(source: string, shopSource: string, shopProfile: string, contour: {
    mount: string; stock: 'billet' | 'preform'; stopDiameter?: number;
    original?: string; previous?: Readonly<Record<string,string>>;
  }): Promise<Record<string,string>>;
  judgeQuotes(shopSource: string, shopProfile: string, quoteLots: readonly QuoteLot[]): Promise<QuoteDecision[]>;
  proposeCnc(source: string, projectDocuments?: Readonly<Record<string,string>>, options?: { useVise?: boolean; flip?: boolean; shopSource?: string; shopProfile?: string }): Promise<{
    recoveredPlate?: { path: string; hash: string; hashKind: 'textSha256' | 'sha256'; faceCount: number;
      sections: { feature: string; kind: string; from: number; to: number; capFace: number; wallFaces: number[]; stepEntities: number[]; radius?: number|null }[];
      cuts: { feature: string; wallFaces: number[]; stepEntities: number[] }[] } | null;
    source: string; model: string; exits: number; tools: string[];
    blank: { width: number; depth: number; bottom: number; top: number };
  }>;
  inspectionFixture(source: string, projectDocuments?: Readonly<Record<string,string>>, options?: {
    fixtureSource?: string; allowAccessTrial?: boolean;
    probe?: {ballDiameter:number;stemDiameter:number;reach:number;topOnly:boolean}
  }): Promise<{ fixtureSource:string; step:string|null; reviewHtml:string; report:{
    geometryOnly:boolean; located:boolean; allReachable:boolean; needsReview:boolean; rankByDatum:number[]; problems:string[];
    checks:{item:{name:string};reachable:boolean;blockers:string[];review:string|null}[]; assumptions:string
  } }>;
  buildCnc(projectRoot: string, projectDocuments: Readonly<Record<string,string>>, options?: { post?: 'linuxcnc'; stockPreview?: boolean }): Promise<{
    /** Optional display data. Base64 little-endian runs of u32 count, f32 STEP height and f32 decoded stock height. */
    surface?: { width: number; height: number; runs: string } | null;
    jaws?: Record<string,string>;
    jobJson: string; reviewHtml: string; program: string | null; programs?: Record<string,string> | null; receipt: string | null;
    inputs: Record<string,string>; issues: string[];
  }>;
  static create(options?: AetherisOptions): Promise<Aetheris>;
  readonly runtimeInfo: RuntimeInfo;
  readonly workerTiming: WorkerTiming | null;
  readonly language: {
    presetReplay(source: string, candidate: string, options?: { sourceName?: string; camScope?: string; shopSource?: string }): Promise<PresetReplayResult>;
    patterns(source: string, options: LanguageOptions): Promise<PatternProjection>; sketch(source: string, node: string | null, options: LanguageOptions): Promise<SketchProjection>; sketchEdit(source: string, edit: SketchEditRequest, options: LanguageOptions): Promise<LanguageEdit>; complete(source: string, offset: number, options: LanguageOptions): Promise<LanguageCompletion>; analyze(source: string, options: LanguageOptions): Promise<LanguageAnalysis>; outline(source: string, options: LanguageOptions): Promise<LanguageOutline>; edit(source: string, operations: readonly LanguageEditOperation[], options: LanguageOptions): Promise<LanguageEdit>; palette(): Promise<LanguagePalette>; hover(source: string, offset: number, options: LanguageOptions): Promise<LanguageHover | null>; definition(source: string, offset: number, options: LanguageOptions): Promise<SourceReference | null>; format(source: string, options: LanguageOptions): Promise<LanguageFormat>; schema(): Promise<SemanticSchema> };
  info(): Promise<RuntimeInfo>;
  capabilities(): Promise<RuntimeCapabilities>;
  /** Read-only topology index. Returns null for a single part. Release with closeStepInspection or terminate the worker. */
  inspectStep(source: string | Blob): Promise<StepInspection | null>;
  stepInspectionPacket(sessionId: string, part: string): Promise<StepInspectionPacket>;
  inspectStepPacket(packet: StepInspectionPacket, borrow?: () => {
    peers: Aetheris[];
    release(result: { bytes: number; error?: string }): void;
  } | undefined): Promise<DisplayMeshDefinition>;
  inspectStepPart(sessionId: string, part: string): Promise<DisplayMeshDefinition>;
  closeStepInspection(sessionId: string): Promise<boolean>;
  prepareStepAssembly(source: string | Blob, sourceName: string): Promise<StepAssemblyWorkspace | null>;
  compile(source: string, options?: CompileOptions): Promise<{ model: ModelSession | null; diagnostics: readonly Diagnostic[] }>;
  dispose(): Promise<void>;
  terminate(): void;
}
export interface MotionGearing {
  readonly driver: string;
  readonly followers: readonly { readonly joint: string; readonly numerator: number; readonly denominator: number; readonly relativeTo: string }[];
}
export interface MotionClip { readonly gearing?: MotionGearing | null; readonly name: string; readonly durationSeconds: number; readonly repeat: 'Once' | 'Loop'; readonly tracks: readonly { readonly name: string; readonly mateStableId: string; readonly jointName: string; readonly valueDimension: 'Angle' | 'Length' }[] }
export interface MotionPose { readonly revision: number; readonly motion: string; readonly timeSeconds: number; readonly state: Readonly<Record<string, number>>; readonly transforms: readonly { readonly id: string; readonly matrix: readonly number[] | Float64Array }[] }
export class ModelSession {
  readonly displayMeshDeferred: boolean;
  ensureDisplayMesh(): Promise<void>;
  readonly measurementAvailable?: boolean;
  readonly exportFormats: readonly ExportFormatOption[];
  /** One format returns its file; multiple formats return one ZIP. Rejected exports produce no files. */
  exportArtifacts(formats: readonly ExportFormat[], options?: OperationOptions & { readonly pmiOffsets?: PmiOffsets }): Promise<readonly ExportFile[]>;
  readonly motions: readonly MotionClip[];
  sampleMotion(motion: string, timeSeconds: number, options?: OperationOptions & { readonly preserveEndpoint?: boolean }): Promise<MotionPose>;
  measure(request: MeasurementRequest, options?: OperationOptions): Promise<MeasurementResult>;
  /** Which picked-edge finishes this build takes: each offered edge admitted or refused by a trial build of that finish. */
  edgeFinishAdmission(finishKind: EdgeFinishKind, options?: OperationOptions): Promise<EdgeFinishAdmission>;
  /** The sizes the finish on one admitted edge builds at. */
  edgeFinishRange(finishKind: EdgeFinishKind, edgeTopologyId: string, options?: OperationOptions): Promise<EdgeFinishRange>;
  /** Whether a finish on a named Selection's edges (`leftBore.Entry`) in one body builds: a trial build of the finish. */
  selectionFinishAdmission(finishKind: EdgeFinishKind, body: string, target: string, options?: OperationOptions): Promise<SelectionFinishAdmission>;
  /** The sizes an admitted Selection finish builds at. */
  selectionFinishRange(finishKind: EdgeFinishKind, body: string, target: string, options?: OperationOptions): Promise<SelectionFinishRange>;
  readonly id: string; readonly name: string; readonly revision: number; readonly source: string; readonly sourceName: string;
  readonly tree: ModelTree; readonly properties: readonly EditableProperty[]; readonly mesh: DisplayMesh; readonly diagnostics: readonly Diagnostic[]; readonly changes: ChangeSet;
  readonly timings?: {
    /** Exact assembly materializations. Display mesh reuse is tracked separately in profile.counts. */
    readonly reuse?: {
      readonly definitions: readonly { readonly definitionIdentity: string; readonly reused: boolean; readonly reason: string }[];
      readonly reusedDefinitions: number;
      readonly rebuiltDefinitions: number;
    } | null;
    readonly prism?: { backend: 'cpu' | 'webgpu' | 'resident-plan'; definitions: number; columns: number; totalMilliseconds: number;
      setupMilliseconds?: number; gpuMilliseconds?: number; dispatchAndReadbackMilliseconds?: number;
      cpuMilliseconds?: number; fallback?: string };
    readonly compileMilliseconds: number; readonly meshMilliseconds?: number; readonly totalBeforeSnapshotMilliseconds?: number; readonly profile?: { readonly phases: readonly { readonly name: string; readonly inclusiveMilliseconds: number; readonly exclusiveMilliseconds: number; readonly allocatedBytes: number }[]; readonly counts: Readonly<Record<string, number>>; readonly gc0: number; readonly gc1: number; readonly gc2: number } };
  readonly workerTiming: WorkerTiming | null;
  entity(id: string): ModelTreeNode | undefined;
  property(id: string): EditableProperty | undefined;
  setProperty(propertyId: string, value: UnitValue, options?: OperationOptions): Promise<RebuildResult>;
  setSource(source: string, options?: CompileOptions): Promise<RebuildResult>;
  describeConstruct(semanticId: string, options?: OperationOptions): Promise<ConstructProjection>;
  rewriteField(source: string, projection: ConstructProjection, fieldId: string, value: ProjectedValue, options?: OperationOptions): Promise<FieldRewrite>;
  rebuild(options?: OperationOptions): Promise<RebuildResult>;
  resolveSelection(definitionId: string, triangleIndex: number, occurrenceId?: string): Omit<SelectionDescription, 'sourceAddressable'> | null;
  describeSelection(definitionId: string, triangleIndex: number, occurrenceId?: string): SelectionDescription | null;
  describeEdgeSelection(definitionId: string, edgeId: string, occurrenceId?: string): SelectionDescription | null;
  selectionForSemanticId(semanticTopologyId: string): readonly ({ definitionId: string } & MeshRange)[];
  selectionForSourceSymbol(symbol: string): readonly ({ definitionId: string } & MeshRange)[];
  selectionForEntity(entityId: string): { occurrenceIds: readonly string[]; ranges: readonly ({ definitionId: string } & MeshRange)[] };
  geometrySourceMap(): readonly { definitionId: string; topologyId: string; topologyKind: string; semanticKey: string | null; outputRole: string | null; originFeature: string | null; source: SourceReference | null; selector: string | null; qualification: SourceAddressability; buildRevision: number }[];
  selectorCandidates(kind?: 'Face' | 'Edge'): readonly SelectorCandidate[];
  exportSTEP(options?: OperationOptions): Promise<Uint8Array>;
  exportSTEPBlob(options?: OperationOptions): Promise<Blob>;
  dispose(): Promise<void>;
}
export type ExportFormat = 'step' | 'glb' | 'usda' | 'stl' | 'obj' | '3mf' | 'pdf' | 'svg' | 'pptx' | 'dxf';
export interface ExportFormatOption { readonly format: ExportFormat; readonly label: string; readonly description: string; readonly available: boolean; readonly reason?: string | null }
export interface DrawingCoverage {
  readonly family: string;
  readonly nominalGeometryComplete: boolean;
  readonly dimensionalTolerancesComplete: boolean;
  readonly materialSpecified: boolean;
  readonly processCapabilityVerified: boolean;
  readonly sheetCount: number;
  readonly scheduledHoles: number;
  readonly missingRequirements: readonly string[];
}
export interface ExportFile {
  readonly fileName: string;
  readonly mediaType: string;
  readonly bytes: Uint8Array;
  readonly drawingCoverage?: DrawingCoverage;
}

export type EdgeFinishKind = 'fillet' | 'chamfer';
/** One finish address the build offers, shared by its edges; refused ones carry the compiler's code and a reason. */
export interface EdgeFinishCandidate {
  /** Display topology ids, as `DisplayEdgePolyline.edgeId` (`edge:12`). */
  edgeIds: string[]; body: string; face: string; target: string; label: string;
  admitted: boolean; probeMm: number | null; code: string | null; reason: string | null;
}
export interface EdgeFinishAdmission { revision: number; kind: 'Fillet' | 'Chamfer'; edges: EdgeFinishCandidate[] }
export interface SelectionFinishAdmission {
  revision: number; kind: 'Fillet' | 'Chamfer'; body: string; target: string;
  admitted: boolean; probeMm: number | null; code: string | null; reason: string | null;
}
export interface SelectionFinishRange {
  revision: number; kind: 'Fillet' | 'Chamfer'; body: string; target: string;
  minimumMm: number | null; maximumMm: number | null; maximumIsSearchLimit: boolean;
}
export interface EdgeFinishRange {
  revision: number; kind: 'Fillet' | 'Chamfer'; edgeId: string;
  minimumMm: number | null; maximumMm: number | null; maximumIsSearchLimit: boolean;
}
export type MeasurementMode = 'points' | 'planes' | 'axes';
export interface MeasurementPick { occurrenceId: string | null; faceId: number | null; rayOrigin: number[]; rayDirection: number[] }
export interface MeasurementRequest { mode: MeasurementMode; first: MeasurementPick; second?: MeasurementPick; allowApproximate: boolean }
export interface MeasurementReference { occurrenceId: string; faceId: number; surfaceKind: string; point: number[]; quality: string; diameterMm?: number | null }
export interface MeasurementResult {
  mode: MeasurementMode; first: MeasurementReference; second?: MeasurementReference | null;
  distanceMm: number | null; deltaMm: number[] | null; witnessA: number[] | null; witnessB: number[] | null;
  angleDegrees: number | null; quality: string; explanation: string;
}

export interface DraftElement { id: string; name: string; kind: string; parent: string | null; span: { start: number; length: number }; fields: readonly { name: string; value: string; number: number | null; unit: string | null; editable: boolean }[] }
export interface DraftTrace { reference: string; from?: string; to?: string; alias?: string; reverse?: boolean; connect?: boolean; wholeLoop?: boolean }
export interface DraftOperation { action: 'layout' | 'point' | 'line' | 'circle' | 'path' | 'step' | 'trace' | 'extrude' | 'movePoint' | 'dimension' | 'rectangle' | 'shape' | 'parameter' | 'axis' | 'arc'; width?: number; height?: number; reference?: string; insetX?: number; insetY?: number; sharedInset?: boolean; targetProfile?: string; field?: string; value?: number; parent?: string; name?: string; kind?: string; plane?: string; x?: number; y?: number; length?: number; radius?: number; turn?: number; from?: string; to?: string; trace?: readonly DraftTrace[]; /** Axis2 direction; any non-zero vector, written unitless as drawn. */ directionX?: number; directionY?: number }
export interface DraftSpan { id: string; owner: string; reference: string; from: string; to: string; curve: SketchCurve }
/** An Axis2 reference direction in a layout. Unbounded and never traced. */
export interface DraftAxis { id: string; name: string; owner: string; origin: readonly [number, number]; direction: readonly [number, number] }
export interface DraftConstruction { shapes?: readonly SketchShape[]; spans?: readonly DraftSpan[]; axes?: readonly DraftAxis[]; frames: readonly { owner: string; frame: NonNullable<SketchProjection['frame']> }[]; elements: readonly DraftElement[]; points: readonly { name: string; x: number; y: number }[]; guides: readonly SketchCurve[]; diagnostics: readonly SketchProjection['diagnostics'][number][]; validationLevel: 'ConstructionResolvedNotTraced' | 'Unresolved' }
