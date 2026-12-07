import { trackJourneyEvent, getVisitorId, getSessionId } from '/js/modules/analytics.js';

export function trackCheckout(eventName, detail) {
    trackJourneyEvent(eventName, detail);
}

export function readIdentity() {
    if (document.cookie.split('; ').includes('jas_cookie_consent=essential')) return { allowed: false };
    return { visitorId: getVisitorId(), sessionId: getSessionId(), allowed: true };
}
