import { initNavigation, startNavigation, finishNavigation, scrollElement } from './modules/navigation.js';
import { initConsent } from './modules/consent.js';
import { initWishlist } from './modules/wishlist.js';
import { initCart, clearCartToken } from './modules/cart.js';
import { initOverlayDelegation, closeAllOverlays } from './core/overlay.js';

let cleanupHandlers = [];
let uiDelegationBound = false;
let adminEditorModule = null;

function registerCleanup(fn) {
    if (typeof fn === 'function') {
        cleanupHandlers.push(fn);
    }
}

function runCleanups() {
    while (cleanupHandlers.length > 0) {
        const fn = cleanupHandlers.pop();
        try { fn(); } catch {}
    }
}

function syncStickyBottomBar() {
    const hasBuyBar = Boolean(document.querySelector('[data-mobile-buy-bar]'));
    document.body.classList.toggle('has-mobile-buy-bar', hasBuyBar);
}

function bindStorefrontDelegation() {
    if (uiDelegationBound) return;
    uiDelegationBound = true;

    document.addEventListener('click', handleStorefrontClick);
    document.addEventListener('submit', syncOrderQuantity, true);
    document.addEventListener('change', submitChangedFilter);
}

function handleStorefrontClick(event) {
    const target = event.target;
    if (!(target instanceof Element)) return;

    const journeyRow = target.closest('[data-journey-row]');
    if (journeyRow && !target.closest('a, button, input, select, textarea') && !window.getSelection()?.toString()) {
        const link = journeyRow.querySelector('a[data-journey-link]');
        link?.click();
        return;
    }
    const sliderButton = target.closest('[data-slider-scroll]');
    if (sliderButton) {
        const delta = parseInt(sliderButton.getAttribute('data-slider-scroll') || '0', 10);
        const track = sliderButton.parentElement?.querySelector('.slider-track');
        if (track && delta) scrollElement(track, delta);
        return;
    }

    const quantityButton = target.closest('[data-qty-step]');
    if (quantityButton) {
        stepQuantity(quantityButton);
        return;
    }

    const dismissButton = target.closest('[data-dismiss-target]');
    if (dismissButton) {
        const selector = dismissButton.getAttribute('data-dismiss-target');
        const alert = selector ? dismissButton.closest(selector) : dismissButton.parentElement;
        alert?.remove();
        return;
    }

    if (target.closest('[data-print-page]')) {
        window.print();
    }
}

function stepQuantity(button) {
    const step = parseInt(button.getAttribute('data-qty-step') || '0', 10);
    const selector = button.getAttribute('data-qty-target') || '#product-qty-input';
    const input = document.querySelector(selector);
    if (!(input instanceof HTMLInputElement) || !step) return;

    const min = parseInt(input.min || '1', 10) || 1;
    const max = parseInt(input.max || '99', 10) || 99;
    const current = parseInt(input.value || String(min), 10) || min;
    input.value = String(Math.min(max, Math.max(min, current + step)));
}

function syncOrderQuantity(event) {
    const form = event.target;
    if (!(form instanceof HTMLFormElement)) return;

    const selector = form.getAttribute('data-qty-sync');
    if (!selector) return;

    const source = document.querySelector(selector);
    const quantity = form.querySelector('input[name="quantity"]');
    if (source instanceof HTMLInputElement && quantity instanceof HTMLInputElement) {
        quantity.value = source.value;
    }
}

function submitChangedFilter(event) {
    if (!(event.target instanceof HTMLElement)) return;

    const control = event.target.closest('[data-auto-submit]');
    if (control instanceof HTMLSelectElement || control instanceof HTMLInputElement) {
        control.form?.requestSubmit();
    }
}

