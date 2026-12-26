# Estate Agency Listings Plug (`agency-listings`)

`agency-listings` (`src/AgencyListings`, class `ListingsPlug`) captures daily asking-price snapshots from 8 real-estate agency websites across the UAE (`Market.Emirates`) and Greece (`Market.Greece`). It reads XML sitemaps, crawls individual listing pages at a fixed pace with resumable per-day checkpoints, normalizes property attributes, and writes `listings.csv`.

## Configuration

- **Binary:** `agency-listings`
- **Allowed hosts:** `providentestate.com`, `nasluxury.com`, `www.moonstayad.com`, `skoreal.gr`, `invista.gr`, `www.kentriki.gr`, `barnes-greece.com`, `grecahouse.com`

| Setting | Required | Default | Description |
| :--- | :--- | :--- | :--- |
| `site` | Yes | — | One of `provident`, `nas-luxury`, `moonstay`, `skoreal`, `invista`, `kentriki`, `barnes`, `greca-house`. |
| `sitemap` | No | Site default | Optional sitemap URL override (used in tests). |

## Markets and Output Schemas (`Listing.cs`)

Each site belongs to a `Market` that defines the day-boundary timezone offset, area unit, currency column, and CSV header. Shared home attributes (`floor`, `year_built`, `renovation_year`, `energy_class`, `furnishing`, `heating`, `heating_system`, `orientation`, `position`) remain empty when an agency does not publish them.

### `Market.Emirates` (UTC+4, `sqft`, `price_aed`)

26 columns:
`date`, `listing_id`, `purpose`, `property_type`, `city`, `area`, `building`, `bedrooms`, `bathrooms`, `size_sqft`, `price_aed`, `price_aed_sqft`, `rental_period`, `completion`, `permit`, `floor`, `year_built`, `renovation_year`, `energy_class`, `furnishing`, `heating`, `heating_system`, `orientation`, `position`, `balcony_sqft`, `url`

### `Market.Greece` (UTC+2 fixed year-round, `sqm`, `price_eur`)

25 columns:
`date`, `listing_id`, `purpose`, `property_type`, `region`, `area`, `neighbourhood`, `bedrooms`, `bathrooms`, `size_sqm`, `price_eur`, `price_eur_sqm`, `rental_period`, `condition`, `floor`, `year_built`, `renovation_year`, `energy_class`, `furnishing`, `heating`, `heating_system`, `orientation`, `position`, `balcony_sqm`, `url`

### Price and Rate Rules

- `Price`: Values `<= 1` are normalized to `null` (empty string in CSV) so "price on request" and placeholder `1` prices are treated as unpriced.
- `Rate` (`price_aed_sqft` / `price_eur_sqm`): Computed as `Math.Round(Price / Size, 2, MidpointRounding.AwayFromZero)` when `Price` is present and `Size > 0`.

## Crawl Lifecycle, Checkpointing, and Guardrails (`ListingsPlug.cs`)

1. **Daily deduplication (`ListingsCursor`):**
   - Computes `day` in the site's market clock (`yyyy-MM-dd`).
   - If the stored cursor (`{ "day": "...", "listings": N }`) already has `last.Day >= day`, returns `status: "nothing"` immediately.

2. **Pacing and sitemap traversal (`PagesAsync`):**
   - Calls `http.Slow(TimeSpan.FromSeconds(2))` to enforce at least 2 seconds between HTTP requests.
   - Traverses XML sitemaps and nested `sitemapindex` documents breadth-first (capped at `50` sitemap files, DTD processing prohibited, `XmlResolver = null`), reading only `<loc>` elements in the sitemap's own XML namespace (ignoring image `<loc>` tags).
   - Filters URLs through `IAgencySite.IsListing(Uri)` and deduplicates by `AbsoluteUri`.
   - Fails if `0` listings are found or if `pages.Count < last.Listings / 2` (sitemap truncation guard).

3. **Resumable per-day progress (`StateDir/<site>-<day>.tsv`):**
   - Deletes older `<site>-*.tsv` files in `StateDir`.
   - Loads completed entries from today's TSV log (`<url>\t<csv-line|gone|unread>\t`). Valid CSV rows with the expected column count and `gone` entries are skipped; `unread` entries, truncated lines, or rows from an older schema are retried.
   - For each remaining URL, fetches `site.Page(url)` and parses it with `site.Read(html, address)`:
     - HTTP `404` or `410`, or `listing.Closed == true`, is logged as `gone` and excluded from `listings.csv`.
     - `Read` returning `null` is logged as `unread`.
     - Any other `HttpStatusException` (such as `403` or `429`) aborts the run immediately as `status: "failed"`, preserving completed progress in the TSV file for the next run.

4. **Site-change detection (`EarlyCheck` and `Check`):**
   - Runs at `50` crawled pages (`EarlyCheck`) and again after all pages finish (`Check`):
     - Fails if `unread > pages * 0.1` (more than 10% of pages failed to parse).
     - Fails if `0` readable listings remain.
     - Fails if fewer than `50%` (`0.5`) of readable listings include a price.

