import assert from 'node:assert/strict';
import test from 'node:test';
import { ModelSession } from '../src/index.js';

const packet = (revision, deferredMesh) => ({
  id: 'part', revision,
  mesh: { definitions: [{ id: 'plate', deferredMesh, ranges: [
    { startTriangle: 0, triangleCount: deferredMesh ? 0 : 2, faceId: 'cap', selector: 'face(+Z)' }
  ] }], occurrences: [{ id: 'plate:1', definitionId: 'plate' }] }
});

test('concurrent proxy requests share one build and refresh the triangle index', async () => {
  const calls = [];
  const model = new ModelSession({ request: async request => {
    calls.push(request);
    return { mesh: packet(7, false).mesh };
  } }, packet(7, true));
  assert.equal(model.describeSelection('plate', 1), null);
  await Promise.all([model.ensureDisplayMesh(), model.ensureDisplayMesh()]);
  await model.ensureDisplayMesh();
  assert.deepEqual(calls, [{ operation: 'displayProxy', sessionId: 'part', buildRevision: 7 }]);
  assert.equal(model.describeSelection('plate', 1).faceId, 'cap');
  assert.equal(model.revision, 7);
});

test('a superseded response cannot replace newer geometry', async () => {
  const model = new ModelSession({ request: async () => {
    model.apply(packet(8, true));
    return { mesh: packet(7, false).mesh };
  } }, packet(7, true));
  await assert.rejects(model.ensureDisplayMesh(), { code: 'display-stale-revision' });
  assert.equal(model.revision, 8);
  assert.equal(model.displayMeshDeferred, true);
});
