# JAS International

JAS International’s storefront and admin app use Blazor, .NET 11, PostgreSQL, EF Core, and ASP.NET Core Identity. The home, catalog, and product pages use static server rendering with enhanced navigation and small JavaScript modules. Checkout and payment use Interactive Server. Stateful admin editors use Interactive Auto.

## Development setup

Install the .NET 11 SDK, PostgreSQL and Node.js with npm. Start PostgreSQL and create a local `jas_ecommerce` database. Run all commands below from the solution directory.

Configure your local database and administrator with user secrets:

```bash
dotnet user-secrets set "DB_URL" "Host=localhost;Database=jas_ecommerce;Username=postgres;Password=YOUR_PASSWORD" --project JASIntWeb
dotnet user-secrets set "Admin:Email" "YOUR_ADMIN_EMAIL" --project JASIntWeb
dotnet user-secrets set "Admin:Password" "YOUR_ADMIN_PASSWORD" --project JASIntWeb
```

Configuration comes from `appsettings.json`, user secrets in Development, and environment variables. No `.env` loader is required. `ConnectionStrings:DefaultConnection` can also supply the database connection.

Install dependencies and trust the local HTTPS certificate:

```bash
npm ci --ignore-scripts
npm run css
dotnet restore JASIntWeb.sln
dotnet dev-certs https --trust
```

## Run during development

Keep two terminals running from the solution directory. In the first, watch Tailwind styles and rebuild the generated CSS when source files change:

```bash
npm run css:watch
```

In the second, start the app with .NET watch for hot reload and automatic restarts:

```bash
dotnet watch --project JASIntWeb --launch-profile https
```

Open `https://localhost:7176` and sign in with your configured administrator to access `/admin`. Development startup applies the checked-in migrations and seeds an empty catalog. Demo customers use `demo.customer1@example.test` or `demo.customer2@example.test` with password `DemoTest123!`. Set `Seed:Enabled=false` to disable these development fixtures.

For a single build or a run without watchers:

```bash
npm run css
dotnet build JASIntWeb.sln
dotnet run --project JASIntWeb --launch-profile https
```

## Database changes

The current schema is checked in under `JASIntWeb/Persistence/Migrations`. Generate a new migration only when you change the EF models:

```bash
dotnet tool install --global dotnet-ef --version 11.0.0
dotnet ef migrations add YourMigrationName --project JASIntWeb --startup-project JASIntWeb --output-dir Persistence/Migrations
```

If `dotnet-ef` is already installed, ensure its major version matches EF Core 11. Review generated migrations and any required data conversions before applying them. Test changes against a database backup when existing data matters. Development startup applies pending migrations; to apply them manually, run:

```bash
dotnet ef database update --project JASIntWeb --startup-project JASIntWeb
```

## Forms and project organization

Minimal APIs live in static classes under `JASIntWeb/Endpoints`. `CartEndpoints` defines named handlers such as `Add`, `Merge` and `Update`, while `HealthEndpoints` handles `/health`. Each class exposes a mapping extension on `IEndpointRouteBuilder`; `Program.cs` registers them together with `app.MapStoreEndpoints()`. Cart writes validate antiforgery tokens; clients obtain them from `/api/cart/security`. API failures return safe JSON errors. Service registration and middleware setup live in focused `Services` extensions.

Admin pages are grouped under `Components/Pages/Admin` into Dashboard, Products, Variants, Inventory, Categories, Attributes, Carousel, Orders and Customers. Add and edit pages keep their existing URLs and share the admin layout.

Forms initialize in `OnInitialized` or `OnInitializedAsync`. Posted models are preserved with `??=` or a null check, and an `EditForm` renders only after its model exists. Each SSR form has a unique name, matching `SupplyParameterFromForm`, validation and a C# submit handler. Collection fields use explicit posted names rather than indexed binding expressions. Native checkbox fields include a false fallback after the checkbox so unchecked values post correctly.

Parameter lifecycle events remain on interactive child components that receive changing data, such as the carousel and reorder editor.

Products use reusable attribute definitions and product-owned values. The global value library provides optional suggestions that are copied into a product; labels and ordering are then independent. Variants reference stable product-owned option IDs. Customers can select any combination without another attribute changing automatically; unavailable combinations show N/A. Guest carts use a cookie reference and PostgreSQL; signed-in carts use the account identity.

## Unified product editor (v1.4.0)

