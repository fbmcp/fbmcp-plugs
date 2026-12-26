# SDK and Protocol (`Fbmcp.Plugs.Sdk`)

`Fbmcp.Plugs.Sdk` (`src/Fbmcp.Plugs.Sdk`) is the shared library used by every plug in `fbmcp-plugs`. It defines the stdin/stdout JSON protocol, the host-restricted HTTP client, CSV reading and writing helpers, and disk-backed incremental day delivery.

## Protocol v1 (`Protocol.cs`)

Each plug is a short-lived console process invoked by `fbmcp-w`. The host writes a single UTF-8 JSON `PlugRequest` to `stdin` and reads a single UTF-8 JSON `PlugReply` from `stdout`. Serialization uses `System.Text.Json` source generation (`SdkJson`) with `camelCase` property names and `WhenWritingNull` omission.

### Request (`PlugRequest`)

| Field | Type | Description |
| :--- | :--- | :--- |
| `protocol` | `int` | Protocol version. `PlugHost.RunAsync` requires `1`. |
| `workflow` | `string` | Workflow identifier from `fbmcp-w`. |
| `settings` | `object?` | String key-value map of plug-specific settings. Empty values are treated as missing by `Setting(name)` and `Required(name)`. |
| `cursor` | `string?` | Opaque cursor string returned by the previous run, or `null` on the first run. |
| `outDir` | `string` | Directory where the plug writes output CSV files and optional original archives. |
| `stateDir` | `string` | Persistent working directory for caches, intermediate day files, or crawl progress. |
| `allowedHosts` | `string[]?` | Case-insensitive allowlist of `host` (or `host:port`) authorities the plug is permitted to contact. |
| `proxy` | `string?` | Optional HTTP/HTTPS proxy URI. |
| `proxyAuthorization` | `string?` | Optional `Basic <base64>` proxy authorization header value. |

### Reply (`PlugReply`)

| Field | Type | Description |
| :--- | :--- | :--- |
| `status` | `string` | One of `"ready"`, `"more"`, `"nothing"`, or `"failed"`. |
| `files` | `string[]` | Output CSV file paths relative to `outDir`. |
| `rows` | `long` | Total data rows across `files` (excluding CSV headers). |
| `originals` | `string[]` | Optional raw source archive paths relative to `outDir` for backup by `fbmcp-w`. |
| `cursor` | `string?` | Updated opaque cursor string to persist for the next run. |
| `message` | `string?` | Optional status detail or sanitized error message. Must never contain secrets or signed query strings. |
| `requests` | `int` | Total HTTP requests sent through `PlugHttp` during the run. |
| `bytes` | `long` | Total compressed response bytes received through `PlugHttp` during the run. |

### Process Host (`PlugHost`)

- `PlugHost.MainAsync` hooks `Console.CancelKeyPress` to cancel the run token, deserializes `PlugRequest` from `stdin`, delegates to `PlugHost.RunAsync`, writes the serialized `PlugReply` to `stdout`, and exits with code `0`.
- `PlugHost.RunAsync` validates `request.Protocol == 1`, ensures `OutDir` and `StateDir` exist, constructs `PlugHttp`, executes the plug callback, and stamps `Requests` and `Bytes` onto the reply.
- Expected failures (`PlugException`, `HttpStatusException`, `UriFormatException`, `IOException`, `UnauthorizedAccessException`, `InvalidDataException`, `JsonException`, `OperationCanceledException`) are caught and converted into a `status: "failed"` reply with `ex.Message`.

## Network Client (`PlugHttp.cs`)

All network I/O goes through `PlugHttp`, which wraps a single `HttpClient` backed by `SocketsHttpHandler`:

