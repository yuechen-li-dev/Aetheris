import assert from 'node:assert/strict';
import test from 'node:test';
import { Aetheris } from '../src/index.js';
import { transferables } from '../src/runtime.js';

for (const refuse of [false, true]) {
  test(refuse ? 'a refused peer drains siblings and retries the retained body' :
    'each peer receives a complete transferable snapshot and only the owner finishes', async () => {
    const calls = [];
    let release, source;
    const owner = new Aetheris({
      async request({ operation, action, sessionId, token, index, bytes }) {
        calls.push(action ?? operation);
        if (operation === 'openStepFaces') return { token: 'job' };
        if (operation === 'stepFaceExchange') {
          assert.equal(token, 'job');
          if (action === 'split') {
            assert.equal(index, 3);
            source = Uint8Array.of(3, 4, 5);
            return source;
          }
          if (action === 'accept') assert.equal(bytes[0], index);
          return new Uint8Array();
        }
        assert.equal(sessionId, 'job');
        assert.ok(release);
        return { mesh: { definitions: [{ id: 'part' }] } };
      }
    });
    const peers = [1, 2].map(i => new Aetheris({
      async request({ action, index, bytes }) {
        assert.equal(action, 'peer');
        assert.equal(index, i);
        const copy = structuredClone(bytes, { transfer: transferables(bytes) });
        assert.deepEqual([...copy], [3, 4, 5]);
        if (refuse && i === 1) throw Error('unavailable');
        await new Promise(resolve => setTimeout(resolve, 1));
        return Uint8Array.of(i);
      }
    }));
    const result = await owner.inspectStepPacket({ id: 'part' }, () => ({
      peers, release: report => { release = report; calls.push('release'); }
    }));
    assert.equal(result.id, 'part');
    assert.equal(source.byteLength, 0);
    assert.equal(release.bytes, refuse ? 7 : 8);
    assert.equal(release.error, refuse ? 'Error: unavailable' : undefined);
    assert.deepEqual(calls, ['openStepFaces', 'split', 'local', ...(refuse ? [] : ['accept']),
      'accept', 'release', refuse ? 'serialStepFaces' : 'finishStepFaces']);
  });
}