Open `/admin/products/new` or `/admin/products/{id}/edit`. Details, Options, Variants and Content & SEO share one draft and **Save product** action. A name and visible category are sufficient to save a Draft; publishing also requires a cover image, description and one active default variant with a positive price. Stock may be zero. Rich text and drag/drop images remain available.

Options belong to the product. Global definitions and suggested values are templates copied when selected. Optional value fields support Text, Number, Yes/No and `#RRGGBB` color; choose a hex field as the storefront swatch. Keys/types cannot change or disappear while populated. Clear affected data explicitly first. Renaming labels or changing metadata preserves option codes, combinations and SKUs. Technical specifications belong in the rich description.

Preview combinations without saving, filter by values, and select only combinations that exist. Each page shows at most 50 rows, including Existing, Missing and Archived states. Nothing is selected automatically. Only checked Missing rows are staged; archived matches require explicit restoration. Products support 100 non-archived variants, including inactive rows. Legacy over-limit products can be edited or reduced, but cannot add/restore variants until within the limit. Map existing rows explicitly when changing options; inventory is never copied across combinations.

Blank variant SKUs become `JAS-{TITLE}-{OPTION-VALUES}-{SHORT-ID}` (or `BASE` for standard variants), within 100 characters. Existing/manual SKUs stay stable. **Regenerate SKU** clears it and shows a preview; the next save explicitly replaces the identifier. Uniqueness is case-insensitive after trimming and includes archived variants. Stock for new variants can be entered once as opening stock. Existing inventory uses a separate adjustment with quantity, reason and movement preview; PostgreSQL `xmin` protects it against stale stock/reservation changes independently of catalog revisions.

All editor API calls under `/api/admin/product-editor` require a current administrator session; writes require real antiforgery tokens and responses use `no-store`. Product and stock commands include operation IDs. Receipts commit with data, making replay safe. After an uncertain response, check operation status before retrying the same request. A confirmed save whose refresh fails requires a reload, rather than resubmitting new rows. Validation, conflict and session failures retain the draft; download it or review the latest revision before discarding it.

Legacy product edit/attribute/generator/variant URLs lead into the editor. Old product POST/PUT and workspace mutation contracts return 410 **editor updated**; reload older open tabs after upgrading. Brand/category APIs remain compatible.

### Product editor migration and rollout

`20261118122633_ProductEditorV2` adds JSONB schemas/value data, retirement flags, transactional operation receipts and a stored normalized-SKU unique index. Inventory uses PostgreSQL's existing `xmin` system column; no inventory quantities or historic IDs are rewritten. Existing schemas backfill to `[]`, metadata to `{}` and retired flags to false. Back up the database and apply the migration on staging first. Check collisions before rollout:

```sql
SELECT upper(btrim("SKU")) AS normalized_sku, array_agg("Id") AS variant_ids
FROM "ProductVariants"
GROUP BY upper(btrim("SKU")) HAVING count(*) > 1;
```

Resolve collisions explicitly, including archived rows. The migration stops with an actionable error instead of renaming identifiers. Receipt payloads are hashed; receipts contain operation/result identifiers, not the full product draft. Browser checks are private tooling and are not required in the repository or CI. Publishing the GitHub release uses the existing tag-driven validation workflow; Render retains its configured deployment behavior.

## Admin sales metrics

Open `/admin/analytics` using **Sales & profit** in the admin menu. The dashboard also compares today, the last 7 days, last week, this month, last month, the current year, the last 365 days and all time. Last week means the previous Monday–Sunday; rolling ranges include today. All boundaries use Bangladesh time (UTC+6).

Only delivered orders count as sales, on their delivery date. The report includes product sales, gross profit, margin, order counts, units sold, average product sale per order, delivery fees, trends, a searchable sold-item breakdown and historical best sales/profit days, months and years. Item lists are paginated at 50 rows; report totals always cover the entire selected period.

Gross profit is product sales minus the purchase cost of sold units. Delivery fees are reported separately; delivery costs, taxes and operating expenses are excluded. New orders save each variant's purchase cost at checkout so later price changes cannot rewrite their profit. The `SalesMetrics` migration estimates older order costs from variant purchase costs at migration time, marks those costs as estimates and restores delivery dates from the order's last update (or creation date). Affected profit totals and records are labelled in the report. These estimates remain fixed after migration.

