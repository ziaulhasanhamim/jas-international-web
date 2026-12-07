// Schedule visitor analytics outside the main interaction handlers.

const VID_KEY = 'jas_vid';
const SID_KEY = 'jas_sid';
const SID_TIME_KEY = 'jas_sid_time';
const SESSION_TIMEOUT_MS = 30 * 60 * 1000;

let cachedVid = null;
let cachedSid = null;
let cachedSidTime = 0;
let currentPath = '';
let startTime = Date.now();
let initialized = false;
let pageEventId = null;
let pageSid = null;
let cartTimer = null;
let lastCartFingerprint = null;

function readStorage(key) {
    let val = null;
    try {
        val = localStorage.getItem(key);
    } catch {}
    if (!val) {
        const match = document.cookie.match(new RegExp(`(?:^|; )${key}=([^;]*)`));
        val = match ? decodeURIComponent(match[1]) : null;
        if (val) {
            try { localStorage.setItem(key, val); } catch {}
        }
    }
    return val;
}

function writeStorage(key, value, days = 365) {
    try {
        localStorage.setItem(key, value);
    } catch {
        // Storage quota or private browsing mode
    }
    let expires = '';
    if (days) {
        const d = new Date(Date.now() + days * 86_400_000);
        expires = `; expires=${d.toUTCString()}`;
    }
    const secure = location.protocol === 'https:' ? '; SameSite=Lax; Secure' : '; SameSite=Lax';
    document.cookie = `${key}=${encodeURIComponent(value)}${expires}; path=/${secure}`;
}

function generateId(prefix = 'v') {
    const rand = Math.random().toString(36).substring(2, 9);
    const time = Date.now().toString(36);
    return `${prefix}_${time}_${rand}`;
}

export function getVisitorId() {
    if (cachedVid) return cachedVid;

    let vid = readStorage(VID_KEY);
    if (!vid) {
        vid = generateId('vid');
    }
    // Repair a missing cookie when the ID survived in local storage. Checkout needs the same identity.
    writeStorage(VID_KEY, vid, 365);
    cachedVid = vid;
    return vid;
}

export function getSessionId() {
    const now = Date.now();
    if (cachedSid && (now - cachedSidTime < SESSION_TIMEOUT_MS)) {
        document.cookie = `${SID_KEY}=${encodeURIComponent(cachedSid)}; path=/; max-age=1800; SameSite=Lax${location.protocol === "https:" ? "; Secure" : ""}`;
        cachedSidTime = now;
        try { sessionStorage.setItem(SID_TIME_KEY, String(now)); } catch {}
        return cachedSid;
    }

    let sid = null;
    try {
        sid = sessionStorage.getItem(SID_KEY);
        const lastActive = parseInt(sessionStorage.getItem(SID_TIME_KEY) || '0', 10);
        if (!sid || (now - lastActive > SESSION_TIMEOUT_MS)) {
            sid = generateId('sid');
            sessionStorage.setItem(SID_KEY, sid);
        }
        sessionStorage.setItem(SID_TIME_KEY, now.toString());
    } catch {
        sid = readStorage(SID_KEY);
        if (!sid) {
            sid = generateId('sid');
            writeStorage(SID_KEY, sid, 1);
        }
    }

    document.cookie = `${SID_KEY}=${encodeURIComponent(sid)}; path=/; max-age=1800; SameSite=Lax${location.protocol === "https:" ? "; Secure" : ""}`;
    cachedSid = sid;
    cachedSidTime = now;
    return sid;
}

function allowed() {
    return !location.pathname.startsWith('/admin') && !location.pathname.startsWith('/api') && !document.cookie.split('; ').some(x => x === 'jas_cookie_consent=essential');
}