5. **Output:**
   - Deduplicates output CSV lines in ordinal order, writes `OutDir/listings.csv`, and returns `status: "ready"` with `ListingsCursor { Day = day, Listings = pages.Count }`. If any pages were `unread` (within the 10% threshold), reports the count in `PlugReply.Message`.

## HTML Extraction and Normalization (`PageText`, `HomeWords`)

- **`PageText` (`Listing.cs`):** Strips `<script>`, `<style>`, `<noscript>`, `<svg>`, `<template>` blocks and HTML comments, splits on tags, HTML-decodes entities, and collapses whitespace into an ordered list of visible text tokens. Provides `Find`, `After`, `Back`, `Number` (comma thousands, dot decimal), and `GreekNumber` (dot thousands when grouped in threes or paired with a comma decimal, e.g. `1.854,40` and `399.000 €`).
- **`HomeWords` (`HomeWords.cs`):** Normalizes home attributes across agencies using word-start matching (so `"oil"` does not match `"Fan coil"` or `"Boiler"`). Unrecognized values are preserved verbatim.
  - **Heating (`heating`):** `Gas`, `Heat pump`, `Air conditioning`, `Oil` (`petrol`/`oil`), `Electric` (`electric`/`thermal accumulator`).
  - **Heating system (`heating_system`):** `Underfloor`, `Individual`, `Autonomous`, `Central` (or empty if unspecified).
  - **Orientation (`orientation`):** `North`, `North-East`, `East`, `South-East` (including `East-Meridian`), `South` (including `Meridian`), `South-West` (including `West-Meridian`), `West`, `North-West`.
  - **Position (`position`):** `Corner`, `Through` (`through-apartment`/`side to side`), `Front` (`on the facade`/`front facing`), checked in priority order so a corner front-facing home records `Corner`.

## Supported Agency Adapters

| Site (`setting: site`) | Market | Default Sitemap | Listing URL Filter | Adapter-Specific Behavior |
| :--- | :--- | :--- | :--- | :--- |
| `provident` | Emirates | `https://providentestate.com/property_sitemap.xml` | `/buy/...` or `/let/...` (at least 2 path segments, no query) | Reads `"Key Information"` section; extracts `Studio` as `0` bedrooms, AED price, DLD permit (digits only), and building/area/city hierarchy. |
| `nas-luxury` | Emirates | `https://nasluxury.com/property-sitemap.xml` | `/property/...` (excludes `/ar/`, `/ru/`, `/zh-hans/`, no query) | Reads visible details instead of JSON-LD (which uses USD); accepts only AED prices; defaults rental period to `Yearly`; detects `Off-plan` from status. |
| `moonstay` | Emirates | `https://www.moonstayad.com/sitemap.xml` | `/properties/...-(m[sl]-[0-9]+)$` (numbered listings only) | Uppercases ID from URL slug; detects `Monthly` vs `Yearly` rent and `Off-plan` (`Starting`); extracts numeric Madhmoun permit before `#`. |
| `skoreal` | Greece | `https://skoreal.gr/sitemap.xml` | `^/property/[0-9]+$` (no query) | Rewrites sitemap URLs to `/en/property/<id>`; uses `GreekNumber`; takes the last `€` price before property code (for reduced prices); transliterates Greek energy class letters (`ΑΒΓΔΕΖΗ` -> `ABCDEFG`). |
| `invista` | Greece | `https://invista.gr/sitemap.xml` | `^/[0-9]+/` with query `?locale=en_US` | Stops detail scanning at `Description` or `Approximate location` to avoid similar-property blocks; parses `Area / Neighbourhood` and `County`. |
| `kentriki` | Greece | `https://www.kentriki.gr/sitemap.xml` | `^/properties/[^/]+/[0-9]+[-_]` (no query) | Returns empty `url` (`Link` returns `""`) because page URLs contain employee names; appends 6-char SHA-256 hash of final path segment to `listing_id` to separate units in the same project; reads `Category` from JSON-LD breadcrumb position 3; detects `Daily`, `Weekly`, or `Monthly` rent. |
| `barnes` | Greece | `https://barnes-greece.com/sitemap.xml` | `/properties/buy/<slug>` or `/properties/rent/<slug>` (3 segments, no query) | Marks listings with `Sold` or `Rented` badges as `Closed = true` (`gone`); extracts region/area from title suffix `| <area>, <region>` and `LOCATION`; uses `PLOT AREA` for `Plot` type or missing `BUILDING AREA`. |
| `greca-house` | Greece | `https://grecahouse.com/sitemap.xml` | `^/en/properties/[0-9]+-` (no query) | Detects rentals via `/month` price suffix or `-rent-` URL segment; maps the site's `Orientation` specification field to `position`; accepts `Yes` or `✓` for `Furnished`. |
