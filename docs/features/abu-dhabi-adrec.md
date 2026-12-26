# Abu Dhabi Real Estate Centre Plug (`abudhabi-adrec`)

`abudhabi-adrec` (`src/AbuDhabiAdrec`, class `AdrecPlug`) fetches historical property sales and quarterly residential rent averages from the Abu Dhabi Real Estate Centre (ADREC) market intelligence API, validates completeness, and delivers changed days in a single run.

## Configuration

- **Binary:** `abudhabi-adrec`
- **Allowed hosts:** `marketintel-api.quanta.ae`

| Setting | Required | Default | Description |
| :--- | :--- | :--- | :--- |
| `dataset` | Yes | — | Either `sales` or `rents`. |
| `clientKey` | Yes | — | Base64-encoded Basic credentials sent to `/auth/clients/token`. Supplied via `sources.env` in `fbmcp-w`. |
| `api` | No | `https://marketintel-api.quanta.ae` | Base API URL override (used in tests). |

## Authentication (`TokenAsync`)

Before fetching either dataset, `AdrecPlug` requests a bearer token:

- `POST /auth/clients/token`
- `Authorization: Basic <clientKey>`
- `Content-Type: application/x-www-form-urlencoded` with body `grant_type=client_credentials`
- Reads the bearer token from JSON property `access_token`, `token`, or `accessToken`.
- ADREC returns HTTP `500` (rather than `401`) for an unrecognized client key; `TokenAsync` surfaces any non-success status as a `PlugException` indicating the key was refused or the service is unavailable.

Subsequent requests attach `Authorization: Bearer <token>`.

## Datasets

### `sales`

- **Date window:** `2019-01-01` through today in UTC+4 (`fromDate=2019-01-01&toDate=<yyyy-MM-dd>&saleApplicationType=all&municipality=all&language=en`).
- **Count bracketing:** Calls `GET /adrec/recent-sales?<range>&page=0&size=1` and reads `totalElements` both before and after downloading the CSV export.
- **Export download:** Streams `GET /adrec/recent-sales/export-csv?<range>` with `Accept: text/csv` to `OutDir/recent-sales.csv`.
- **Completeness check:** Verifies that the parsed record count lies within `[min(before, after), max(before, after)]` (allowing for new sales arriving during the export while catching truncated downloads).
- **Column mapping and normalization (14 source columns + `copy`):**

| Source CSV Header | Output Column | Notes |
| :--- | :--- | :--- |
| `Sale Application Date` | `date` | Day key (`yyyy-MM-dd`) |
| `Asset Class` | `asset_class` | |
| `Property Type` | `property_type` | |
| `Property Layout` | `layout` | |
| `Sale Application Type` | `application_type` | |
| `Sale Sequence` | `sale_sequence` | |
| `District` | `district` | |
| `Community` | `community` | |
| `Project Name` | `project` | |
| `Property Sale Price (AED)` | `price_aed` | |
| `Rate (AED per SQM)` | `rate_aed_sqm` | Rounded to 2 decimal places (`AwayFromZero`) |
| `Property Sold Area (SQM)` | `sold_area_sqm` | |
| `Land Plot Ground Area (SQM)` | `plot_area_sqm` | |
| `Property Sold Share` | `sold_share` | |
| *(generated)* | `copy` | Added via `DayFeed` (`numberCopies: true`) as `1, 2, ...` for identical sales on the same day |

### `rents`

- **Endpoint:** `GET /adrec/resi-rent-prices-by-period?propertyType=all&propertyLayout=all&district=all&statisticTimeAggregation=quarterly&municipality=all&language=en`
- **Download:** Saved to `OutDir/rent-averages.json`.
- **Parsing and normalization:** Expects a JSON array of objects containing all 6 required fields; `null` values become empty strings, `rolling_average` is rounded to 2 decimal places (`AwayFromZero`), and `end_of_period` is normalized as the `yyyy-MM-dd` day key.

| Source JSON Field | Output Column |
| :--- | :--- |
| `end_of_period` | `end_of_period` |
| `municipality` | `municipality` |
| `district` | `district` |
| `property_type` | `property_type` |
| `property_layout` | `layout` |
| `rolling_average` | `average_rent_aed` |

`rents` does not append a `copy` column (`numberCopies: false`).

## Incremental Output and Originals

- Rows are indexed in a temporary `DayStore` under `OutDir/days` (removed when `fbmcp-w` cleans up `OutDir` after the run).
- `DayFeed.CheckTotal` rejects empty responses or drops below `90%` of the previous run's total.
- `DayFeed.Write` runs with `maxRows = long.MaxValue` so all changed days are emitted in one run across `rows-0001.csv`, `rows-0002.csv`, etc.
- If no days changed (`result.Rows == 0`), the plug returns `status: "nothing"` with the updated cursor.
- Otherwise, it compresses the raw downloaded file with `GZipStream` (`CompressionLevel.Optimal`) to `recent-sales.csv.gz` or `rent-averages.json.gz`, includes it in `PlugReply.Originals`, and returns `status: "ready"`.
