# Internal Architecture

`fbmcp-plugs` is a .NET 10 solution (`fbmcp-plugs.slnx`) containing one shared class library (`Fbmcp.Plugs.Sdk`), three executable plug projects (`DubaiDld`, `AbuDhabiAdrec`, `AgencyListings`), one xUnit test project (`Fbmcp.Plugs.Tests`), and a NativeAOT publish script (`scripts/publish.sh`).

## Build Configuration

### Shared Properties (`Directory.Build.props` and `global.json`)

- SDK version: `10.0.100` with `rollForward: latestFeature` (`global.json`).
- Target framework: `net10.0`, `LangVersion` set to `latest`, `Nullable` enabled, `ImplicitUsings` enabled.
- Strict compilation: `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `Deterministic=true`.
- `InvariantGlobalization=true` to avoid ICU dependencies in NativeAOT binaries.
- Package version: `1.0.0`, license `MIT`.

### Executable Plug Properties (`src/Plug.props`)

Every plug `.csproj` imports `../Plug.props`, which configures:
- `OutputType=Exe` and `IsAotCompatible=true`.
- When `-p:PlugsAot=true` is passed:
  - `PublishAot=true`
  - `PlugsRuntimePatch` defaults to `10.0.15` and sets `RuntimeFrameworkVersion`
  - Adds `Microsoft.DotNet.ILCompiler` at `$(PlugsRuntimePatch)`
  - Sets `StripSymbols=true` and `DebugType=none`

Each plug sets its own `AssemblyName` to define the compiled binary name:
- `src/DubaiDld/DubaiDld.csproj` -> `dubai-dld`
- `src/AbuDhabiAdrec/AbuDhabiAdrec.csproj` -> `abudhabi-adrec`
- `src/AgencyListings/AgencyListings.csproj` -> `agency-listings`

## NativeAOT Publishing (`scripts/publish.sh`)

`scripts/publish.sh [output folder]` detects the host OS and CPU architecture via `uname -s` and `uname -m`:
- `Linux-x86_64` -> `linux-x64`
- `Linux-aarch64` -> `linux-arm64`
- `Darwin-arm64` -> `osx-arm64`
- `Darwin-x86_64` -> `osx-x64`

It runs `dotnet publish "src/$project" -c Release -r "$rid" -p:PlugsAot=true -o "$out"` for `DubaiDld`, `AbuDhabiAdrec`, and `AgencyListings`, then removes any `.pdb`, `.dbg`, and `.dSYM` symbol files from the output directory. The default output directory is `artifacts/<rid>`.

## Shared SDK (`src/Fbmcp.Plugs.Sdk`)

`Fbmcp.Plugs.Sdk` has no external NuGet dependencies and provides four modules:

1. **Process Host and Protocol (`Protocol.cs`)**
   - `PlugRequest` and `PlugReply` records serialized with source-generated `SdkJson` (`camelCase`, null properties omitted).
   - `PlugHost.MainAsync` handles `Console.CancelKeyPress` cancellation, reads one JSON `PlugRequest` from `stdin`, delegates to `PlugHost.RunAsync`, catches known failure exceptions into a `status: "failed"` `PlugReply`, writes UTF-8 JSON to `stdout`, and exits with code `0`.
   - `PlugHost.RunAsync` enforces `request.Protocol == 1`, creates `OutDir` and `StateDir`, instantiates `PlugHttp`, runs the plug callback, catches expected exceptions (`PlugException`, `HttpStatusException`, `UriFormatException`, `IOException`, `UnauthorizedAccessException`, `InvalidDataException`, `JsonException`, `OperationCanceledException`), and attaches `http.Requests` and `http.Bytes` to the reply.

2. **Network Client (`PlugHttp.cs`)**
   - Single `HttpClient` backed by `SocketsHttpHandler` (`AllowAutoRedirect = false`, `AutomaticDecompression = DecompressionMethods.None`, `CookieContainer`, 30-second `ConnectTimeout`, infinite `HttpClient.Timeout` replaced by a per-read stall timer).
   - Sends `User-Agent: data-reader/1.0`.
   - Enforces HTTPS (allowing plain HTTP only for loopback hosts during tests) and checks `AllowedHosts` on the initial URL and on every redirect hop (up to 5 redirects).
   - Scopes request-preparation headers (such as `Authorization` or `x-csrf-token`) to the starting `Authority` so credentials are never forwarded across cross-host redirects.
   - Tracks compressed response bytes (`Bytes`) and total HTTP requests (`Requests`), retries HTTP `429` and `5xx` as well as transient I/O/network errors using `HttpPace.Retries` (`2s`, `10s`, `60s` by default), respects `Retry-After` deltas up to 10 minutes, and aborts stalled streams after `HttpPace.Stall` (5 minutes by default).
   - Provides `TextAsync` (gzip-aware, capped at 32 MB uncompressed) and `FileAsync` (atomic write via `.partial` then `File.Move`).

3. **CSV Processing (`Csv.cs`)**
   - `CsvReader`: 64 KB char-buffered parser handling quoted fields, doubled quotes, embedded newlines, empty-line skipping, and failing with `PlugException` on unterminated quotes.
   - `CsvLine.Of`: trims cells, replaces `\r\n`, `\n`, and `\r` with spaces so every output record occupies a single line, and quotes cells containing `,`, `"`, `\r`, or `\n`.
   - `CsvColumns`: maps required column names from a header (stripping UTF-8 BOM `\uFEFF`), fails if any expected column disappears, and enforces exact column counts per row.

