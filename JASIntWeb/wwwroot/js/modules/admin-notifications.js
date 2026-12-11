const SEEN_KEY = 'jas-admin-seen-notifications';
const LAST_ORDER_KEY = 'jas-admin-last-order-id';
const LIVE_TOAST_CATEGORIES = new Set(['new_order', 'payment_review', 'inquiry_restocked', 'stock_out']);

let eventSource = null;
let latestSnapshot = null;
let listenersBound = false;
let toastTimer = null;
let reconnectTimer = null;
let reconnectAttempt = 0;
let isFetching = false;
let sessionHighlightIds = new Set();

function readSeenSet() {
    try {
        const raw = localStorage.getItem(SEEN_KEY);
        if (!raw) return new Set();
        const parsed = JSON.parse(raw);
        return new Set(Array.isArray(parsed) ? parsed : []);
    } catch {
        return new Set();
    }
}

function writeSeenSet(ids) {
    try {
        const trimmed = ids.slice(-300);
        localStorage.setItem(SEEN_KEY, JSON.stringify(trimmed));
    } catch {}
}

function markCurrentItemsSeen() {
    if (!latestSnapshot || !Array.isArray(latestSnapshot.items) || latestSnapshot.items.length === 0) return;
    const seen = readSeenSet();
    for (const item of latestSnapshot.items) {
        if (item?.id) seen.add(item.id);
    }
    writeSeenSet(Array.from(seen));
}

function getLastOrderId() {
    try {
        const raw = sessionStorage.getItem(LAST_ORDER_KEY);
        const num = Number(raw);
        return Number.isFinite(num) ? num : 0;
    } catch {
        return 0;
    }
}

function setLastOrderId(id) {
    try {
        sessionStorage.setItem(LAST_ORDER_KEY, String(id));
    } catch {}
}

function severityDotClass(severity) {
    switch (severity) {
        case 'critical':
            return 'bg-rose-500';
        case 'warning':
            return 'bg-amber-500';
        default:
            return 'bg-blue-500';
    }
}

function severityBadgeLabel(category) {
    switch (category) {
        case 'new_order':
            return 'Order';
        case 'payment_review':
            return 'Payment';
        case 'stock_out':
            return 'Stock Out';
        case 'stock_low':
            return 'Low Stock';
        case 'inquiry_restocked':
            return 'Back in Stock';
        case 'follow_up_due':
            return 'Follow-up';
        case 'review':
            return 'Review';
        case 'waitlist':
            return 'Waitlist';
        default:
            return 'Alert';
    }
}

function severityPillClass(severity) {
    switch (severity) {
        case 'critical':
            return 'bg-rose-50 text-rose-700 border-rose-200';
        case 'warning':
            return 'bg-amber-50 text-amber-800 border-amber-200';
        default:
            return 'bg-blue-50 text-blue-700 border-blue-200';
    }
}

function highestUnreadBadgeClass(unreadItems) {
    if (unreadItems.some(i => i.severity === 'critical')) return 'bg-rose-600';
    if (unreadItems.some(i => i.severity === 'warning')) return 'bg-amber-600';
    return 'bg-blue-600';
}

function setStatusIndicator(connected) {
    const dot = document.getElementById('admin-notif-live-dot');
    const text = document.getElementById('admin-notif-live-text');
    if (dot) {
        dot.className = connected
            ? 'size-2 rounded-full bg-emerald-500 animate-pulse'
            : 'size-2 rounded-full bg-amber-400';
    }
    if (text) {
        text.textContent = connected ? 'Live' : 'Reconnecting';
    }
}

function showLiveToast(title, subtitle, href) {
    const toast = document.getElementById('admin-notif-toast');
    const titleEl = document.getElementById('admin-notif-toast-title');
    const subEl = document.getElementById('admin-notif-toast-sub');
    const linkEl = document.getElementById('admin-notif-toast-link');
    if (!toast || !titleEl || !subEl || !linkEl) return;

    titleEl.textContent = title;
    subEl.textContent = subtitle;
    linkEl.setAttribute('href', href || '/admin/orders');
    toast.classList.remove('hidden');

    if (toastTimer) clearTimeout(toastTimer);
    toastTimer = setTimeout(() => {
        toast.classList.add('hidden');
    }, 8000);
}

