import { trackJourneyEvent, getVisitorId, getSessionId } from '/js/modules/analytics.js';

export function trackCheckout(eventName, detail) {
    trackJourneyEvent(eventName, detail);
}

export function readIdentity() {
    if (document.cookie.split('; ').includes('jas_cookie_consent=essential')) return { allowed: false };
    return { visitorId: getVisitorId(), sessionId: getSessionId(), allowed: true };
}

export function initCheckoutSubmission(form) {
    if (form.dataset.journeyBound) return;
    form.dataset.journeyBound = 'true';
    form.addEventListener('submit', () => trackCheckout('checkout_submit'));
    if (form.dataset.checkoutRejected === 'true') trackCheckout('checkout_error', 'checkout_rejected');
}

export function focusFirstInvalidField() {
    const target = document.querySelector('.checkout-journey [aria-invalid="true"]')
        ?? document.querySelector('.checkout-journey [role="alert"]');
    if (!(target instanceof HTMLElement)) return;
    target.scrollIntoView({ behavior: 'smooth', block: 'center' });
    if (typeof target.focus === 'function' && target.matches('input, select, textarea')) {
        target.focus({ preventScroll: true });
    }
}