See [Tests](#tests) for the suites covering cart, fulfillment, coupons, and reports.

## Email and hosting

Password reset emails require `Mail:Host`, `Mail:Port`, `Mail:EnableSsl`, `Mail:From`, `Mail:Username` and `Mail:Password`. Configure `PublicBaseUrl` and `AllowedHosts` for your host. Environment variable names use double underscores, for example `Mail__Host`. Signup uses email/password with email-code verification. Local verification codes are shown only in Development when mail is not configured.

Data-protection keys persist in PostgreSQL by default; `Hosting:DataProtectionPath` optionally selects a persistent shared directory. Configure trusted reverse proxies with `Hosting:KnownProxies`. Production startup does not apply migrations by default. See the [production runbook](docs/production-readiness.md) for migration, cookie, mail, proxy and release requirements.

---

## Memory monitoring and HybridCache

Each process sizes HybridCache at startup using the smaller of a percentage of available memory and a fixed ceiling. The defaults give a 512 MiB instance 25.6 MiB, a 2 GiB instance 102.4 MiB, and an 8 GiB instance 256 MiB. The cache grows on demand. Change these environment variables in Render and restart the service to apply them.

| Environment variable | Default | Meaning |
| --- | ---: | --- |
| `HybridCache__MemoryPercent` | 5 | Percentage of available memory, from 1 to 50 |
| `HybridCache__MaxMiB` | 256 | Maximum per-process HybridCache budget in MiB, minimum 1 |
| `MemoryMonitor__SampleSeconds` | 10 | Seconds between pressure checks, from 1 to 3600 |
| `MemoryMonitor__LogSeconds` | 60 | Normal log interval, rounded up to the next sample, from 1 to 86400 |
| `MemoryMonitor__WarningPercent` | 80 | Usage percentage that triggers a warning on each sample, from 1 to 100 |

The app prefers the Linux cgroup memory limit and current usage. When the limit is unavailable, it uses the .NET GC's available-memory estimate. When usage is unavailable, it samples process working set. The cache charges serialized bytes plus key length and an estimated 512 bytes of overhead per entry. This budget covers HybridCache entries only. Other caches, request state, pooled buffers and native allocations also contribute to process memory.

In Render application logs, search for `Memory sample`, `Memory pressure` or `Memory recovered`. Compare cache size and entry count with managed heap, GC committed memory, working set and active product requests. Container usage can include filesystem cache. Hits, misses, product requests and generation 2 collections are cumulative since process startup. Set `Logging__LogLevel__JASIntWeb.Services.Diagnostics.MemoryMonitor` to `Information` if a stricter global log level hides normal samples.

## Search and marketing

The public site uses `https://www.jasinternational.com.bd` as its canonical origin. Search engines get the sitemap index at `/sitemap.xml`, plus page metadata and JSON-LD for products, breadcrumbs, the store, and FAQs. Cart, checkout, account, and admin pages are outside the public catalog.

Uploaded product images are served as AVIF and WebP. Animated uploads use WebP. The shared `PictureImage` component selects supported formats for storefront images. Admin editing scripts load only where they are needed.

### Product feeds

| Destination | Feed |
| --- | --- |
| Meta catalog | `/feeds/meta.xml` or `/feeds/meta.csv` |
| Google Merchant Center | `/feeds/google.xml` |

Feeds include BDT prices and stock availability. Custom labels group products by margin, price, sales, new arrivals, and stock. Check feed status in `/admin/feeds`.

### Set up tracking

1. Verify the site in Google Search Console using `Seo:GoogleSiteVerification`, then submit the sitemap index.
2. Verify the domain in Meta using `Seo:FacebookDomainVerification`.
3. Enter the Pixel ID and Conversions API token in `/admin/settings/meta-ads`. Use Meta's test event code to check the integration.
4. Add the catalog URLs above in Meta Commerce Manager and Google Merchant Center.

Browser tracking follows the shopper's consent choice. Checkout sends the custom `OrderPlaced` event; `Purchase` is sent when an admin confirms an order by changing Pending to Processing. Delivery sends only `OrderDelivered`, without another Purchase. Browser and server events share an event ID so Meta can deduplicate them. Cancellation sends `OrderCancelled`, which does not retract a previously reported Purchase. Use the `JAS - Cancelled Orders` custom conversion in Meta reporting alongside click/view attribution comparisons. `MetaPurchaseSent` is recorded only after Meta acknowledges the complete live batch; test events do not mark orders sent. The background queue is in memory, so deployment/restarts and exhausted retries can still lose queued events. The marketing dashboard at `/admin/marketing` calculates ROAS using delivered orders. It also links to abandoned carts and audience exports.

Meta click IDs are case sensitive and remain unchanged, including dotted suffixes. Repeated visits with the same click ID preserve the original `_fbc` timestamp. Known preview/test placeholders (including `fbclid` and `TEST_FBCLID_123`) and malformed `_fbc` values are excluded at capture and final CAPI serialization, including for older stored orders. Use staging or Meta Test Events for test orders; a cancellation event cannot remove a historical Purchase. Meta diagnostics reflect historical traffic and may remain visible after deployment.

## Tests

CI builds the app, verifies generated CSS and EF migrations, and runs the .NET unit, SEO, and PostgreSQL integration suites. Integration tests start a disposable PostgreSQL database with Testcontainers, so Docker must be running. If you set `TEST_DB_URL`, use a disposable database. The suite resets it.

```bash
dotnet run --project tests/JASIntWeb.Tests.Unit --configuration Release
dotnet run --project tests/JASIntWeb.Tests.Seo --configuration Release
dotnet run --project tests/JASIntWeb.Tests.Integration --configuration Release
```

## Customer confidence and stock alerts

See [release notes](RELEASE_NOTES.md) for current compatibility changes. All application cache consumers use `Microsoft.Extensions.Caching.Hybrid.HybridCache`. Settings and redirects are read asynchronously; admin changes await invalidation.

Sold-out variants offer an SSR email-alert form. Requests stay pending until the recipient confirms via the emailed form. A database-backed worker checks availability every minute and processes up to 25 notifications per cycle. Failed sends retry with backoff, then appear as Failed in `/admin/stock-notifications` after five attempts. Administrators can retry after correcting mail configuration. Alerts never reserve stock.

Carousel artwork uses a 16:5 frame. Use a 1920 × 600 image to fill it without cropping.

CI validates PRs and main without publishing releases. Push a version tag after merging to run the release workflow; it repeats validation and publishes `RELEASE_NOTES.md` only after success. Production deployment and production migrations remain separate operations.


## Interactive admin editors

Category, brand and product add/edit pages use Interactive Auto within their existing server-authorized admin layouts. A first visit can use server interactivity, with WebAssembly on later visits after the client bundle is cached. Storefront landing, catalog and detail pages remain static SSR.

The three editors share live SEO previews and character guidance, stateful image uploads and protected backend contracts. Admin APIs under `/api/admin/categories`, `/api/admin/brands` and `/api/admin/products` require the Admin role, current database-backed session validation and antiforgery tokens for mutations. Meta title/description guidance remains 60/155 characters; stored-field limits remain 100/300.

Static admin grids use sort links that preserve filters and sort before pagination. Notifications use a shared dismiss behavior. Browser checks remain private development tools; no browser-test dependencies or steps are added to the project or CI.


### Product workspace and content (v1.2)

Create product details as a hidden draft, then open **Variants & stock**. Add attributes, type custom values or copy suggestions, map the existing variant, and save the configuration. Preview before generating missing combinations (maximum 100). New combinations are inactive and have no price or stock. Enter variant prices, identifiers and active/default state explicitly; use **Adjust stock** with a reason to record inventory changes. Finally publish from Details. Product-detail saves never change variant prices or inventory.

The workspace uses product revisions to reject stale edits and existing inventory reservations to protect stock adjustments. IDs remain stable through option changes. Referenced values must be unmapped before removal; archived combinations retain their configuration and order history.

Product descriptions and brand/category introductions and buyer guides use a rich-text toolbar for headings, emphasis, lists, links, images and tables. The required product description is available immediately when creating a product and on both existing product tabs. Existing Markdown is displayed as formatted content without changing stored source until edited. Public content is sanitized. Introductions appear above the product grid; buyer guides appear below it. Meta title/description affect browser/search and sharing metadata, while the OG image affects sharing previews. Google may choose a different search snippet.

A brand’s **Brief description** is a short plain-text summary. It appears below the brand heading when the custom introduction is blank, and supplies the default SEO description when no custom meta description is set. A custom introduction changes the visible heading text; a custom meta description changes only search/sharing metadata.

Drop photos anywhere inside the dashed upload area or browse. Product galleries support dragging thumbnails to reorder; the first image is the cover. Arrow buttons provide the same ordering controls for keyboard and touch users. Upload limits remain ten files per batch and 10 MB per product image; brand logos are limited to 5 MB.

See [v1.2 migration and validation evidence](docs/validation.md#v120-product-owned-variants-and-admin-workflows) and [release notes](RELEASE_NOTES.md) before upgrading. Browser checks remain private working tools, with no repository dependency or CI step.


## Neon / S3 uploads

Configure the S3 endpoint, bucket, public base URL and server-only AWS credentials described in [media storage and migration](docs/media-storage.md). Uploads use `AWSSDK.S3`; changing to AWS S3 later requires configuration and an object/URL migration, with no adapter rewrite. Public shopping remains static SSR.


## Delivery rate rules

Configure district and optional thana rules at `/admin/settings/delivery`. A thana rule takes priority over a district rule; unmatched addresses use the default delivery fee. Fees of zero mean free delivery. When no location rules exist, the hub settings apply, including the city/thana-only switch. Duplicate scopes, unknown checkout locations and invalid fees are rejected. The same policy calculates checkout and saved order fees. Free-delivery thresholds and eligible coupons still apply. Settings changes refresh cached public summaries and catalog shipping prices; existing orders retain their saved charges.

## Steadfast fulfillment

Use `https://www.jasinternational.com.bd/api/webhooks/steadfast` as the production callback URL. Configure the same bearer token in Steadfast and **Admin → Settings → Courier & Fraud APIs**. The app matches a parcel by consignment ID, tracking code, then invoice. It ignores conflicting parcel details and account notifications.

| Steadfast update | Website behavior |
| --- | --- |
| In review | Preparing (`Processing`) |
| Pending, Unassigned, Pending / Unassigned, picked up, sorting, in transit, out for delivery | Dispatched (`InTransit`) |
| Tracking update without a status | Dispatched unless the message is an exact In Review label |
| Hold, partial delivery, delivery or cancellation awaiting approval | Dispatched with a timeline entry for review. Stock stays reserved. |
| Delivered | Deduct stock and record the remaining order balance as COD collected. |
| Cancelled or returned | Cancel the order and release reserved stock. Review any advance for a refund. |
| Unknown status, cancel request or return request | Record the event without changing fulfillment. |

A payment awaiting verification or an unmet advance blocks dispatch and delivery. Resolve the hold and replay the update or change the status manually. Missed events are not polled. A webhook response with `applied: true` can mean just a timeline entry. Check `orderStatus`, the message and the admin timeline. Duplicate callbacks do not repeat stock or payment changes. Delivered and cancelled orders cannot be reopened by a webhook.

### Visitor journeys and customer order tools

Admin order details include the public GUID receipt link (anyone with it can see receipt/delivery information), delivery-contact corrections before dispatch, and editable customer email templates. Address corrections clone the address for that order, preserve its saved prices, and add a timeline entry. Emails use the saved customer address, require review/send, and are logged only after provider acceptance; no inbox delivery guarantee is implied.

Open `/admin/visitors` and click a recent activity row to inspect a browser's retained sessions. New events include cart IDs (current contents are read from the cart tables on admin page load), checkout attempts, safe validation categories, clicked outbound domains and server-confirmed order placement. Heartbeats update page elapsed duration without adding page views. Order details link to `/admin/visitors/order/{id}` using the exact recorded placement or the saved order account. Signed-in journeys at `/admin/visitors/user/{id}` combine only events saved under that authenticated account ID across browsers, including current carts. Anonymous browser history stays separate on shared devices. Account IDs come from server authentication, never from submitted analytics data. Sessions use both browser and session IDs, never shared IP; cleared cookies, device changes, opt-out, blockers and dropped in-memory queue events can leave gaps. A missing completion is a possible drop-off, not proof of its cause. External browsing, keystrokes and private checkout form values are not recorded. Old sessions contain only the data previously captured.

`VisitorTrackingRetentionService` deletes only expired `VisitorLogs` in bounded batches every six hours (90 days by default). Configure `Analytics:RetentionDays` / environment `Analytics__RetentionDays` (7–365). Orders/payments are unaffected. “All time” analytics covers retained records. Run migrations before starting the upgraded app; startup already applies them.

Visitor tracking stores only nullable `CartId`, without copying cart contents. Admin cart views read current items on each request; signed-in customers use their active account cart. Deleted or converted carts show their state. Cart cleanup is unchanged, so removed cart IDs can remain as unavailable references until analytics retention expires.
