# SEO improvements from the codebase

Improve Google discovery and product understanding through stronger catalog navigation, correct pagination signals, richer product structured data, and accurate Merchant Center data.

## Status: Completed

- [x] **Self-referencing pagination canonicals and consistent previous/next links**
  - Implemented across [Products.razor](../JASIntWeb/Components/Pages/Products.razor), [Brand.razor](../JASIntWeb/Components/Pages/Brand.razor), and [CollectionLanding.razor](../JASIntWeb/Components/Pages/Collections/CollectionLanding.razor).
  - Unfiltered paginated URLs (`?page=2`, `?page=3`, …) emit self-referencing canonicals, clean page-1 links (no `?page=1`), and `PrevUrl`/`NextUrl`; filtered/search `noindex` pages suppress `PrevUrl`/`NextUrl`.
- [x] **Useful internal links from catalog, brand, category, guide, and product pages**
  - Shared matching helpers in [CatalogService.cs](../JASIntWeb/Services/CatalogService.cs) (`GetProductInternalLinksAsync`, `GetRelevantGuidesAsync`, `GetGuideRelatedProductsAsync`).
  - Product pages link to same-brand products, similar-budget alternatives, related category items, and relevant buying guides in [ProductDetails.razor](../JASIntWeb/Components/Pages/ProductDetails.razor).
  - Catalog/category pages link to explore categories, indexable `/brand/{slug}` pages, and relevant buying guides in [Products.razor](../JASIntWeb/Components/Pages/Products.razor).
  - Brand pages link to brand categories, other brands, and relevant buying guides in [Brand.razor](../JASIntWeb/Components/Pages/Brand.razor).
  - Guide pages link to recommended products and `/products` in [GuideDetails.razor](../JASIntWeb/Components/Pages/GuideDetails.razor).
- [x] **Product and ProductGroup structured data for variants, prices, availability, identifiers, and reviews**
  - [JsonLdBuilder.cs](../JASIntWeb/Services/Seo/JsonLdBuilder.cs) emits `Product` (single-variant) and `ProductGroup` with `productGroupID`, `variesBy`, `hasVariant`, shared brand/ratings/reviews, `handlingTime`, `transitTime`, return policy, and campaign `validFrom`/`priceValidUntil`.
  - [ProductDetails.razor](../JASIntWeb/Components/Pages/ProductDetails.razor) aligns normalized SKU, `?variant=` URLs, per-variant images/prices/stock/shipping, and valid GS1 GTINs with the feed, alongside factual `FAQPage` JSON-LD ([ProductFaqBuilder.cs](../JASIntWeb/Services/Seo/ProductFaqBuilder.cs)).
- [x] **Google Merchant feed aligned with product pages**
  - [MetaFeedEndpoints.cs](../JASIntWeb/Endpoints/MetaFeedEndpoints.cs) extracts `BuildGoogleMerchantItem` and `FormatSalePriceEffectiveDate` with `item_group_id`, `canonical_link`, `link`, `additional_image_link`, `color`/`size`/`material`, free-delivery-aware nationwide shipping via `OrderAdvancePolicy.DeliveryCharge`, `sale_price_effective_date`, handling/transit times, and aligned brand/GTIN/`identifier_exists` rules.
  - [ProductIdentifierHelper.cs](../JASIntWeb/Services/Seo/ProductIdentifierHelper.cs) validates GS1 GTIN check digits and excludes store-generated restricted-circulation EAN-8 barcodes (such as `000xxxxx`).
- [x] **Automated checks for implemented SEO output**
  - [SeoSuiteTests.cs](../tests/JASIntWeb.Tests.Seo/SeoSuiteTests.cs) covers `Product`, `ProductGroup`, `handlingTime`, `FAQPage`, `ProductIdentifierHelper`, and pagination canonicals.
  - [MetaAdsAndFeedRemediationTests.cs](../tests/JASIntWeb.Tests.Unit/MetaAdsAndFeedRemediationTests.cs) covers `BuildGoogleMerchantItem` and `FormatSalePriceEffectiveDate`.

## Decisions (resolved open questions)

- **Scope:** Apply internal linking, pagination, `ProductGroup`/`Product` schema, FAQ schema, and feed alignment across the **entire catalog** (not just Realme Buds Wireless 5 ANC).
- **Identifiers:** Never fabricate GTINs/MPNs or publish internal store-generated `000xxxxx` EAN-8 barcodes as global GTINs. Only emit `gtin` when `ProductVariant.Barcode` passes GS1 check-digit and non-restricted prefix validation; emit `identifier_exists=false` (and omit `<g:brand>`) only for genuinely unbranded/own-brand items without a valid GTIN/MPN, and omit `identifier_exists` for branded items until real packaging GTINs are entered in Admin.
