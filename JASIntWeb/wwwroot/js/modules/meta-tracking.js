// Read attribution and send consented browser events to Meta.
// OrderPlaced is checkout submission; Purchase is confirmation from Pending to Processing.

// Keep raw click IDs unchanged. Preview placeholders are not Meta click IDs.
export function validateFbclid(value) {
    if (typeof value !== 'string' || value.length === 0 || /[^A-Za-z0-9_.-]/.test(value)) return null;
    if (/^(fbclid|test|demo|fake|sample|undefined|null)$/i.test(value) || /^TEST[_-]FBCLID/i.test(value)) return null;
    return value;
}

export function validateFbc(value) {
    if (typeof value !== 'string') return null;
    const match = /^fb\.[0-9]+\.[0-9]{13}\.(.+)$/.exec(value);
    return match?.[0] === value && validateFbclid(match[1]) ? value : null;
}

export function extractFbclid(value) {
    return validateFbc(value)?.split('.').slice(3).join('.') ?? null;
}

function storedFbc(stored) {
    const fbc = validateFbc(readAttrField(stored, 'fbc', 'Fbc'));
    const click = readAttrField(stored, 'fbclid', 'Fbclid');
    return click == null || extractFbclid(fbc) === click ? fbc : null;
}

function landingFbc(previous, params, now) {
    if (!params.has('fbclid')) return validateFbc(previous);
    const clicks = params.getAll('fbclid');
    return clicks.length === 1 && validateFbclid(clicks[0])
        ? resolveFbc(previous, clicks[0], now)
        : null;
}

export function resolveFbc(existingFbc, fbclid, observedAt = Date.now()) {
    const existing = validateFbc(existingFbc);
    const click = validateFbclid(fbclid);
    return !click || extractFbclid(existing) === click ? existing : `fb.1.${observedAt}.${click}`;
}

let lastTrackedUrl = null;

function getCookie(name) {
    const matches = document.cookie.match(
        new RegExp(`(?:^|; )${name.replaceAll(/([\.$?*|{}\(\)\[\]\\\/\+^])/g, '\\$1')}=([^;]*)`)
    );
    return matches ? decodeURIComponent(matches[1]) : null;
}

function setCookie(name, value, days) {
    let expires = '';
    if (days) {
        const date = new Date(Date.now() + days * 86_400_000);
        expires = `; expires=${date.toUTCString()}`;
    }
    const secure = location.protocol === 'https:' ? '; SameSite=Lax; Secure' : '; SameSite=Lax';
    document.cookie = `${name}=${encodeURIComponent(value ?? '')}${expires}; path=/${secure}`;
}

export function hasMarketingConsent() {
    return getCookie('jas_cookie_consent') !== 'essential';
}

const FIRED_PURCHASES_KEY = 'jas_meta_fired_purchases';

function getFiredPurchases() {
    try {
        const raw = localStorage.getItem(FIRED_PURCHASES_KEY);
        const parsed = raw ? JSON.parse(raw) : [];
        return Array.isArray(parsed) ? parsed : [];
    } catch {
        return [];
    }
}

function hasFiredPurchase(eventId) {
    if (!eventId) return false;
    return getFiredPurchases().includes(String(eventId));
}

function markPurchaseFired(eventId) {
    if (!eventId) return;
    try {
        const id = String(eventId);
        const existing = getFiredPurchases().filter(x => x !== id);
        existing.push(id);
        localStorage.setItem(FIRED_PURCHASES_KEY, JSON.stringify(existing.slice(-25)));
    } catch {}
}

export function trackMeta(eventName, customData = {}, eventId = null) {
    if (!hasMarketingConsent() || typeof window.fbq !== 'function') return false;
    try {
        const method = eventName === 'OrderPlaced' || eventName === 'ViewCategory' ? 'trackCustom' : 'track';
        if (eventId) {
            window.fbq(method, eventName, customData, { eventID: String(eventId) });
        } else {
            window.fbq(method, eventName, customData);
        }
        console.debug('[MetaPixel] Tracked:', eventName, customData, eventId ? `(eventID: ${eventId})` : '');
        return true;
    } catch (err) {
        console.debug('[MetaPixel] Tracking failed:', err);
        return false;
    }
}

export function trackPageView() {
    if (!hasMarketingConsent() || typeof window.fbq !== 'function') return;
    const currentUrl = location.href;
    if (lastTrackedUrl === currentUrl) return;
    lastTrackedUrl = currentUrl;
    window.fbq('track', 'PageView');
}

