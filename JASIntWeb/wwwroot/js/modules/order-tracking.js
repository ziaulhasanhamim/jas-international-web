// Listen for order updates over SSE and poll if the stream drops.

let orderTrackerSse = null;
let orderTrackerTimer = null;
let paymentSse = null;
let paymentPollTimer = null;
let isPaymentRedirecting = false;
let abortController = new AbortController();

function cleanupOrderTracker() {
    if (orderTrackerSse !== null) {
        orderTrackerSse.close();
        orderTrackerSse = null;
    }
    if (orderTrackerTimer !== null) {
        clearInterval(orderTrackerTimer);
        orderTrackerTimer = null;
    }
}

function cleanupPaymentVerification() {
    if (paymentSse !== null) {
        paymentSse.close();
        paymentSse = null;
    }
    if (paymentPollTimer !== null) {
        clearInterval(paymentPollTimer);
        paymentPollTimer = null;
    }
}

export function initLiveOrderTracker() {
    const trackerEl = document.getElementById('live-order-tracker');
    if (!trackerEl) {
        cleanupOrderTracker();
        return;
    }

    cleanupOrderTracker();

    const { orderId, currentStatus, paymentVerified, orderUpdatedAt } = trackerEl.dataset;
    if (!orderId || !currentStatus || currentStatus === 'Delivered' || currentStatus === 'Cancelled') return;

    const endpoint = `/api/orders/${encodeURIComponent(orderId)}/`;
    const updateIfChanged = data => {
        if (!data?.status || data.status === 'heartbeat') return;
        const revisionChanged = orderUpdatedAt && data.updatedAt && Date.parse(orderUpdatedAt) !== Date.parse(data.updatedAt);
        if (data.status !== currentStatus || String(data.isPaymentVerified) !== paymentVerified || revisionChanged) {
            cleanupOrderTracker();
            window.location.reload();
        }
    };

    const pollForUpdates = () => {
        if (orderTrackerTimer !== null) return;
        orderTrackerTimer = setInterval(async () => {
            try {
                const response = await fetch(endpoint + 'status', {
                    signal: AbortSignal.any([abortController.signal, AbortSignal.timeout(3000)])
                });
                if (response.ok && document.getElementById('live-order-tracker') === trackerEl) {
                    updateIfChanged(await response.json());
                }
            } catch {
                // Ignore transient network errors.
            }
        }, 5000);
    };

    try {
        orderTrackerSse = new EventSource(endpoint + 'sse');
        orderTrackerSse.onmessage = event => {
            try {
                updateIfChanged(JSON.parse(event.data));
            } catch {
                // Ignore a malformed event.
            }
        };
        orderTrackerSse.onerror = () => {
            cleanupOrderTracker();
            pollForUpdates();
        };
    } catch {
        pollForUpdates();
    }
}

export function initPaymentVerificationStream() {
    const streamEl = document.getElementById('payment-verification-stream');
    if (!streamEl) {
        cleanupPaymentVerification();
        return;
    }

    const orderId = streamEl.dataset.orderId;
    if (!orderId) return;

    cleanupPaymentVerification();
    isPaymentRedirecting = false;

    const redirectToOrder = targetId => {
        if (isPaymentRedirecting) return;
        isPaymentRedirecting = true;
        cleanupPaymentVerification();

        window.location.replace(`/order/${encodeURIComponent(targetId || orderId)}`);
    };

    try {
        paymentSse = new EventSource(`/api/orders/${encodeURIComponent(orderId)}/sse`);
        paymentSse.onmessage = event => {
            try {
                const data = JSON.parse(event.data);
                if (data && (data.isPaymentVerified || data.isCancelled)) {
                    redirectToOrder(orderId);
                }
            } catch {
                // Ignore non-JSON heartbeat pings
            }
        };
    } catch (err) {
        console.debug('[PaymentStream] SSE init failed, relying on polling fallback:', err);
    }

    paymentPollTimer = setInterval(async () => {
        if (isPaymentRedirecting) return;
        try {
            const response = await fetch(`/api/orders/${encodeURIComponent(orderId)}/status`, {
                signal: AbortSignal.any([abortController.signal, AbortSignal.timeout(2500)])
            });

            if (response.ok) {
                const data = await response.json();
                if (data && (data.isPaymentVerified || data.isCancelled)) {
                    redirectToOrder(orderId);
                }
            }
        } catch {
            // Ignore transient network errors
        }
    }, 1500);
}

export function initOrderTracking() {
    initLiveOrderTracker();
    initPaymentVerificationStream();
}

export function cleanupOrderTracking() {
    cleanupOrderTracker();
    cleanupPaymentVerification();
    abortController.abort();
    abortController = new AbortController();
}