function send(payload) {
    if (!allowed()) return;
    if (location.pathname.startsWith('/admin') || location.pathname.startsWith('/api')) {
        return;
    }

    const endpoint = '/api/analytics/collect';
    const json = JSON.stringify(payload);

    if (typeof navigator.sendBeacon === 'function') {
        try {
            if (navigator.sendBeacon(endpoint, json)) {
                return;
            }
        } catch {
            // Fallback to low-priority fetch
        }
    }

    if (typeof fetch === 'function') {
        try {
            fetch(endpoint, {
                method: 'POST',
                headers: { 'Content-Type': 'text/plain' },
                body: json,
                keepalive: true,
                priority: 'low'
            }).catch(() => {});
        } catch {
            // Silent fail
        }
    }
}

function safePath(path) {
    if (path.startsWith('/order/')) return '/order/[private]';
    if (path.startsWith('/account')) return '/account';
    return path;
}

function doTrackPageView() {
    if (!allowed() || currentPath === location.pathname) return;
    reportUnload();
    startTime = Date.now();
    currentPath = location.pathname;
    pageEventId = generateId('page');
    pageSid = getSessionId();
    const params = new URLSearchParams(location.search);
    send({ vid: getVisitorId(), sid: pageSid, eventId: pageEventId, eventName: 'page_view',
        path: safePath(currentPath), title: currentPath.startsWith('/order/') ? '' : document.title,
        referrer: document.referrer, utmSource: params.get('utm_source'),
        utmMedium: params.get('utm_medium'), utmCampaign: params.get('utm_campaign') });
    if (currentPath === '/cart') trackJourneyEvent('cart_view');
    if (currentPath === '/checkout') trackJourneyEvent('checkout_start');
}

export function trackJourneyEvent(eventName, detail = null) {
    if (!allowed()) return;
    send({ vid: getVisitorId(), sid: getSessionId(), path: safePath(location.pathname),
        eventId: generateId('event'), eventName, detail });
}

export function trackPageView() {
    if (typeof window.requestIdleCallback === 'function') window.requestIdleCallback(doTrackPageView, { timeout: 2000 });
    else setTimeout(doTrackPageView, 50);
}

export function reportUnload() {
    if (!currentPath || !pageEventId || !allowed()) return;
    send({ vid: getVisitorId(), sid: pageSid, path: safePath(currentPath), eventName: 'heartbeat',
        eventId: pageEventId, duration: Math.min(86400, Math.round((Date.now() - startTime) / 1000)) });
}

export function initVisitorAnalytics() {
    if (navigator.webdriver) return;
    if (!initialized) {
        initialized = true;
        document.addEventListener('visibilitychange', () => {
            if (document.visibilityState === 'hidden') reportUnload();
            else if (Date.now() - cachedSidTime >= SESSION_TIMEOUT_MS) { currentPath = ''; doTrackPageView(); }
        }, { passive: true });
        window.addEventListener('pagehide', reportUnload, { passive: true });
        setInterval(() => { if (document.visibilityState === 'visible') reportUnload(); }, 30000);
        document.addEventListener('cart:updated', event => {
            const items = event.detail?.items;
            if (!Array.isArray(items)) return;
            const fingerprint = JSON.stringify(items.map(x => [x.variantId, x.quantity]).sort((a,b) => a[0]-b[0]));
            if (fingerprint === lastCartFingerprint) return;
            const firstEmpty = lastCartFingerprint === null && items.length === 0;
            lastCartFingerprint = fingerprint;
            if (firstEmpty) return;
            clearTimeout(cartTimer);
            cartTimer = setTimeout(() => trackJourneyEvent('cart_update'), 600);
        });
        document.addEventListener('click', event => {
            const anchor = event.target.closest?.('a[href]');
            if (!anchor || !allowed()) return;
            try {
                const url = new URL(anchor.href, location.href);
                if (url.origin !== location.origin && ['https:', 'http:'].includes(url.protocol))
                    trackJourneyEvent('outbound_click', url.origin);
            } catch {}
        }, { passive: true });
    }
    trackPageView();
}