function parseJsonArray(raw) {
    if (!raw) return [];
    const parsed = JSON.parse(raw);
    return Array.isArray(parsed) ? parsed : [];
}

function clearCookie(name) {
    const secure = location.protocol === 'https:' ? '; SameSite=Lax; Secure' : '; SameSite=Lax';
    document.cookie = `${name}=; max-age=0; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/${secure}`;
}

function consumePendingAddToCart() {
    if (!hasMarketingConsent() || typeof window.fbq !== 'function') return;
    const raw = getCookie('jas_pending_atc');
    if (!raw) return;

    clearCookie('jas_pending_atc');
    try {
        const pending = JSON.parse(raw);
        const sku = pending?.sku ? String(pending.sku).trim().toUpperCase() : null;
        if (!sku) return;

        const customData = {
            content_ids: [sku],
            content_name: pending.name ?? 'Product',
            content_type: 'product',
            value: Number.parseFloat(String(pending.value ?? 0)) || 0,
            currency: pending.currency ?? 'BDT'
        };
        if (pending.category) {
            customData.content_category = pending.category;
        }
        trackMeta('AddToCart', customData, pending.eventId ?? null);
    } catch (err) {
        console.debug('[MetaTracking] Failed to process pending AddToCart:', err);
    }
}

export function scanDeclarativeEvents() {
    consumePendingAddToCart();
    const elements = document.querySelectorAll('[data-meta-event]:not([data-meta-fired="true"])');

    elements.forEach(el => {
        const eventName = el.dataset.metaEvent;
        const eventId = el.dataset.eventId ?? null;
        el.dataset.metaFired = 'true';

        if (eventName === 'ViewContent' || eventName === 'AddToCart') {
            const contentId = el.dataset.contentId;
            trackMeta(eventName, {
                content_name: el.dataset.contentName,
                content_category: el.dataset.contentCategory,
                content_ids: contentId ? [contentId.trim().toUpperCase()] : [],
                content_type: 'product',
                value: Number.parseFloat(el.dataset.value ?? '0') || 0,
                currency: el.dataset.currency ?? 'BDT'
            }, eventId);
        } else if (eventName === 'Search') {
            const searchString = (el.dataset.searchString ?? '').trim();
            if (searchString) {
                trackMeta('Search', { search_string: searchString }, eventId);
            }
        } else if (eventName === 'ViewCategory') {
            const category = (el.dataset.contentCategory ?? '').trim();
            if (category) {
                trackMeta('ViewCategory', {
                    content_category: category,
                    content_type: 'product_group'
                }, eventId);
            }
        } else if (eventName === 'InitiateCheckout') {
            const icData = {
                value: Number.parseFloat(el.dataset.value ?? '0') || 0,
                currency: el.dataset.currency ?? 'BDT',
                content_type: 'product',
                num_items: Number.parseInt(el.dataset.numItems ?? '1', 10) || 1
            };
            try {
                const contentIds = parseJsonArray(el.dataset.contentIds).map(x => String(x).trim().toUpperCase());
                const contents = parseJsonArray(el.dataset.contents);
                if (contentIds.length > 0) icData.content_ids = contentIds;
                if (contents.length > 0) icData.contents = contents;
            } catch (e) {
                console.debug('[MetaTracking] Failed to parse initiate checkout contents:', e);
            }
            trackMeta('InitiateCheckout', icData, eventId);
        } else if (eventName === 'Purchase' || eventName === 'OrderPlaced') {
            if (eventId && hasFiredPurchase(eventId)) {
                return;
            }
            const purchaseData = {
                value: Number.parseFloat(el.dataset.value ?? '0') || 0,
                currency: el.dataset.currency ?? 'BDT',
                content_type: 'product',
                order_id: el.dataset.orderId
            };
            try {
                const contentIds = parseJsonArray(el.dataset.contentIds).map(x => String(x).trim().toUpperCase());
                const contents = parseJsonArray(el.dataset.contents);
                if (contentIds.length > 0) purchaseData.content_ids = contentIds;
                if (contents.length > 0) purchaseData.contents = contents;
            } catch (e) {
                console.debug('[MetaTracking] Failed to parse purchase contents:', e);
            }
            if (trackMeta(eventName, purchaseData, eventId) && eventId) {
                markPurchaseFired(eventId);
            }
        }
    });
}

