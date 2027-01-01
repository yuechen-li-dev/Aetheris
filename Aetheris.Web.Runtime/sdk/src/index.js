import { attachResidentPrism } from './prism.js';
import { createRuntime } from './runtime.js';

const defaultRuntimeBase = typeof __AETHERIS_RUNTIME_BASE__ !== 'undefined'
  ? new URL(__AETHERIS_RUNTIME_BASE__, globalThis.location?.href)
  : new URL('./runtime/', import.meta.url);
const workerRuntimeBase = typeof __AETHERIS_WORKER_RUNTIME_BASE__ !== 'undefined'
  ? new URL(__AETHERIS_WORKER_RUNTIME_BASE__, globalThis.location?.href)
  : defaultRuntimeBase;

export class AetherisError extends Error {
  constructor(code, message, details) { super(message); this.name = 'AetherisError'; this.code = code; this.details = details; }
}

class DirectTransport {
  constructor(runtimeBase) { this.runtimeBase = runtimeBase; this.queue = Promise.resolve(); }
  async request(request) {
    this.invoke ??= await createRuntime(this.runtimeBase);
    const operation = this.queue.then(() => this.invoke(request));
    this.queue = operation.catch(() => undefined);
    return operation;
  }
  dispose() { return this.request({ operation: 'disposeRuntime' }); }
}

class WorkerTransport {
  constructor(runtimeBase) {
    this.runtimeBase = runtimeBase;
    this.worker = new Worker(new URL('./worker.js', import.meta.url), { type: 'module', name: 'Aetheris CAD' });
    this.pending = new Map(); this.nextId = 0;
    this.worker.onmessage = ({ data }) => {
      const pending = this.pending.get(data.id); if (!pending) return;
      this.pending.delete(data.id);
      if (data.version !== 1) { pending.reject(new AetherisError('worker-protocol', `Unsupported Aetheris worker protocol ${data.version}.`)); return; }
      if (data.sourceRevision !== pending.sourceRevision) { pending.reject(new AetherisError('worker-revision', 'The Aetheris worker returned a mismatched source revision.')); return; }
      this.lastTiming = { operation: pending.operation, executionMilliseconds: data.executionMilliseconds ?? 0,
        transportMilliseconds: Math.max(0, performance.now() - pending.started - (data.executionMilliseconds ?? 0)),
        initialization: data.initialization ?? null, payloadBytes: data.payloadBytes ?? 0 };
      data.error ? pending.reject(new AetherisError(data.error.code, data.error.message, data.error.details)) : pending.resolve(data.result);
    };
    this.worker.onerror = event => {
      const error = new AetherisError('worker-error', event.message || 'The Aetheris worker failed to start.');
      this.failure = error;
      for (const pending of this.pending.values()) pending.reject(error);
      this.pending.clear();
    };
    this.worker.onmessageerror = () => {
      const error = new AetherisError('worker-message-error', 'The Aetheris worker returned an unreadable result.');
      this.failure = error;
      for (const pending of this.pending.values()) pending.reject(error);
      this.pending.clear();
    };
  }
  request(request) {
    if (this.failure) return Promise.reject(this.failure);
    return new Promise((resolve, reject) => {
      const id = ++this.nextId; const sourceRevision = request.sourceRevision ?? null;
      this.pending.set(id, { resolve, reject, operation: request.operation, sourceRevision, started: performance.now() });
      try {
        const transfer = request.operation === 'stepFaceExchange' && request.bytes ? [request.bytes.buffer] : [];
        this.worker.postMessage({ version: 1, id, sourceRevision, request, runtimeBase: this.runtimeBase?.href }, transfer);
      }
      catch (error) { this.pending.delete(id); reject(error); }
    });
  }
  async dispose() { try { if (!this.failure) await this.request({ operation: 'disposeRuntime' }); } finally { this.terminate(); } }
  terminate() {
    this.worker.terminate();
    this.failure = new AetherisError('worker-terminated', 'The Aetheris worker was restarted.');
    for (const pending of this.pending.values()) pending.reject(this.failure);
    this.pending.clear();
  }
}

