import assert from 'node:assert/strict';
import { test, beforeEach } from 'node:test';
import { validateFbclid, validateFbc, extractFbclid, resolveFbc, initAttribution, getAttribution, initMetaTracking } from '../JASIntWeb/wwwroot/js/modules/meta-tracking.js';

const click = 'IwAR_MixedCASE-123.WithSuffix';
const fbc = `fb.1.1796400451596.${click}`;
let cookies;
let storage;

beforeEach(() => {
    cookies = new Map();
    storage = new Map();
    globalThis.location = { protocol: 'https:', pathname: '/product/test', search: '' };
    globalThis.window = { location };
    globalThis.localStorage = {
        getItem: key => storage.get(key) ?? null,
        setItem: (key, value) => storage.set(key, value),
        removeItem: key => storage.delete(key)
    };
    globalThis.sessionStorage = localStorage;
    globalThis.document = {
        get cookie() { return [...cookies].map(([key, value]) => `${key}=${encodeURIComponent(value)}`).join('; '); },
        set cookie(value) {
            const [pair] = value.split(';');
            const index = pair.indexOf('=');
            const key = pair.slice(0, index);
            const decoded = decodeURIComponent(pair.slice(index + 1));
            if (decoded) cookies.set(key, decoded); else cookies.delete(key);
        },
        querySelectorAll: () => [],
        querySelector: selector => selector === 'meta[name="jas-meta-pixel"]' ? { content: '1454776206083611' } : null,
        createElement: () => ({}), head: { append() {} }
    };
});

test('opaque IDs retain case, complete suffix, and original timestamp', () => {
    assert.equal(validateFbclid(click), click);
    assert.equal(validateFbc(fbc), fbc);
    assert.equal(extractFbclid(fbc), click);
    assert.equal(resolveFbc(fbc, click, 1796500000000), fbc);
    assert.equal(resolveFbc(fbc, 'NewCASE-Click', 1796500000000), 'fb.1.1796500000000.NewCASE-Click');
});

test('test, preview, malformed and whitespace values cannot become fbc', () => {
    for (const invalid of ['fbclid', 'TEST_FBCLID_123', 'test_fbclid_123', '{{fbclid}}', 'undefined', ` ${click}`, 'has space']) {
        assert.equal(validateFbclid(invalid), null);
        assert.equal(resolveFbc(null, invalid), null);
        assert.equal(validateFbc(`fb.1.1796400451596.${invalid}`), null);
    }
    assert.equal(validateFbc(`fb.1.1600000000.${click}`), null);
});

test('revisiting same click URL preserves timestamp and checkout attribution', () => {
    cookies.set('_fbc', fbc);
    location.search = `?fbclid=${click}`;
    initAttribution();
    initAttribution();
    assert.equal(cookies.get('_fbc'), fbc);
    assert.equal(getAttribution().fbc, fbc);
    assert.equal(getAttribution().fbclid, click);
});

test('old fake cookie and local attribution cannot reach checkout', () => {
    cookies.set('_fbc', 'fb.1.1796400451596.TEST_FBCLID_123');
    storage.set('jas_fbclid', 'TEST_FBCLID_123');
    storage.set('jas_attribution', JSON.stringify({ Fbclid: 'TEST_FBCLID_123', Fbc: 'fb.1.1796400451596.TEST_FBCLID_123' }));
    location.search = '?fbclid=fbclid';
    initAttribution();
    assert.equal(cookies.has('_fbc'), false);
    assert.equal(storage.has('jas_fbclid'), false);
    assert.equal(getAttribution().fbc, null);
    assert.equal(getAttribution().fbclid, null);
});

test('preview query does not overwrite genuine cookie or inherit stale stored ID', () => {
    cookies.set('_fbc', fbc);
    storage.set('jas_attribution', JSON.stringify({ fbclid: 'OldClick', fbc: 'fb.1.1796400451596.OldClick' }));
    location.search = '?fbclid=fbclid';
    initAttribution();
    assert.equal(cookies.get('_fbc'), fbc);
    assert.equal(getAttribution().fbc, null);
    assert.equal(getAttribution().fbclid, null);
});

test('loader exposes standard Meta aliases and only initializes once', () => {
    initMetaTracking();
    initMetaTracking();
    assert.equal(window._fbq, window.fbq);
    assert.equal(window.fbq.push, window.fbq);
    assert.equal(window.fbq.queue.filter(args => args[0] === 'init').length, 1);
});

test('essential consent prevents identifiers and loader initialization', () => {
    cookies.set('jas_cookie_consent', 'essential');
    location.search = `?fbclid=${click}`;
    initMetaTracking();
    assert.equal(window.fbq, undefined);
    assert.equal(cookies.has('_fbc'), false);
});

test('campaign tags survive internal navigation and the same click without tags', () => {
    location.search = `?fbclid=${click}&utm_source=meta_ads&utm_medium=paid_social&utm_campaign=eq34_690&utm_content=offer_sale&utm_term=jas_hoco_eq34`;
    initAttribution();
    const original = cookies.get('jas_attribution');
    for (const search of ['', `?fbclid=${click}`]) {
        location.pathname = '/checkout'; location.search = search;
        initAttribution();
        const attr = getAttribution();
        assert.equal(attr.utmCampaign, 'eq34_690');
        assert.equal(attr.utmContent, 'offer_sale');
        assert.equal(attr.utmTerm, 'jas_hoco_eq34');
        assert.equal(cookies.get('jas_attribution'), original);
    }
});

test('a different click without tags does not inherit the previous campaign', () => {
    location.search = `?fbclid=${click}&utm_campaign=eq34_690&utm_content=offer_sale&utm_term=jas_hoco_eq34`;
    initAttribution();
    location.search = '?fbclid=DifferentClick';
    initAttribution();
    const attr = getAttribution();
    assert.equal(attr.fbclid, 'DifferentClick');
    assert.equal(attr.utmCampaign, null);
    assert.equal(attr.utmContent, null);
    assert.equal(attr.utmTerm, null);
});

test('duplicate landing IDs and mismatched stored pairs are omitted', () => {
    storage.set('jas_attribution', JSON.stringify({ fbc, fbclid: click.toLowerCase() }));
    assert.equal(getAttribution().fbc, null);
    cookies.set('_fbc', fbc);
    location.search = `?fbclid=${click}&fbclid=DifferentClick`;
    initAttribution();
    assert.equal(cookies.get('_fbc'), fbc);
    assert.equal(getAttribution().fbc, null);
});
