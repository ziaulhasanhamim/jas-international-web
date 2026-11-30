# Storefront JavaScript

Public shopping pages render on the server. The JavaScript under `JASIntWeb/wwwroot/js` handles browser interactions such as updating the cart, switching product images, and opening filters. Checkout and payment also use Blazor Interactive Server.

## Where code lives

- `jas-app.js` starts the shared modules and loads page-specific modules when their markup is present. It runs again after Blazor replaces a page through enhanced navigation.
- `core/api.js` wraps requests and handles antiforgery tokens. Use it when a new browser feature needs a protected JSON or form endpoint.
- `core/events.js` wraps DOM events. For example, the cart publishes `cart:updated` so other parts of the page can react to a cart change.
- `core/overlay.js` opens and closes dialogs and drawers. The catalog filter drawer in `Components/Pages/Products.razor` is a working example.
- `modules/` contains feature code. Start with `cart.js` for cart updates, `gallery.js` for product images, `navigation.js` for load indicators, and `consent.js` for cookie preferences.

## Adding an interaction

Keep reusable event listeners on the document and find the control with `event.target.closest(...)`. Blazor can replace page elements during navigation, so a listener attached to an individual element may need to be registered again. If a feature owns element listeners, timers, or streams, scope them to that page and clean them up when leaving. The carousel shows how to use an `AbortController` for listeners and clear its timer on cleanup.

For an overlay, use `data-overlay-open="dialog-id"` on the trigger and `data-overlay-close="dialog-id"` on the close controls. Use the existing drawer markup as a starting point, including the dialog's accessible name. Check that Escape closes it and returns focus to the trigger.

After changing a storefront interaction, try it on a fresh page and again after using enhanced navigation. For forms, check that one click results in one submission and that keyboard users can complete the same action.