export function initAttribution() {
    if (!hasMarketingConsent()) return;
    try {
        const urlParams = new URLSearchParams(window.location.search);
        const now = Date.now();
        const stored = readStoredAttribution();
        const previousStored = storedFbc(stored);
        const storedClick = extractFbclid(previousStored);
        const existingFbc = getCookie('_fbc');
        const fbc = landingFbc(validateFbc(existingFbc) ?? previousStored, urlParams, now);
        const fbclid = extractFbclid(fbc);
        if (urlParams.has('fbclid') && fbc && fbc !== existingFbc) setCookie('_fbc', fbc, 90);
        else if (existingFbc && !validateFbc(existingFbc)) setCookie('_fbc', '', -1);
        try {
            if (extractFbclid(fbc)) localStorage.setItem('jas_fbclid', extractFbclid(fbc));
            else localStorage.removeItem('jas_fbclid');
        } catch {}

        if (!getCookie('_fbp')) {
            const randomInt = Math.floor(Math.random() * 899_999_999 + 100_000_000);
            setCookie('_fbp', `fb.1.${now}.${randomInt}`, 90);
        }

        const utmSource = urlParams.get('utm_source');
        const utmMedium = urlParams.get('utm_medium');
        const utmCampaign = urlParams.get('utm_campaign');
        const utmContent = urlParams.get('utm_content');
        const utmTerm = urlParams.get('utm_term');
        const campaignId = urlParams.get('campaign_id') ?? urlParams.get('campaignid');
        const adSetId = urlParams.get('adset_id') ?? urlParams.get('adsetid');
        const adId = urlParams.get('ad_id') ?? urlParams.get('adid');

        const hasCampaignTags = utmSource || utmMedium || utmCampaign || utmContent || utmTerm || campaignId || adSetId || adId;
        const hasNewClick = fbclid && fbclid !== storedClick;
        if (hasCampaignTags || hasNewClick) {
            const attribution = Object.freeze({
                fbclid: extractFbclid(fbc),
                fbp: getCookie('_fbp'),
                fbc,
                utmSource: utmSource ?? (fbclid ? 'meta_ads' : null),
                utmMedium: utmMedium ?? (fbclid ? 'paid_social' : null),
                utmCampaign: utmCampaign ?? null,
                utmContent: utmContent ?? null,
                utmTerm: utmTerm ?? null,
                campaignId: campaignId ?? null,
                adSetId: adSetId ?? null,
                adId: adId ?? null,
                landingPath: `${location.pathname || '/'}${location.search || ''}`
            });

            const json = JSON.stringify(attribution);
            setCookie('jas_attribution', json, 30);
            try { localStorage.setItem('jas_attribution', json); } catch {}
        }

        scanDeclarativeEvents();
    } catch (err) {
        console.debug('[MetaTracking] Attribution capture skipped:', err);
    }
}

function readAttrField(stored, camelKey, pascalKey) {
    if (!stored || typeof stored !== 'object') return null;
    const val = stored[camelKey] ?? stored[pascalKey];
    return val !== undefined && val !== null && val !== '' ? val : null;
}

function getOrCreateVisitorId() {
    if (!hasMarketingConsent()) return null;
    let vid = getCookie('jas_vid');
    if (!vid) {
        try { vid = localStorage.getItem('jas_vid'); } catch {}
    }
    if (!vid) {
        vid = typeof crypto?.randomUUID === 'function'
            ? `vid_${crypto.randomUUID().replaceAll('-', '')}`
            : `vid_${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 10)}`;
    }
    setCookie('jas_vid', vid, 365);
    try { localStorage.setItem('jas_vid', vid); } catch {}
    return vid;
}

function normalizePhone(phone) {
    if (!phone) return '';
    let digits = String(phone).replaceAll(/\D/g, '');
    while (digits.startsWith('00')) digits = digits.slice(2);
    if (digits.startsWith('880') && digits.length >= 13) return digits;
    if (digits.startsWith('01') && digits.length === 11) return `88${digits}`;
    if (digits.startsWith('1') && digits.length === 10) return `880${digits}`;
    return digits;
}

function buildAdvancedMatchingPayload(data = {}) {
    const out = { country: 'bd' };
    const extId = data.externalId || data.external_id || getOrCreateVisitorId();
    if (extId) out.external_id = String(extId).trim();
    if (data.email || data.em) out.em = String(data.email ?? data.em).trim().toLowerCase();
    const phone = normalizePhone(data.phone ?? data.ph);
    if (phone) out.ph = phone;
    const fullName = String(data.customerName ?? data.name ?? '').trim();
    if (fullName) {
        const parts = fullName.split(/\s+/);
        if (parts[0]) out.fn = parts[0].toLowerCase();
        if (parts.length > 1) out.ln = parts.slice(1).join(' ').toLowerCase();
    } else {
        if (data.fn) out.fn = String(data.fn).trim().toLowerCase();
        if (data.ln) out.ln = String(data.ln).trim().toLowerCase();
    }
    if (data.city || data.ct) out.ct = String(data.city ?? data.ct).trim().toLowerCase();
    if (data.state || data.st) out.st = String(data.state ?? data.st).trim().toLowerCase();
    return out;
}