- **Transport defaults:** `User-Agent: data-reader/1.0`, `AllowAutoRedirect = false`, `AutomaticDecompression = DecompressionMethods.None`, shared `CookieContainer`, 30-second `ConnectTimeout`, and `Timeout.InfiniteTimeSpan` (replaced by a per-read stall timer).
- **HTTPS and host allowlist:** Every request and every redirect target (HTTP `301`–`308` with `Location`, up to `5` hops) is validated by `Check(Uri)`. Only `https://` is allowed, except `http://` on loopback hosts for local tests. The target authority must appear in `AllowedHosts`.
- **Credential scoping on redirects:** The optional `prepare` callback (which attaches headers such as `Authorization` or `x-csrf-token`) is invoked only when the current hop's `Authority` matches the starting URL's `Authority`.
- **Proxy support:** When `request.Proxy` is set, `WebProxy` is enabled. If `ProxyAuthorization` is provided, it must begin with `Basic ` followed by valid Base64 `user:password` text.
- **Pacing, retries, and stall detection (`HttpPace`):**
  - Minimum delay between requests: `HttpPace.Between` (default `null`, allowing a plug to call `PlugHttp.Slow(TimeSpan)`).
  - Retries: `HttpPace.Retries` defaults to `2s`, `10s`, `60s`. Retries trigger on HTTP `429`, HTTP `5xx`, and transient `HttpRequestException`, `IOException`, `InvalidDataException`, or stall-induced `OperationCanceledException`.
  - If a `429` or `5xx` response includes a `Retry-After` delta longer than the scheduled backoff, `PlugHttp` honors it up to a 10-minute cap.
  - Per-read stall timeout: `HttpPace.Stall` defaults to `5` minutes and resets whenever bytes arrive through `CountingStream`.
  - `Content-Length` check: if the server declares a `Content-Length`, receiving a different compressed byte count throws an `IOException` and triggers retry handling.
- **Download methods:**
  - `TextAsync(url, ct, prepare)`: sends `Accept-Encoding: gzip`, decompresses `gzip` responses on the fly, enforces a `32 MB` uncompressed limit, and returns UTF-8 text.
  - `FileAsync(url, path, ct, prepare)`: streams bytes verbatim to `<path>.partial` (1 MB copy buffer) and atomically renames to `<path>` via `File.Move(..., overwrite: true)` only after the download completes.
- **URL sanitization:** `PlugHttp.Name(Uri)` returns `url.GetLeftPart(UriPartial.Path)`, stripping query strings so signed URLs are excluded from error messages.

## CSV Helpers (`Csv.cs`)

- **`CsvReader`**: 64 KB char-buffered reader supporting RFC-style quoted fields, doubled `""` quotes, embedded line breaks inside quotes, and skipping empty lines. Throws `PlugException` if EOF is reached inside an open quote.
- **`CsvLine.Of`**: Trims each cell, replaces `\r\n`, `\n`, and `\r` with spaces so every output record is a single line, and wraps cells containing `,`, `"`, `\r`, or `\n` in quotes with doubled internal quotes.
- **`CsvColumns`**: Indexes a header row (trimming whitespace and stripping a leading UTF-8 BOM `\uFEFF`), throws `PlugException` if any expected column is missing, and validates in `Pick` that every data row has the exact header column count.

## Incremental Day Feed (`DayFeed.cs`)

`DayStore`, `DayFeed`, and `FeedCursor` convert full-history source files of arbitrary row order into deterministic, day-by-day incremental CSV deliveries.

### `FeedCursor`

Serialized to JSON in `PlugReply.Cursor`:

- `version`: Optional source publication identifier.
- `total`: Total record count of the last accepted source file.
- `next`: Next `yyyy-MM-dd` day to resume from when a run stopped at `maxRows`, or `null` when caught up.
- `days`: `SortedDictionary<string, string>` mapping each delivered day (`yyyy-MM-dd`, or `""` for dateless rows) to its 16-character lowercase hex hash (first 8 bytes of SHA-256 over the day's sorted lines).

### `DayStore`

- Partitions incoming rows into month files (`yyyy-MM.rows`, or `none.rows` for empty dates) under a working directory, writing `<day>\u001f<csv-line>\n` and flushing to disk every `32,000,000` buffered characters.
- `DayStore.DayOf(value, what)` validates that a date field is either empty (`""`) or starts with a valid `yyyy-MM-dd` prefix; any other format throws `PlugException`.
- `Days(from)` loads one month file at a time in ordinal order (`none.rows` before dated months), filters days `>= from`, sorts each day's lines in ordinal order, and yields whole days.

### `DayFeed`

- `CheckTotal(last, total, what)` rejects empty files (`total == 0`) and files that shrank below `90%` (`0.9`) of `last.Total`.
- `Write(...)` iterates days from `last?.Next ?? ""`:
  - Computes the 8-byte SHA-256 hex digest of the day's sorted lines and skips days whose hash matches `last.Days[day]`.
  - Never splits a single day across runs. When adding the next day would exceed `maxRows` (default `100,000`) and at least one row has already been written, it stops and sets `Cursor.Next = day`.
  - Writes output files named `rows-0001.csv`, `rows-0002.csv`, etc. under `outDir`, rolling to a new file every `100,000` rows.
  - When `numberCopies` is `true`, appends a `copy` column (`1`, `2`, ...) to disambiguate identical rows within the same day.
  - Days that disappear from a later source file are left untouched in `Cursor.Days`.