function renderSnapshot(snapshot) {
    if (!snapshot) return;
    const prevSnapshot = latestSnapshot;
    latestSnapshot = snapshot;

    const seen = readSeenSet();
    const items = Array.isArray(snapshot.items) ? snapshot.items : [];
    const unreadItems = items.filter(i => !seen.has(i.id));

    const badge = document.getElementById('admin-notif-badge');
    const badgeCount = unreadItems.length;
    if (badge) {
        badge.classList.remove('bg-rose-600', 'bg-amber-600', 'bg-blue-600', 'bg-slate-600');
        if (badgeCount > 0) {
            badge.textContent = badgeCount > 99 ? '99+' : String(badgeCount);
            badge.classList.remove('hidden');
            badge.classList.add(highestUnreadBadgeClass(unreadItems));
        } else {
            badge.textContent = '0';
            badge.classList.add('hidden');
        }
    }

    const countOrders = document.getElementById('admin-notif-count-orders');
    const countPayments = document.getElementById('admin-notif-count-payments');
    const countOut = document.getElementById('admin-notif-count-out');
    const countLow = document.getElementById('admin-notif-count-low');
    if (countOrders) countOrders.textContent = String(snapshot.counts?.pendingOrders ?? 0);
    if (countPayments) countPayments.textContent = String(snapshot.counts?.unconfirmedPayments ?? 0);
    if (countOut) countOut.textContent = String(snapshot.counts?.outOfStock ?? 0);
    if (countLow) countLow.textContent = String(snapshot.counts?.lowStock ?? 0);

    const listEl = document.getElementById('admin-notif-list');
    if (listEl) {
        listEl.replaceChildren();
        if (items.length === 0) {
            const empty = document.createElement('div');
            empty.className = 'px-4 py-8 text-center text-xs text-slate-500';
            empty.textContent = 'All caught up — no pending orders, payment reviews, or stockouts.';
            listEl.appendChild(empty);
        } else {
            for (const item of items) {
                const isHighlighted = !seen.has(item.id) || sessionHighlightIds.has(item.id);
                const row = document.createElement('a');
                row.href = item.href || '/admin';
                row.className = `block px-4 py-3 border-b border-slate-100 last:border-b-0 transition hover:bg-slate-50 ${isHighlighted ? 'bg-blue-50/40' : 'bg-white'}`;
                row.dataset.notifId = item.id;

                const top = document.createElement('div');
                top.className = 'flex items-center justify-between gap-2 mb-1';

                const left = document.createElement('div');
                left.className = 'flex items-center gap-1.5 min-w-0';

                const dot = document.createElement('span');
                dot.className = `size-2 rounded-full shrink-0 ${severityDotClass(item.severity)}`;

                const tag = document.createElement('span');
                tag.className = `inline-flex items-center rounded border px-1.5 py-0.5 text-[10px] font-bold uppercase tracking-wide ${severityPillClass(item.severity)}`;
                tag.textContent = severityBadgeLabel(item.category);

                left.appendChild(dot);
                left.appendChild(tag);

                const timeEl = document.createElement('span');
                timeEl.className = 'text-[10px] text-slate-400 shrink-0';
                timeEl.textContent = item.timeLabel || '';

                top.appendChild(left);
                top.appendChild(timeEl);

                const titleEl = document.createElement('p');
                titleEl.className = 'text-xs font-bold text-slate-900 truncate';
                titleEl.textContent = item.title || '';

                const subEl = document.createElement('p');
                subEl.className = 'text-[11px] text-slate-600 truncate mt-0.5';
                subEl.textContent = item.subtitle || '';

                row.appendChild(top);
                row.appendChild(titleEl);
                row.appendChild(subEl);
                listEl.appendChild(row);
            }
        }
    }

    const previousLastOrder = getLastOrderId();
    const currentLastOrder = Number(snapshot.latestOrderId || 0);
    if (previousLastOrder > 0 && currentLastOrder > previousLastOrder) {
        const orderAlert = items.find(i => i.category === 'new_order' || i.category === 'payment_review')
            || { title: `New Order #${currentLastOrder}`, subtitle: 'Click to review and process', href: `/admin/orders/${currentLastOrder}` };
        showLiveToast(orderAlert.title, orderAlert.subtitle, orderAlert.href);
    } else if (prevSnapshot && Array.isArray(prevSnapshot.items)) {
        const prevIds = new Set(prevSnapshot.items.map(i => i.id));
        const liveAlert = items.find(i => LIVE_TOAST_CATEGORIES.has(i.category) && !prevIds.has(i.id) && !seen.has(i.id));
        if (liveAlert) {
            showLiveToast(liveAlert.title, liveAlert.subtitle, liveAlert.href);
        }
    }
    if (currentLastOrder > 0) {
        setLastOrderId(currentLastOrder);
    }
}

