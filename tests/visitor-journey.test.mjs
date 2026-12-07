import assert from 'node:assert/strict';
import { test } from 'node:test';

async function setup(path = '/checkout') {
    const cookies = new Map();
    const storage = new Map();
    const sent = [];
    globalThis.location = { pathname: path, search: '?utm_source=facebook&utm_campaign=EQ34', protocol: 'https:' };
    globalThis.window = { location, requestIdleCallback: fn => fn() };
    globalThis.localStorage = globalThis.sessionStorage = { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value) };
    globalThis.document = { title: 'Store', referrer: 'https://facebook.com/',
        get cookie() { return [...cookies].map(([k, v]) => `${k}=${v}`).join('; '); },
        set cookie(value) { const [pair] = value.split(';'); const i = pair.indexOf('='); cookies.set(pair.slice(0, i), pair.slice(i + 1)); } };
    Object.defineProperty(globalThis, 'navigator', { configurable: true, value: { sendBeacon: (_, json) => { sent.push(JSON.parse(json)); return true; } } });
    const module = await import(`../JASIntWeb/wwwroot/js/modules/analytics.js?test=${Math.random()}`);
    return { module, cookies, storage, sent };
}

test('checkout page is counted once, while heartbeats reuse page ID and events stay separate', async () => {
    const { module, cookies, sent } = await setup();
    module.trackPageView();
    module.trackPageView();
    module.reportUnload();
    module.trackJourneyEvent('checkout_submit');
    assert.equal(sent.filter(x => x.eventName === 'page_view').length, 1);
    assert.equal(sent[0].utmCampaign, 'EQ34');
    assert.equal(sent.find(x => x.eventName === 'heartbeat').eventId, sent[0].eventId);
    assert.ok(sent.some(x => x.eventName === 'checkout_start'));
    assert.ok(sent.some(x => x.eventName === 'checkout_submit'));
    assert.ok(cookies.has('jas_sid'));
});

test('declining tracking stops browser events immediately and private receipt tokens are excluded', async () => {
    const { module, cookies, sent } = await setup('/order/secret-capability');
    module.trackPageView();
    assert.equal(sent[0].path, '/order/[private]');
    assert.equal(sent[0].title, '');
    cookies.set('jas_cookie_consent', 'essential');
    const count = sent.length;
    module.reportUnload();
    module.trackJourneyEvent('checkout_submit');
    assert.equal(sent.length, count);
});

test('a visitor ID retained in local storage repairs its checkout cookie', async () => {
    const { module, cookies, storage, sent } = await setup();
    storage.set('jas_vid', 'vid_existing_browser');
    module.trackPageView();
    assert.equal(sent.find(x => x.eventName === 'page_view').vid, 'vid_existing_browser');
    assert.equal(cookies.get('jas_vid'), 'vid_existing_browser');
});

test('checkout identity distinguishes explicit opt-out from a missing interop result', async () => {
    const { cookies } = await setup();
    const { readFile } = await import('node:fs/promises');
    const source = await readFile(new URL('../JASIntWeb/Components/Pages/Checkout.razor.js', import.meta.url), 'utf8');
    const isolated = source.replace(/^import[^\n]+\n/, "const getVisitorId = () => 'browser'; const getSessionId = () => 'session'; const trackJourneyEvent = () => {};\n");
    const checkout = await import('data:text/javascript;base64,' + Buffer.from(isolated).toString('base64'));
    cookies.set('jas_cookie_consent', 'essential');
    assert.deepEqual(checkout.readIdentity(), {allowed: false});
    cookies.set('jas_cookie_consent', 'all');
    assert.deepEqual(checkout.readIdentity(), {visitorId: 'browser', sessionId: 'session', allowed: true});
});