4. **Incremental Day Feed (`DayFeed.cs`)**
   - `DayStore`: writes rows to month-sharded `.rows` files (`yyyy-MM.rows`, or `none.rows` for empty dates) using ASCII unit separator `\u001f`, flushing every 32M buffered characters. Reading via `Days(from)` loads one month file at a time, sorts days and lines within each day in ordinal order, and yields whole days.
   - `DayFeed`: validates that total row count did not drop below 90% of the previous run's total (`CheckTotal`), hashes each day's sorted lines with SHA-256 (first 8 bytes, 16 lowercase hex chars), skips unchanged days, batches whole days up to `maxRows` (default `100,000`) into `rows-0001.csv`, `rows-0002.csv`, etc. (100,000 rows per file), optionally appends a `copy` counter column for identical rows within a day, and persists state in `FeedCursor`.

## Plug Architecture

Each plug follows the same entry-point pattern in `Program.cs`:

```csharp
return await PlugHost.MainAsync((request, http, ct) => new <Plug>(request, http[, ...]).FetchAsync(ct)).ConfigureAwait(false);
```

```mermaid
flowchart LR
    stdin["stdin (PlugRequest JSON)"] --> Host["PlugHost.MainAsync / RunAsync"]
    Host --> Http["PlugHttp (Allowlist, HTTPS, Pacing, Retries)"]
    Host --> Plug["Plug Implementation"]
    Plug --> Http
    Plug --> State["StateDir (Working cache / progress)"]
    Plug --> Out["OutDir (CSV outputs & originals)"]
    Plug --> Host
    Host --> stdout["stdout (PlugReply JSON)"]
```

- **`DubaiDld`** (`src/DubaiDld`): Stateful multi-run plug. Downloads gzipped CSV part files for a dataset publication into `StateDir/<version>/`, sorts rows into `DayStore`, hands over changed days in `maxRows` chunks (`status: "more"`), and cleans up version directories on the next run when nothing remains.
- **`AbuDhabiAdrec`** (`src/AbuDhabiAdrec`): Single-run plug. Authenticates via OAuth2 `client_credentials` to obtain a bearer token, downloads the full sales CSV or quarterly rent JSON into `OutDir`, validates completeness, writes changed days via `DayFeed` (with `maxRows = long.MaxValue`), and attaches a `.gz` copy of the raw download in `Originals`.
- **`AgencyListings`** (`src/AgencyListings`): Daily crawl plug using the `IAgencySite` strategy interface (`8` site implementations across `Market.Emirates` and `Market.Greece`). Fetches XML sitemaps, crawls listing pages at a 2-second minimum interval, checkpoints progress per day in `StateDir/<site>-<day>.tsv`, extracts fields via `PageText` and `HomeWords`, runs structural/pricing sanity checks, and writes `listings.csv`.

## Test Architecture (`tests/Fbmcp.Plugs.Tests`)

The test suite uses xUnit (`2.9.3`) and tests all plugs and SDK components in-process via `PlugHost.RunAsync` against `FakeSite`, a local `HttpListener` server bound to a random `127.0.0.1` port with temporary `OutDir` and `StateDir` directories and `FakeSite.Fast` (`Between = 0`, 1 ms retries):

- `SdkTests.cs`: CSV quoting/truncation, `DayStore`/`DayFeed` ordering/chunking/hashing/`copy` numbering/shrink rejection, `PlugHttp` host allowlist/redirect checking/retries/partial file cleanup/query-string redaction.
- `DubaiTests.cs`: Multi-part publication download, chunked `more` handoff, cached reuse, state cleanup, expired 403 link refresh, column/size/part-sequence validation, HTTP error handling.
- `AdrecTests.cs`: OAuth token exchange, sales export count validation, `copy` numbering, rent JSON parsing, missing/invalid `clientKey` handling.
- `AgencyTests.cs`: Daily deduplication, timezone day boundary, resumable crawl after HTTP 403, changed-site failure detection, `HomeWords` normalization, `GreekNumber` parsing, and HTML parsing tests for all 8 agency adapters.

## Releases

Pushing a tag `vX.Y.Z` starts `.github/workflows/release.yml`; branch pushes and pull requests start nothing.

1. `version` fails unless the tag equals the version in `Directory.Build.props`.
2. `ci` (`.github/workflows/ci.yml`) runs the tests and `scripts/publish.sh` on one Linux x64 and one Linux arm64 runner, because NativeAOT cannot build for another processor. Each runner packages the three programs with `LICENSE` and `README.md` as `fbmcp-plugs-X.Y.Z-<platform>.tar.gz` (`linux-x64`, `linux-arm64`).
3. `publish` checks the package names, writes `fbmcp-plugs-X.Y.Z-SHA256SUMS.txt`, and creates the GitHub release with every package.