export function updateAdvancedMatching(data = {}) {
    if (!hasMarketingConsent() || typeof window.fbq !== 'function') return;
    const pixel = document.querySelector('meta[name="jas-meta-pixel"]')?.content;
    if (!pixel) return;
    try {
        window.fbq('init', pixel, buildAdvancedMatchingPayload(data));
    } catch {}
}

function readStoredAttribution() {
    let stored = null;
    try {
        const rawCookie = getCookie('jas_attribution');
        if (rawCookie) {
            stored = JSON.parse(rawCookie);
        } else {
            const rawLocal = localStorage.getItem('jas_attribution');
            if (rawLocal) stored = JSON.parse(rawLocal);
        }
    } catch {
        stored = null;
    }

    return stored;
}

export function getAttribution() {
    const stored = readStoredAttribution();

    // A valid first-party cookie takes precedence over stale stored attribution.
    const previous = validateFbc(getCookie('_fbc')) ?? storedFbc(stored);
    const fbc = landingFbc(previous, new URLSearchParams(window.location.search));
    const fbp = getCookie('_fbp') ?? readAttrField(stored, 'fbp', 'Fbp');
    const fbclid = extractFbclid(fbc);

    const utmSource = readAttrField(stored, 'utmSource', 'UtmSource') ?? (fbclid ? 'meta_ads' : null);
    const utmMedium = readAttrField(stored, 'utmMedium', 'UtmMedium') ?? (fbclid ? 'paid_social' : null);

    return Object.freeze({
        fbclid,
        fbp: fbp ?? null,
        fbc: fbc ?? null,
        utmSource,
        utmMedium,
        utmCampaign: readAttrField(stored, 'utmCampaign', 'UtmCampaign'),
        utmContent: readAttrField(stored, 'utmContent', 'UtmContent'),
        utmTerm: readAttrField(stored, 'utmTerm', 'UtmTerm'),
        campaignId: readAttrField(stored, 'campaignId', 'CampaignId'),
        adSetId: readAttrField(stored, 'adSetId', 'AdSetId'),
        adId: readAttrField(stored, 'adId', 'AdId'),
        landingPath: readAttrField(stored, 'landingPath', 'LandingPath'),
        firstTouchSource: readAttrField(stored, 'firstTouchSource', 'FirstTouchSource'),
        lastTouchSource: readAttrField(stored, 'lastTouchSource', 'LastTouchSource'),
        externalId: getOrCreateVisitorId() ?? readAttrField(stored, 'externalId', 'ExternalId')
    });
}

export function initMetaTracking() {
    if (!hasMarketingConsent()) return;
    const pixel = document.querySelector('meta[name="jas-meta-pixel"]')?.content;
    if (!pixel) return;
    const baseUserData = buildAdvancedMatchingPayload();
    if (!window.fbq) {
        const fbq = window.fbq = function () {
            fbq.callMethod ? fbq.callMethod.apply(fbq, arguments) : fbq.queue.push(arguments);
        };
        if (!window._fbq) window._fbq = fbq;
        fbq.push = fbq;
        fbq.queue = [];
        fbq.loaded = true;
        fbq.version = '2.0';
        const script = document.createElement('script');
        script.async = true;
        script.src = 'https://connect.facebook.net/en_US/fbevents.js';
        document.head.append(script);
        fbq('init', pixel, baseUserData);
    }
    window.fbq('consent', 'grant');
    initAttribution();
}

export function revokeMetaConsent() {
    window.fbq?.('consent', 'revoke');
    for (const name of ['_fbp', '_fbc', 'jas_attribution', 'jas_first_touch', 'jas_vid']) {
        document.cookie = `${name}=; max-age=0; path=/; SameSite=Lax`;
    }
    for (const name of ['jas_fbclid', 'jas_attribution', 'jas_vid']) {
        try { localStorage.removeItem(name); } catch {}
    }
}

// Blazor JS interop aliases
if (typeof window !== 'undefined') {
    window.jasGetAttribution = getAttribution;
    window.jasTrackMeta = trackMeta;
    window.jasScanMetaEvents = scanDeclarativeEvents;
    window.jasUpdateMetaUserData = updateAdvancedMatching;
}