function markAllRead() {
    sessionHighlightIds.clear();
    if (!latestSnapshot || !Array.isArray(latestSnapshot.items)) return;
    markCurrentItemsSeen();
    renderSnapshot(latestSnapshot);
}

function closePanel() {
    const panel = document.getElementById('admin-notif-panel');
    const toggle = document.getElementById('admin-notif-toggle');
    if (panel) panel.classList.add('hidden');
    if (toggle) toggle.setAttribute('aria-expanded', 'false');
    if (sessionHighlightIds.size > 0) {
        sessionHighlightIds.clear();
        if (latestSnapshot) renderSnapshot(latestSnapshot);
    }
}

async function fetchLatestSnapshot() {
    if (isFetching) return;
    isFetching = true;
    try {
        const res = await fetch('/api/admin/notifications', {
            credentials: 'same-origin',
            cache: 'no-store'
        });
        if (!res.ok) return;
        const payload = await res.json();
        if (payload && typeof payload === 'object') {
            renderSnapshot(payload);
            const panel = document.getElementById('admin-notif-panel');
            if (panel && !panel.classList.contains('hidden')) {
                markCurrentItemsSeen();
                renderSnapshot(payload);
            }
        }
    } catch {
        // Silent retry happens via SSE / reconnect loop.
    } finally {
        isFetching = false;
    }
}

function disconnectSse() {
    if (reconnectTimer) {
        clearTimeout(reconnectTimer);
        reconnectTimer = null;
    }
    if (eventSource) {
        eventSource.close();
        eventSource = null;
    }
}

function scheduleReconnect() {
    if (reconnectTimer) return;
    const root = document.getElementById('admin-notification-bell');
    if (!root) return;
    const delay = Math.min(30000, 2000 * Math.pow(2, reconnectAttempt++));
    reconnectTimer = setTimeout(() => {
        reconnectTimer = null;
        connectSse();
    }, delay);
}