async function initRouteModules() {
    const path = location.pathname || '/';

    if (document.querySelector('.thumb-btn')) {
        const { initGallery } = await import('./modules/gallery.js');
        initGallery();
    }

    if (document.getElementById('reviews') || document.getElementById('write-review-modal')) {
        const { initReviews } = await import('./modules/reviews.js');
        initReviews();
    }

    if (document.querySelector('[data-campaign-countdown], [data-campaign-hub-search], [data-campaign-filter-bar], button[data-copy-text]')) {
        const { initCampaignPages, cleanupCampaignPages } = await import('./modules/campaign.js');
        initCampaignPages();
        registerCleanup(cleanupCampaignPages);
    }

    if (document.querySelector('[data-carousel]')) {
        const { initCarousel, cleanupCarousel } = await import('./modules/carousel.js');
        initCarousel();
        registerCleanup(cleanupCarousel);
    }

    if (document.querySelector('#live-order-tracker, #payment-verification-stream')) {
        const { initOrderTracking, cleanupOrderTracking } = await import('./modules/order-tracking.js');
        initOrderTracking();
        registerCleanup(cleanupOrderTracking);
    }

    const checkoutForm = document.getElementById('checkout-place-order');
    if (checkoutForm) {
        const { initCheckoutSubmission } = await import('/Components/Pages/Checkout.razor.js');
        initCheckoutSubmission(checkoutForm);
    }

    const orderTracker = document.querySelector('[data-record-order-token]');
    const needsDeviceOrders = Boolean(
        orderTracker?.dataset.recordOrderToken ||
        document.querySelector('[data-device-orders]') ||
        path.startsWith('/checkout') ||
        path.startsWith('/orders') ||
        path.startsWith('/account')
    );
    if (needsDeviceOrders) {
        const { recordGuestOrder } = await import('./modules/device-orders.js');
        if (orderTracker && orderTracker.dataset.orderRecorded !== 'true') {
            orderTracker.dataset.orderRecorded = 'true';
            if (orderTracker.dataset.clearCart === 'true') {
                clearCartToken();
            }
            const id = Number(orderTracker.dataset.recordOrderId || 0);
            const token = orderTracker.dataset.recordOrderToken;
            const total = Number(orderTracker.dataset.recordOrderTotal || 0);
            if (id > 0 && token) {
                recordGuestOrder(id, token, total);
            }
        }
    }

    if (document.querySelector('meta[name="jas-meta-pixel"]') || document.querySelector('[data-meta-event]') || path.startsWith('/checkout')) {
        const { initMetaTracking, trackPageView } = await import('./modules/meta-tracking.js');
        initMetaTracking();
        trackPageView();
    }

    if (!navigator.webdriver && !path.startsWith('/admin') && !path.startsWith('/api')) {
        const { initVisitorAnalytics } = await import('./modules/analytics.js');
        initVisitorAnalytics();
    }

    const isAdminSurface = path.startsWith('/admin')
        || Boolean(document.querySelector('.admin-shell'))
        || Boolean(document.getElementById('admin-notification-bell'));
    if (isAdminSurface) {
        adminEditorModule ??= await import('./modules/admin-editor.js');
        adminEditorModule.initAdminEditor();
    } else if (adminEditorModule) {
        adminEditorModule.cleanupAdminSession?.();
    }
}

function initModules() {
    syncStickyBottomBar();
    initNavigation();
    initConsent();
    initOverlayDelegation();
    initWishlist();
    initCart();
    bindStorefrontDelegation();
    initRouteModules();
}

function onEnhancedNavigationStart() {
    closeAllOverlays();
    runCleanups();
    startNavigation();
}

function onEnhancedNavigationEnd() {
    finishNavigation();
    initModules();
}

function onPageHide() {
    runCleanups();
}

function connectBlazorNavigation() {
    if (!window.Blazor || window.__jasBlazorNavConnected) return;
    window.__jasBlazorNavConnected = true;
    window.Blazor.addEventListener('enhancednavigationstart', onEnhancedNavigationStart);
    window.Blazor.addEventListener('enhancedload', onEnhancedNavigationEnd);
}

function boot() {
    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', () => {
            initModules();
            connectBlazorNavigation();
        }, { once: true });
    } else {
        initModules();
    }

    connectBlazorNavigation();
    window.addEventListener('load', connectBlazorNavigation, { once: true });
    window.addEventListener('pagehide', onPageHide);
}

boot();
