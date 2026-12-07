# Customer tracking audit — 7 December 2026

## Findings and fixes

- Guest order history depended on an `order_placed` event written after checkout through an in-memory analytics queue. A missing event left the order with no browser link even if page visits existed. New orders now save consent, visitor ID, session ID and cart ID in the order transaction. When browser IDs are unavailable, the exact saved checkout-cart ID can also recover its recorded browser visit. The journey can open independently of the queue and uses the saved order for its completion marker; it never invents page visits.
- Browser interop failure and explicit consent rejection both became `TrackingAllowed = false`. They are now distinct: explicit rejection remains false, unavailable interop permits the existing cookie fallback. An essential-only consent cookie always prevents recording the new order identifiers.
- A visitor ID retained only in local storage did not repair its missing cookie. The browser now refreshes that cookie when initializing the existing visitor identity.
- Legacy exact order-event links are accepted regardless of the older event name. The order's account remains authoritative, and other accounts sharing a browser are excluded.
- The journey page now explains missing legacy links, explicit rejection, unavailable browser identity and expired retention. A saved order confirmation is labelled as such when no page visits were retained.
- Saved order tracking identifiers expire under the existing analytics retention setting (90 days by default). Orders, payment records and order items are preserved.

## What is already captured

First-party page paths and titles, browser/session identifiers, signed-in user IDs, approximate elapsed time, referrer domains, landing UTMs, devices, anonymized IP/location, current cart IDs, cart updates, checkout starts/submissions, selected checkout validation errors, and clicked outbound domains. Account history spans authenticated browsers. Guest history is browser-specific. Cart contents are loaded from the current cart; no cart snapshots are stored.

Privacy limits remain deliberate: admin/API pages are excluded, order receipt capabilities and account paths are redacted, essential-only consent stops optional tracking, and IP addresses are not treated as proof of identity. An empty or converted cart does not reproduce what was in it before checkout; the order's items are the historical purchase record.

## Remaining limitations

1. Page events are best effort. The queue is memory-only, drops old events under sustained pressure, and a failed persistence batch is logged and discarded. Deployment/restart and connection failures can lose queued events. Order-to-browser linking no longer relies on that queue.
2. The order link cannot reconstruct browsing that was never collected, was declined, or has expired. A legacy guest order with no exact conversion link cannot safely be assigned to visits using phone, location or IP guesses.
3. Signed-in histories intentionally exclude unrelated anonymous and other-account activity on shared browsers. Pre-login browsing is not automatically merged across all sessions.
4. Elapsed page duration includes background/idle time and is approximate. Bounce rate currently means a one-page session, not a modern engaged-session measure.
5. Page-view de-duplication uses the pathname. Searches and filter changes on the same path are not separate page views. Visit-level campaign attribution is incomplete after internal navigation; order marketing attribution is a separate system.
6. The dashboard's traffic-source charts count page views from referrer/source metadata, not unique acquired customers. Browser referrers and IP-derived cities are estimates. The journey screen loads the latest 1,000 stored events plus the selected order marker.
7. Geolocation enrichment happens before batch persistence and can delay visibility of events. Collector acceptance does not prove that a batch has reached durable storage.

## Recommended next additions

| Priority | Addition | Benefit |
|---|---|---|
| 1 | Durable event delivery with retry/dead-letter handling and ingestion health counters | Detect and recover lost batches; distinguish delayed collection from absent history. |
| 1 | Funnel report by campaign/device: product → cart → checkout → order placed → processing/payment verified | Locate the stage at which shoppers stop. Keep order placement, confirmation, payment and fulfillment distinct. |
| 1 | Aggregate checkout-error and payment-waiting reports | Reveal repeated validation failures, delivery problems, stock failures and payment timeouts without recording entered personal/payment values. |
| 2 | Visible/active time, scroll-depth milestones and meaningful engagement | Improve elapsed-time and bounce estimates. |
| 2 | Sanitized search and zero-result events; product/variant interaction events | Show whether shoppers find the right products. Exclude personal data and private URL parameters. |
| 2 | Explicit first/last touch session attribution plus landing/exit-page summaries | Make campaign and return-visit reports consistent and interpretable. |
| 2 | Journey date/session filters and pagination | Inspect long customer histories beyond the current 1,000-event display limit. |
| 3 | Carefully scoped pre-login association and optional consent-based session replay | Investigate usability issues while keeping account boundaries and masking checkout/payment data. |

These are observed actions and signals. They do not establish why a person decided not to buy.