function bindNotificationDomListeners() {
    if (listenersBound) return;
    listenersBound = true;

    document.addEventListener('click', e => {
        const target = e.target instanceof Element ? e.target : null;
        if (!target) return;

        const toggle = target.closest('#admin-notif-toggle');
        if (toggle) {
            const panel = document.getElementById('admin-notif-panel');
            if (panel) {
                const willOpen = panel.classList.contains('hidden');
                panel.classList.toggle('hidden', !willOpen);
                toggle.setAttribute('aria-expanded', willOpen ? 'true' : 'false');

                if (willOpen) {
                    if (latestSnapshot && Array.isArray(latestSnapshot.items)) {
                        const seenBeforeOpen = readSeenSet();
                        sessionHighlightIds = new Set(
                            latestSnapshot.items
                                .filter(i => i?.id && !seenBeforeOpen.has(i.id))
                                .map(i => i.id)
                        );
                        markCurrentItemsSeen();
                        renderSnapshot(latestSnapshot);
                    }
                    if (!eventSource || eventSource.readyState !== EventSource.OPEN) {
                        void fetchLatestSnapshot();
                        connectSse();
                    }
                } else {
                    sessionHighlightIds.clear();
                    if (latestSnapshot) renderSnapshot(latestSnapshot);
                }
            }
            return;
        }

        if (target.closest('#admin-notif-mark-read')) {
            markAllRead();
            return;
        }

        if (target.closest('#admin-notif-toast-close')) {
            const toast = document.getElementById('admin-notif-toast');
            if (toast) toast.classList.add('hidden');
            return;
        }

        const clickedItem = target.closest('#admin-notif-list a[data-notif-id]');
        if (clickedItem) {
            const id = clickedItem.getAttribute('data-notif-id');
            if (id) {
                const seen = readSeenSet();
                seen.add(id);
                writeSeenSet(Array.from(seen));
            }
            closePanel();
            return;
        }

        const root = document.getElementById('admin-notification-bell');
        if (root && !root.contains(target)) {
            closePanel();
        }
    });

    document.addEventListener('keydown', e => {
        if (e.key === 'Escape') closePanel();
    });

    window.addEventListener('storage', e => {
        if (e.key === SEEN_KEY && latestSnapshot) {
            renderSnapshot(latestSnapshot);
        }
    });

    window.addEventListener('online', () => {
        if (!document.getElementById('admin-notification-bell')) return;
        reconnectAttempt = 0;
        connectSse();
        if (!eventSource || eventSource.readyState !== EventSource.OPEN) {
            void fetchLatestSnapshot();
        }
    });

    document.addEventListener('visibilitychange', () => {
        if (document.visibilityState !== 'visible') return;
        if (!document.getElementById('admin-notification-bell')) return;
        connectSse();
        if (!eventSource || eventSource.readyState !== EventSource.OPEN) {
            void fetchLatestSnapshot();
        }
    });

    window.addEventListener('beforeunload', disconnectSse);
}

function connectSse() {
    const root = document.getElementById('admin-notification-bell');
    if (!root) {
        disconnectSse();
        return;
    }
    if (typeof EventSource === 'undefined') return;
    if (eventSource && eventSource.readyState !== EventSource.CLOSED) return;
    if (eventSource) {
        eventSource.close();
        eventSource = null;
    }
    if (reconnectTimer) {
        clearTimeout(reconnectTimer);
        reconnectTimer = null;
    }

    try {
        const source = new EventSource('/api/admin/notifications/sse');
        eventSource = source;

        source.addEventListener('open', () => {
            reconnectAttempt = 0;
            if (reconnectTimer) {
                clearTimeout(reconnectTimer);
                reconnectTimer = null;
            }
            setStatusIndicator(true);
        });

        source.addEventListener('notifications', ev => {
            reconnectAttempt = 0;
            if (reconnectTimer) {
                clearTimeout(reconnectTimer);
                reconnectTimer = null;
            }
            setStatusIndicator(true);
            try {
                const payload = JSON.parse(ev.data);
                renderSnapshot(payload);
            } catch {}
        });

        source.addEventListener('ping', () => {
            reconnectAttempt = 0;
            setStatusIndicator(true);
        });

        source.onerror = () => {
            setStatusIndicator(false);
            if (!eventSource || eventSource.readyState === EventSource.CLOSED) {
                disconnectSse();
                scheduleReconnect();
            }
        };
    } catch {
        setStatusIndicator(false);
        scheduleReconnect();
    }
}

export function initAdminNotifications() {
    const root = document.getElementById('admin-notification-bell');
    if (!root) {
        disconnectSse();
        return;
    }
    bindNotificationDomListeners();
    if (latestSnapshot) {
        renderSnapshot(latestSnapshot);
    } else {
        void fetchLatestSnapshot();
    }
    connectSse();
}

export function cleanupAdminNotifications() {
    disconnectSse();
    closePanel();
}
