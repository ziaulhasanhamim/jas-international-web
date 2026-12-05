import assert from 'node:assert/strict';
import { beforeEach, afterEach, test } from 'node:test';
import { initPaymentVerificationStream, cleanupOrderTracking } from '../JASIntWeb/wwwroot/js/modules/order-tracking.js';

let source, element, replacements, intervals, calls;
const realSetInterval = globalThis.setInterval;
const realClearInterval = globalThis.clearInterval;

beforeEach(() => {
    cleanupOrderTracking();
    element = { dataset: { orderId: 'order-token' } };
    replacements = []; intervals = new Map(); calls = [];
    globalThis.document = { getElementById: () => element };
    globalThis.window = { location: { replace: url => replacements.push(url) } };
    globalThis.setInterval = callback => { const id = intervals.size + 1; intervals.set(id, callback); return id; };
    globalThis.clearInterval = id => intervals.delete(id);
    globalThis.fetch = async url => { calls.push(url); return { ok: true, json: async () => ({ isPaymentVerified: false }) }; };
    globalThis.EventSource = class {
        constructor(url) { this.url = url; this.closed = false; source = this; }
        close() { this.closed = true; }
    };
});
afterEach(() => {
    cleanupOrderTracking();
    globalThis.setInterval = realSetInterval;
    globalThis.clearInterval = realClearInterval;
});

test('SSE waits for verification, then redirects to receipt exactly once', () => {
    initPaymentVerificationStream();
    assert.equal(source.url, '/api/orders/payment-sse?token=order-token');
    assert.equal(intervals.size, 0);
    source.onmessage({ data: JSON.stringify({ isPaymentVerified: false, status: 'Pending' }) });
    source.onmessage({ data: 'not JSON' });
    assert.deepEqual(replacements, []);
    source.onmessage({ data: JSON.stringify({ isPaymentVerified: true, status: 'Pending' }) });
    source.onmessage({ data: JSON.stringify({ isPaymentVerified: true }) });
    assert.deepEqual(replacements, ['/order/order-token']);
    assert.equal(source.closed, true);
});

test('SSE failure starts one polling fallback and verified response redirects', async () => {
    initPaymentVerificationStream();
    source.onerror(); source.onerror();
    assert.equal(source.closed, true);
    assert.equal(intervals.size, 1);
    assert.equal(calls.length, 1);
    globalThis.fetch = async () => ({ ok: true, json: async () => ({ isPaymentVerified: true }) });
    await [...intervals.values()][0]();
    assert.deepEqual(replacements, ['/order/order-token']);
    assert.equal(intervals.size, 0);
});

test('late SSE events cannot redirect after leaving the payment page', () => {
    initPaymentVerificationStream();
    element = null;
    source.onmessage({ data: JSON.stringify({ isPaymentVerified: true }) });
    assert.deepEqual(replacements, []);
    cleanupOrderTracking();
    assert.equal(source.closed, true);
});

test('cancellation opens receipt without claiming payment verification', () => {
    initPaymentVerificationStream();
    source.onmessage({ data: JSON.stringify({ isPaymentVerified: false, isCancelled: true }) });
    assert.deepEqual(replacements, ['/order/order-token']);
});