export class Aetheris {
  static async create(options = {}) {
    const runtimeBase = options.wasmUrl ? new URL(options.wasmUrl, globalThis.location?.href)
      : options.worker === true ? workerRuntimeBase : defaultRuntimeBase;
    const transport = options.worker === true ? new WorkerTransport(runtimeBase) : new DirectTransport(runtimeBase);
    const cad = new Aetheris(transport, options.diagnostics);
    cad.tessellation = options.tessellation;
    cad.fieldDisplay = options.fieldDisplay;
    try { cad.runtimeInfo = await cad.info(); }
    catch (error) { transport.terminate?.(); throw error; }
    return cad;
  }
  constructor(transport, diagnostics) {
    this.transport = transport; this.diagnostics = diagnostics;
    this.language = {
      schema: () => this.transport.request({ operation: 'languageSchema' }),
      complete: (source, offset, options = {}) => this.transport.request({ operation: 'languageComplete', source, offset,
        sourceName: options.sourceName, sourceRevision: options.sourceRevision }),
      analyze: (source, options = {}) => this.transport.request({ operation: 'languageAnalyze', source,
        sourceName: options.sourceName, sourceRevision: options.sourceRevision, projectDocuments: options.projectDocuments, projectRoot: options.projectRoot }),
      outline: (source, options = {}) => this.transport.request({ operation: 'languageOutline', source,
        sourceName: options.sourceName, sourceRevision: options.sourceRevision, projectDocuments: options.projectDocuments, projectRoot: options.projectRoot }),
      palette: () => this.transport.request({ operation: 'languagePalette' }),
      patterns: (source, options = {}) => this.transport.request({ operation: 'languagePatterns', source,
        sourceName: options.sourceName, sourceRevision: options.sourceRevision, projectDocuments: options.projectDocuments, projectRoot: options.projectRoot }),
      sketch: (source, node, options = {}) => this.transport.request({ operation: 'languageSketch', source, node,
        sourceName: options.sourceName, sourceRevision: options.sourceRevision }),
      sketchEdit: (source, sketchEdit, options = {}) => this.transport.request({ operation: 'languageSketchEdit', source, sketchEdit,
        sourceName: options.sourceName, sourceRevision: options.sourceRevision }),
      presetReplay: (source, candidate, options = {}) => this.transport.request({ operation: 'presetReplay', source, candidate,
        sourceName: options.sourceName, camScope: options.camScope, shopSource: options.shopSource }),
      edit: (source, operations, options = {}) => this.transport.request({ operation: 'languageEdit', source, operations,
        sourceName: options.sourceName, sourceRevision: options.sourceRevision }),
      hover: (source, offset, options = {}) => this.transport.request({ operation: 'languageHover', source, offset,
        sourceName: options.sourceName, sourceRevision: options.sourceRevision }),
      definition: (source, offset, options = {}) => this.transport.request({ operation: 'languageDefinition', source, offset,
        sourceName: options.sourceName, sourceRevision: options.sourceRevision, projectDocuments: options.projectDocuments, projectRoot: options.projectRoot }),
      format: (source, options = {}) => this.transport.request({ operation: 'languageFormat', source,
        sourceName: options.sourceName, sourceRevision: options.sourceRevision })
    };
  }
  async info() {
    const info = await this.transport.request({ operation: 'info' });
    return this.transport instanceof WorkerTransport ? { ...info, capabilities: { ...info.capabilities, worker: true } } : info;
  }
  async capabilities() { return (await this.info()).capabilities; }
  async capabilityStudy(capability) {
    const result = await this.transport.request({ operation: 'capabilityStudy', capability });
    // The binary bridge returns typed arrays above its size threshold. Preserve the
    // public array contract for chart mapping and JSON snapshots at all run sizes.
    for (const chart of [result.location, result.spread]) {
      for (const field of ['points', 'outside', 'runs', 'trends']) {
        if (ArrayBuffer.isView(chart[field])) chart[field] = Array.from(chart[field]);
      }
    }
    return result;
  }
  crossedGage(study) {
    return this.transport.request({ operation: 'crossedGage', study });
  }
  readDxf(text, name, thickness, options = {}) {
    return this.transport.request({ operation: 'readDxf', dxf: { text, name, thickness, layer: options.layer, millimetresPerUnit: options.millimetresPerUnit, generalTolerance: options.generalTolerance, backDatum: options.backDatum } });
  }

