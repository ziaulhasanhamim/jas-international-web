import test from 'node:test';
import assert from 'node:assert/strict';
import { saveLocalDraft, getLocalDraft, removeLocalDraft } from '../../JASIntWeb/wwwroot/js/modules/product-editor.js';

function createStorage() {
    const map = new Map();
    return {
        getItem: (key) => (map.has(key) ? map.get(key) : null),
        setItem: (key, value) => { map.set(key, String(value)); },
        removeItem: (key) => { map.delete(key); }
    };
}

test('product-editor saves, restores, and removes unsaved localStorage drafts', () => {
    globalThis.localStorage = createStorage();

    const key = 'jas-admin-draft:product:42';
    const payload = JSON.stringify({ Id: 42, Information: { Name: 'Updated Watch' } });

    saveLocalDraft(key, payload);
    assert.equal(getLocalDraft(key), payload);

    removeLocalDraft(key);
    assert.equal(getLocalDraft(key), null);
});
