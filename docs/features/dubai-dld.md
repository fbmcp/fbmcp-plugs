# Dubai Land Department Plug (`dubai-dld`)

`dubai-dld` (`src/DubaiDld`, class `DubaiPlug`) downloads open real-estate datasets published by the Dubai Land Department on `data.dubai`, verifies file completeness, sorts records by date on disk, and delivers changed days in bounded chunks.

## Configuration

- **Binary:** `dubai-dld`
- **Allowed hosts:** `data.dubai`, `cdn.data.dubai`

| Setting | Required | Default | Description |
| :--- | :--- | :--- | :--- |
| `dataset` | Yes | — | One of `transactions`, `rents`, `buildings`, `price-index`. |
| `maxRows` | No | `100000` | Positive integer row budget per run (`DayFeed.DefaultMaxRows`). A single day is never split across runs. |
| `site` | No | `https://data.dubai` | Base URL override (used in tests). |

## Supported Datasets (`Datasets.cs`)

Each dataset strips the `_en` suffix from English column names in the output CSV header and omits Arabic twin columns and `load_timestamp`.

### `transactions` (Dataset ID `470061`)

- **Date column:** `instance_date`
- **Output columns (27):** `transaction_id`, `instance_date`, `trans_group`, `procedure_name`, `actual_worth`, `meter_sale_price`, `procedure_area`, `property_type`, `property_sub_type`, `property_usage`, `reg_type`, `rooms`, `area_id`, `area_name`, `building_name`, `project_name`, `project_number`, `master_project`, `nearest_landmark`, `nearest_mall`, `nearest_metro`, `has_parking`, `rent_value`, `meter_rent_price`, `no_of_parties_role_1`, `no_of_parties_role_2`, `no_of_parties_role_3`

### `rents` (Dataset ID `468586`)

- **Date column:** `contract_start_date`
- **Output columns (23):** `contract_id`, `line_number`, `contract_start_date`, `contract_end_date`, `contract_reg_type`, `annual_amount`, `contract_amount`, `actual_area`, `no_of_prop`, `ejari_bus_property_type`, `ejari_property_type`, `ejari_property_sub_type`, `property_usage`, `tenant_type`, `is_free_hold`, `area_id`, `area_name`, `project_name`, `project_number`, `master_project`, `nearest_landmark`, `nearest_mall`, `nearest_metro`

### `buildings` (Dataset ID `459613`)

- **Date column:** `creation_date`
- **Output columns (35):** `property_id`, `creation_date`, `parent_property_id`, `parcel_id`, `building_number`, `property_type`, `property_sub_type`, `land_type`, `land_number`, `land_sub_number`, `area_id`, `area_name`, `project_id`, `project_name`, `master_project_id`, `master_project`, `zone_id`, `actual_area`, `built_up_area`, `common_area`, `actual_common_area`, `floors`, `bld_levels`, `rooms`, `rooms`, `flats`, `offices`, `shops`, `car_parks`, `elevators`, `swimming_pools`, `is_free_hold`, `is_lease_hold`, `is_registered`, `pre_registration_number`

  *(Note: both source columns `rooms` and `rooms_en` map to `rooms` after stripping `_en`.)*

### `price-index` (Dataset ID `468732`)

- **Date column:** `first_date_of_month`
- **Output columns (19):** `first_date_of_month`, `all_monthly_index`, `all_quarterly_index`, `all_yearly_index`, `all_monthly_price_index`, `all_quarterly_price_index`, `all_yearly_price_index`, `flat_monthly_index`, `flat_quarterly_index`, `flat_yearly_index`, `flat_monthly_price_index`, `flat_quarterly_price_index`, `flat_yearly_price_index`, `villa_monthly_index`, `villa_quarterly_index`, `villa_yearly_index`, `villa_monthly_price_index`, `villa_quarterly_price_index`, `villa_yearly_price_index`

## Execution Flow (`DubaiPlug.cs`)

1. **Discover current publication (`ListAsync`):**
   - Fetches `/en/l/<datasetId>` and extracts the guest CSRF token matching `authToken = '<4-64 alphanumeric chars>'`.
   - Paginates `/o/dda/data-services/dataset-download?datasetId=<id>&page=<n>&pageSize=20&sortDir=desc` (up to `100` pages) sending `x-csrf-token`.
   - Filters entries where `file_extension == "csv"`, validates filenames against `^(?<set>[A-Za-z0-9_-]+)_(?<part>[0-9]{4})\.csv\.gz$`, picks the newest `set` by ordinal maximum, and verifies contiguous 4-digit part numbering (`0001`, `0002`, ...).
   - Computes a 16-character lowercase hex publication version from the first 8 bytes of SHA-256 over `<name> <unpackedSize>` lines.

2. **Check cursor and clean state:**
   - If `last.Version == version` and `last.Next is null`, deletes all 16-hex-character version directories in `StateDir` and returns `status: "nothing"` with the unchanged cursor.
   - If a newer publication appears while an older one was still mid-handoff (`last.Next != null && last.Version != version`), resets `Next = null` to start from the beginning of the new publication.
   - Deletes any version directories in `StateDir` other than the current `version`.

3. **Download and index (`LoadAsync`):**
   - Working files live under `StateDir/<version>/`. If `StateDir/<version>/complete` already exists, the cached total row count and `StateDir/<version>/days` store are reused without re-downloading.
   - Otherwise, downloads missing `.csv.gz` parts via `PlugHttp.FileAsync`. If a signed download link returns HTTP `403`, `DubaiPlug` calls `ListAsync` once to obtain fresh links (failing if the publication version changed mid-download) and retries that part.
   - Deletes any partial `StateDir/<version>/days` directory, decompresses each `.csv.gz` part through `MeasuredStream`, validates headers and column counts with `CsvColumns`, inserts rows into `DayStore`, and verifies that total decompressed bytes equal the site's declared `file_size`.
   - Flushes `DayStore` and writes the total record count to `StateDir/<version>/complete`.

4. **Chunked delivery and originals backup:**
   - Calls `DayFeed.CheckTotal(last, total, dataset.Name)` to reject empty or shrunken publications (`< 90%` of previous total).
   - Calls `DayFeed.Write(...)` to emit `rows-0001.csv`, `rows-0002.csv`, ... up to `maxRows`.
   - On the first run of a publication (`!goesOn`), copies all raw `.csv.gz` parts into `OutDir` and lists them in `PlugReply.Originals`.
   - Returns `status: "more"` (even when `result.More` is `false`) so `fbmcp-w` schedules an immediate follow-up run, which sees no remaining work, returns `status: "nothing"`, and removes `StateDir/<version>/`.