  draftFea(source) {
    return this.transport.request({ operation: 'draftFea', source });
  }
  solveFea(source) {
    return this.transport.request({ operation: 'solveFea', source });
  }
  ring(source, options = {}) {
    return this.transport.request({ operation: 'ring', source, part: options.part });
  }
  contourReview(source, shopSource, shopProfile, contour) {
    return this.transport.request({ operation: 'contourReview', source, shopSource, shopProfile, contour });
  }
  judgeQuotes(shopSource, shopProfile, quoteLots) {
    return this.transport.request({ operation: 'judgeQuotes', shopSource, shopProfile, quoteLots });
  }
  proposeCnc(source, projectDocuments, options = {}) {
    return this.transport.request({ operation: 'proposeCnc', source, projectDocuments, useVise: options.useVise, flip: options.flip, shopSource: options.shopSource, shopProfile: options.shopProfile });
  }
  inspectionFixture(source, projectDocuments, options = {}) {
    return this.transport.request({ operation: 'inspectionFixture', source, projectDocuments, fixtureSource: options.fixtureSource, probe: options.probe, allowAccessTrial: options.allowAccessTrial });
  }
  buildCnc(projectRoot, projectDocuments, options = {}) {
    return this.transport.request({ operation: 'buildCnc', projectRoot, projectDocuments, target: options.post, stockPreview: options.stockPreview });
  }
  async compareParts(before, after) {
    const { mesh, ...report } = await this.transport.request({ operation: 'compareParts', revisions: [before, after] });
    return { ...report, mesh: { before: mesh.definitions[0], after: mesh.definitions[1] } };
  }
  async inspectStep(source) {
    if (typeof source !== 'string' && this.transport instanceof WorkerTransport)
      return this.transport.request({ operation: 'inspectStep', sourceFile: source });
    return this.transport.request({ operation: 'inspectStep', source: typeof source === 'string' ? source : await source.text() });
  }
  stepInspectionPacket(sessionId, part) {
    return this.transport.request({ operation: 'stepInspectionPacket', sessionId, part });
  }
  async inspectStepPacket(packet, borrow) {
    if (!borrow) {
      const { mesh } = await this.transport.request({ operation: 'inspectStepPart', packet, part: packet.id });
      return mesh.definitions[0];
    }
    // Only reserve idle peers after import. Never hold multiple workers
    // waiting on the same packet, and never borrow the interactive reserve.
    const { token } = await this.transport.request({ operation: 'openStepFaces', packet, part: packet.id });
    const exchange = (cad, action, index, bytes) =>
      cad.transport.request({ operation: 'stepFaceExchange', action, token, index, bytes });
    let lease, completed = false, bytes = 0, error;
    try {
      lease = borrow();
      if (lease?.peers.length) {
        const peers = lease.peers;
        const snapshot = await exchange(this, 'split', peers.length + 1);
        bytes = snapshot.byteLength * peers.length;
        // WorkerTransport transfers ownership. Only the last peer can consume
        // the original buffer. Queue accepts behind our own local patch work.
        const jobs = peers.map((peer, i) =>
          exchange(peer, 'peer', i + 1, i + 1 === peers.length ? snapshot : snapshot.slice())
            .then(result => {
              bytes += result.byteLength;
              return exchange(this, 'accept', i + 1, result);
            }));
        jobs.push(exchange(this, 'local', 0));
        const outcomes = await Promise.allSettled(jobs);
        const failed = outcomes.find(o => o.status === 'rejected');
        if (failed) throw failed.reason;
        completed = true;
      }
    } catch (cause) {
      error = String(cause);
    } finally {
      lease?.release({ bytes, error });
    }
    // A peer refusal discards the entire batch and retries on the retained
    // original body. No partial peer mesh becomes a display document.
    const { mesh } = await this.transport.request({
      operation: completed ? 'finishStepFaces' : 'serialStepFaces', sessionId: token
    });
    return mesh.definitions[0];
  }
  async inspectStepPart(sessionId, part) {
    const { mesh } = await this.transport.request({ operation: 'inspectStepPart', sessionId, part });
    return mesh.definitions[0];
  }
  closeStepInspection(sessionId) {
    return this.transport.request({ operation: 'closeStepInspection', sessionId });
  }
  async prepareStepAssembly(source, sourceName) {
    if (typeof source !== 'string' && this.transport instanceof WorkerTransport)
      return this.transport.request({ operation: 'prepareStepAssembly', sourceFile: source, sourceName });
    return this.transport.request({ operation: 'prepareStepAssembly', source: typeof source === 'string' ? source : await source.text(), sourceName });
  }
  async compile(source, options = {}) {
    throwIfAborted(options.signal);
    const result = await this.transport.request({ operation: 'compile', fieldDisplay: this.fieldDisplay, tessellation: this.tessellation, source, sourceName: options.sourceName, sourceRevision: options.sourceRevision, performance: options.performance, projectDocuments: options.projectDocuments });
    this.diagnostics?.(result.diagnostics);
    return { model: result.success ? new ModelSession(this.transport, result.model) : null, diagnostics: result.diagnostics };
  }
  dispose() { return this.transport.dispose(); }
  terminate() { this.transport.terminate?.(); }
  get workerTiming() { return this.transport.lastTiming ?? null; }
}

/** BUILD-PERF-M3: a rebuild references definitions this session already holds instead of
 * resending them; substitute them by id. */
function resolveRetained(snapshot, previous) {
  const definitions = snapshot?.mesh?.definitions;
  if (!definitions?.some(definition => definition.retained)) return;
  const held = new Map((previous?.definitions ?? []).map(definition => [definition.id, definition]));
  snapshot.mesh.definitions = definitions.map(definition => {
    if (!definition.retained) return definition;
    const kept = held.get(definition.id);
    if (!kept) throw new AetherisError('retained-definition-missing', `Display definition '${definition.id}' was retained but is not held by this session.`);
    return kept;
  });
}

export class ModelSession {
  constructor(transport, snapshot) { this.transport = transport; this.apply(snapshot); this.queue = Promise.resolve(); }
  get workerTiming() { return this.transport.lastTiming ?? null; }
  apply(snapshot) {
    for (const d of snapshot.mesh.definitions) attachResidentPrism(d);
    resolveRetained(snapshot, this.mesh);
    Object.assign(this, snapshot);
    this._rangesBySemantic = new Map();
    this._rangesBySource = new Map();
    this._rangesByEntity = new Map();
    this._rangesByDefinition = new Map();
    this._geometrySourceMap = [];
    const add = (index, key, value) => { if (key != null) { const items = index.get(key) ?? []; items.push(value); index.set(key, items); } };
    for (const definition of this.mesh.definitions) {
      for (const range of definition.ranges ?? []) {
        const item = { definitionId: definition.id, ...range };
        add(this._rangesBySemantic, range.semanticTopologyId, item);
        add(this._rangesBySource, range.originFeature, item);
        add(this._rangesByEntity, range.semanticEntityId, item);
        add(this._rangesByDefinition, definition.id, item);
        this._geometrySourceMap.push({ definitionId: definition.id, topologyId: range.faceId, topologyKind: 'Face', semanticKey: range.semanticTopologyId ?? null,
          outputRole: range.outputRole ?? null, originFeature: range.originFeature ?? null, source: range.source ?? null,
          selector: range.selector ?? null, qualification: range.sourceAddressability ?? 'RuntimeOnly', buildRevision: range.buildRevision ?? this.revision });
      }
      for (const edge of definition.edges ?? []) this._geometrySourceMap.push({ definitionId: definition.id, topologyId: edge.edgeId, topologyKind: 'Edge',
        semanticKey: edge.semanticTopologyId ?? null, outputRole: edge.outputRole ?? null, originFeature: edge.originFeature ?? null,
        source: edge.source ?? null, selector: edge.selector ?? null, qualification: edge.sourceAddressability ?? 'RuntimeOnly', buildRevision: edge.buildRevision ?? this.revision });
    }
  }
  get displayMeshDeferred() { return this.mesh.definitions.some(d => d.deferredMesh); }
  // A queued request belongs only to the displayed build. Multiple callers share
  // the result and a rebuild can never install the previous revision's triangles.
  ensureDisplayMesh() {
    const revision = this.revision;
    if (!this.displayMeshDeferred) return Promise.resolve();
    if (this.pendingProxy?.revision === revision) return this.pendingProxy.promise;
    const promise = this.serial(async () => {
      if (this.revision !== revision) throw new AetherisError('display-stale-revision', 'The displayed revision changed.');
      const result = await this.transport.request({ operation: 'displayProxy', sessionId: this.id, buildRevision: revision });
      if (this.revision !== revision) throw new AetherisError('display-stale-revision', 'The displayed revision changed.');
      this.apply(result);
    }).finally(() => { if (this.pendingProxy?.promise === promise) this.pendingProxy = null; });
    this.pendingProxy = { revision, promise };
    return promise;
  }
  entity(id) { return this.tree.nodes.find(node => node.id === id); }
  property(id) { return this.properties.find(property => property.id === id); }
  async setProperty(propertyId, value, options = {}) {
    return this.serial(async () => { throwIfAborted(options.signal); await this.transport.request({ operation: 'setProperty', sessionId: this.id, propertyId, value }); return this.rebuild(options); });
  }
  async setSource(source, options = {}) {
    return this.serial(async () => { throwIfAborted(options.signal); await this.transport.request({ operation: 'setSource', sessionId: this.id, source, sourceName: options.sourceName, sourceRevision: options.sourceRevision, projectDocuments: options.projectDocuments }); return this.rebuild(options); });
  }
  async sampleMotion(motion, timeSeconds, options = {}) {
    return this.serial(async () => {
      throwIfAborted(options.signal);
      const pose = await this.transport.request({ operation: 'sampleMotion', sessionId: this.id, motion, timeSeconds, preserveEndpoint: options.preserveEndpoint === true });
      if (pose.revision !== this.revision) throw new AetherisError('motion-revision-mismatch', 'The sampled Motion belongs to a different build revision.');
      return pose;
    });
  }
  async measure(measurement, options = {}) {
    return this.serial(async () => {
      throwIfAborted(options.signal);
      const reply = await this.transport.request({ operation: 'measure', sessionId: this.id, buildRevision: this.revision, measurement });
      throwIfAborted(options.signal);
      if (reply.revision !== this.revision) throw new AetherisError('measurement-stale-revision', 'The measurement belongs to a different build revision.');
      return reply.measurement;
    });
  }
  /** Which picked-edge finishes this build takes: each offered edge admitted or refused by a trial build. */
  async edgeFinishAdmission(finishKind, options = {}) {
    return this.serial(async () => {
      throwIfAborted(options.signal);
      const reply = await this.transport.request({ operation: 'edgeFinishAdmission', sessionId: this.id, buildRevision: this.revision, finishKind });
      throwIfAborted(options.signal);
      if (reply.revision !== this.revision) throw new AetherisError('edge-finish-stale-revision', 'The edge finish check belongs to a different build revision.');
      return reply;
    });
  }
  /** The sizes the finish on one admitted edge builds at. */
  async edgeFinishRange(finishKind, edgeTopologyId, options = {}) {
    const edgeId = Number(/^edge:(\d+)$/.exec(edgeTopologyId)?.[1]);
    if (!Number.isInteger(edgeId)) throw new AetherisError('edge-finish-request-invalid', `Not an edge topology id: ${edgeTopologyId}`);
    return this.serial(async () => {
      throwIfAborted(options.signal);
      const reply = await this.transport.request({ operation: 'edgeFinishRange', sessionId: this.id, buildRevision: this.revision, finishKind, edgeId });
      throwIfAborted(options.signal);
      if (reply.revision !== this.revision) throw new AetherisError('edge-finish-stale-revision', 'The edge finish range belongs to a different build revision.');
      return reply;
    });
  }
  /** Whether a finish on a named Selection's edges (`leftBore.Entry`) in one body builds, by a trial build. */
  async selectionFinishAdmission(finishKind, body, target, options = {}) {
    return this.serial(async () => {
      throwIfAborted(options.signal);
      const reply = await this.transport.request({ operation: 'selectionFinishAdmission', sessionId: this.id, buildRevision: this.revision, finishKind, body, target });
      throwIfAborted(options.signal);
      if (reply.revision !== this.revision) throw new AetherisError('edge-finish-stale-revision', 'The finish check belongs to a different build revision.');
      return reply;
    });
  }
  /** The sizes an admitted Selection finish builds at. */
  async selectionFinishRange(finishKind, body, target, options = {}) {
    return this.serial(async () => {
      throwIfAborted(options.signal);
      const reply = await this.transport.request({ operation: 'selectionFinishRange', sessionId: this.id, buildRevision: this.revision, finishKind, body, target });
      throwIfAborted(options.signal);
      if (reply.revision !== this.revision) throw new AetherisError('edge-finish-stale-revision', 'The finish range belongs to a different build revision.');
      return reply;
    });
  }
  async describeConstruct(semanticId, options = {}) {
    throwIfAborted(options.signal);
    return this.transport.request({ operation: 'describeConstruct', sessionId: this.id, constructSemanticId: semanticId });
  }
  async rewriteField(source, projection, fieldId, value, options = {}) {
    throwIfAborted(options.signal);
    return this.transport.request({ operation: 'rewriteField', sessionId: this.id, source,
      sourceRevision: projection.sourceRevision, buildRevision: projection.buildRevision,
      constructSemanticId: projection.semanticId, fieldId, fieldValue: value });
  }
  async rebuild(options = {}) {
    throwIfAborted(options.signal);
    const result = await this.transport.request({ operation: 'rebuild', sessionId: this.id, sourceRevision: options.sourceRevision, performance: options.performance });
    if (result.success) this.apply(result.model);
    return result;
  }
  resolveSelection(definitionId, triangleIndex, occurrenceId) {
    const definition = this.mesh.definitions.find(item => item.id === definitionId);
    const occurrence = occurrenceId ? this.mesh.occurrences.find(item => item.id === occurrenceId) : this.mesh.occurrences.find(item => item.definitionId === definitionId);
    const range = definition?.ranges?.find(item => triangleIndex >= item.startTriangle && triangleIndex < item.startTriangle + item.triangleCount);
    return range && occurrence ? { semanticEntityId: range.semanticEntityId ?? occurrence.semanticEntityId, faceId: range.faceId, occurrenceId: occurrence.id, definitionId,
      semanticTopologyId: range.semanticTopologyId ?? null, topologyKind: range.topologyKind ?? 'Face', outputRole: range.outputRole ?? null, originFeature: range.originFeature ?? null,
      selector: range.selector ?? null, sourceAddressability: range.sourceAddressability ?? 'RuntimeOnly',
      surfaceKind: range.surfaceKind ?? null, diameterMm: range.diameterMm ?? null,
      support: (!occurrence.transform || occurrence.transform.every((v, i) => Math.abs(v - (i % 5 === 0 ? 1 : 0)) < 1e-9)) ? range.support ?? null : null,
      selectorReason: range.selectorReason ?? null, source: range.source ?? null, buildRevision: range.buildRevision ?? this.revision } : null;
  }
  describeSelection(definitionId, triangleIndex, occurrenceId) {
    const selection = this.resolveSelection(definitionId, triangleIndex, occurrenceId);
    if (!selection) return null;
    return { ...selection, sourceAddressable: selection.source != null && ['AuthoredStable', 'DerivedStable'].includes(selection.sourceAddressability),
      selectorReason: selection.selectorReason ?? (selection.selector ? null : 'No compiler-owned source selector mapping is available for this display face.') };
  }
  describeEdgeSelection(definitionId, edgeId, occurrenceId) {
    const definition = this.mesh.definitions.find(item => item.id === definitionId);
    const occurrence = occurrenceId ? this.mesh.occurrences.find(item => item.id === occurrenceId) : this.mesh.occurrences.find(item => item.definitionId === definitionId);
    const edge = definition?.edges?.find(item => item.edgeId === edgeId);
    if (!edge || !occurrence) return null;
    return { semanticEntityId: edge.semanticEntityId ?? occurrence.semanticEntityId, faceId: edge.edgeId, occurrenceId: occurrence.id, definitionId,
      semanticTopologyId: edge.semanticTopologyId ?? null, topologyKind: 'Edge', outputRole: edge.outputRole ?? null, originFeature: edge.originFeature ?? null,
      selector: edge.selector ?? null, sourceAddressability: edge.sourceAddressability ?? 'RuntimeOnly',
      edgeFinish: (!occurrence.transform || occurrence.transform.every((v, i) => Math.abs(v - (i % 5 === 0 ? 1 : 0)) < 1e-9)) ? edge.edgeFinish ?? null : null,
      edgeFinishReason: edge.edgeFinishReason ?? null,
      reference: edge.reference ?? null,
      selectorReason: edge.selectorReason ?? (edge.selector ? null : 'This edge has no qualified Firmament source selector.'),
      source: edge.source ?? null, buildRevision: edge.buildRevision ?? this.revision,
      sourceAddressable: edge.source != null && ['AuthoredStable', 'DerivedStable'].includes(edge.sourceAddressability) };
  }
  selectionForSemanticId(semanticTopologyId) {
    return this._rangesBySemantic.get(semanticTopologyId) ?? [];
  }
  selectionForSourceSymbol(symbol) {
    return this._rangesBySource.get(symbol) ?? [];
  }
  selectionForEntity(entityId) {
    const occurrences = this.mesh.occurrences.filter(item => item.semanticEntityId === entityId || item.definitionId === entityId);
    const occurrenceIds = occurrences.map(item => item.id);
    const definitionIds = new Set(occurrences.map(item => item.definitionId).filter(Boolean));
    const ranges = [...(this._rangesByEntity.get(entityId) ?? [])];
    for (const definitionId of definitionIds) for (const range of this._rangesByDefinition.get(definitionId) ?? []) if (!ranges.includes(range)) ranges.push(range);
    return { occurrenceIds, ranges };
  }
  geometrySourceMap() { return this._geometrySourceMap; }
  selectorCandidates(kind = 'Face') {
    const admitted = new Set(['AuthoredStable', 'DerivedStable', 'ImportedStable']);
    const seen = new Set();
    return this._geometrySourceMap.filter(item => {
      if (item.topologyKind !== kind || !item.selector || !item.source || !admitted.has(item.qualification)) return false;
      const key = `${item.selector}\u0000${item.semanticKey ?? ''}`;
      if (seen.has(key)) return false;
      seen.add(key);
      return true;
    }).map(item => ({ selector: item.selector, kind: item.topologyKind, semanticKey: item.semanticKey,
      outputRole: item.outputRole, source: item.source, qualification: item.qualification, buildRevision: item.buildRevision }))
      .sort((a, b) => a.selector < b.selector ? -1 : a.selector > b.selector ? 1 : 0);
  }
  async exportSTEP(options = {}) {
    return (await this.exportArtifacts(['step'], options))[0].bytes;
  }
  async exportArtifacts(formats, options = {}) {
    return this.serial(async () => {
      throwIfAborted(options.signal);
      const result = await this.transport.request({ operation: 'exportArtifacts', sessionId: this.id, buildRevision: this.revision, formats, pmiOffsets: options.pmiOffsets });
      throwIfAborted(options.signal);
      if (result.revision !== this.revision) throw new AetherisError('export-stale-revision', 'The export belongs to a different build revision.');
      return result.files.map(file => {
        const binary = atob(file.base64);
        const bytes = Uint8Array.from(binary, c => c.charCodeAt(0));
        return { fileName: file.fileName, mediaType: file.mediaType, bytes, ...(file.drawingCoverage && { drawingCoverage: file.drawingCoverage }) };
      });
    });
  }
  async exportSTEPBlob(options = {}) { return new Blob([await this.exportSTEP(options)], { type: 'model/step' }); }
  async dispose() { await this.transport.request({ operation: 'disposeSession', sessionId: this.id }); }
  serial(operation) { const result = this.queue.then(operation); this.queue = result.catch(() => undefined); return result; }
}

function throwIfAborted(signal) {
  if (signal?.aborted) throw new DOMException('The Aetheris operation was aborted before execution.', 'AbortError');
}
