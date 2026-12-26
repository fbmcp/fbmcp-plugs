# System Architecture (`fbmcp-suite` Integration)

`fbmcp-plugs` operates in Layer 2 of `fbmcp-suite` alongside the ingestion agent `fbmcp-w`. Plugs are not standalone network services; they are compiled as NativeAOT executables, packaged inside the `fbmcp-w` container image, and spawned on demand by `fbmcp-w` workflows to fetch external web and API datasets that require site-specific protocols or HTML/sitemap parsing.

## End-to-End Data Flow

```mermaid
flowchart LR
    Sites["External Websites & APIs\n(data.dubai, ADREC, 8 Agencies)"] -->|HTTPS via PlugHttp| Plugs["fbmcp-plugs binaries\n(/opt/fbmcp/plugs/*)"]
    Plugs -->|stdout PlugReply JSON + OutDir CSVs| W["fbmcp-w Agent\n(PlugRunner -> fbmp -> fbmdr)"]
    W -->|Originals backup| Backup["/data/backup/sources/<workflow>/<day>/<runId>/"]
    W -->|HTTP ingest segments\n127.0.0.1:5080| C["fbmcp-c Control Plane\n(PostgreSQL fbmcpc)"]
    C --> Daph["daph Portal"]
    C --> MCP["fbmcp-query / fbmcp-assist"]
    C --> ML["fbmcp-ml"]
```

## Packaging in `fbmcp-docker`

In `fbmcp-docker/docker-compose.yml`, the `fbmcp-w` service build attaches `../fbmcp-plugs` as the `plugs` build context alongside `fbme`, `fbmp`, `fbma`, `fbmq`, `fbmdr`, and `docker_cfg`.

During the multi-arch Linux build in `fbmcp-docker/fbmcp-w/Dockerfile`:
1. The build stage copies the `plugs` context to `/src/fbmcp-plugs` and runs `/src/fbmcp-plugs/scripts/publish.sh /out-plugs`.
2. The runtime stage (`mcr.microsoft.com/dotnet/runtime-deps:10.0-noble`, non-root user `app`, uid `1654`) copies:
   - `/out-plugs` to `/opt/fbmcp/plugs` (`dubai-dld`, `abudhabi-adrec`, `agency-listings`)
   - `plugs.json` to `/opt/fbmcp/plugs.json`

## Registry and Runtime Activation

`/opt/fbmcp/plugs.json` defines the known plug binaries and their allowed HTTPS hostnames:

| Plug Name | Binary Path | `allowedHosts` |
| :--- | :--- | :--- |
| `dubai-dld` | `/opt/fbmcp/plugs/dubai-dld` | `data.dubai`, `cdn.data.dubai` |
| `abudhabi-adrec` | `/opt/fbmcp/plugs/abudhabi-adrec` | `marketintel-api.quanta.ae` |
| `agency-listings` | `/opt/fbmcp/plugs/agency-listings` | `providentestate.com`, `nasluxury.com`, `www.moonstayad.com`, `skoreal.gr`, `invista.gr`, `www.kentriki.gr`, `barnes-greece.com`, `grecahouse.com` |

At container startup, `fbmcp-docker/fbmcp-w/entrypoint.sh` reads the comma-separated `FBMCP_PLUGS` environment variable (default empty, enabling no plugs). Using `jq`, it matches each requested plug name against `/opt/fbmcp/plugs.json`, fails startup if an unknown plug name is given, and writes the matching entries into `.runtime.plugs` of `/data/fbmcp.json`.

Secrets needed by plug settings (such as ADREC's `clientKey`) are supplied to `fbmcp-w` via `sources.env` and permitted per workflow through `FBMCP_ALLOWED_ENV`.

## Execution Boundary in `fbmcp-w` (`PlugRunner`)

When a workflow specifies `source.kind = "plug"`, `fbmcp-w` resolves the plug name strictly from the instance's `runtime.plugs` configuration (a workflow cannot specify an arbitrary executable path). `Fbmcp.Pipeline.PlugRunner` executes the plug binary with strict isolation and validation:

- **Process environment:** `ProcessStartInfo.Environment` is cleared before launch so plugs never inherit `FBMCP_API_TOKEN`, `FBMCP_AUDIT_KEY`, or other agent credentials. Only `SSL_CERT_FILE` and `SSL_CERT_DIR` (if set) are inherited, plus `PATH=/usr/bin:/bin`, `HOME=<outDir>/.tmp`, and `TMPDIR=<outDir>/.tmp`.
- **Directories:** `fbmcp-w` creates a fresh private `OutDir` (deleted after the run) and a persistent `StateDir` under `<workDir>/plugs/<workflowId>`. `WorkingDirectory` is set to `OutDir`.
- **Timeout and cancellation:** A `timeoutSec` limit from `runtime.plugs` and the workflow's `CancellationToken` terminate the entire process tree (`process.Kill(entireProcessTree: true)`).
- **Proxy forwarding:** If `runtime.httpsProxy` (and optional `httpsProxyAuthorization`) is configured on `fbmcp-w`, it is passed inside `PlugRequest`.
- **Output and cursor validation:**
  - `stdout` is capped at 8,388,608 characters (`MaxReplyChars`).
  - Every path in `reply.files` and `reply.originals` must be relative and resolve inside `OutDir` (symlinks checked via `RealPaths.IsUnder`).
  - `reply.cursor` is required for `ready`, `more`, and `nothing` statuses, capped at `4 MB - 64 bytes` (`MaxCursorBytes`), and must change when `status == "more"`.
  - `fbmcp-w` prefixes stored cursors with `more:` or `done:` (`PlugCursor`) so an interrupted multi-part load resumes immediately rather than waiting for the next scheduled interval.
- **Secret redaction:** Any setting value substituted from environment variables, as well as `httpsProxyAuthorization`, is replaced with `***` in `reply.message` and stderr tails (truncated to 1,000 characters) before recording in run logs.
- **Originals backup:** `PlugRunner.KeepOriginals` copies every file listed in `reply.originals` into `<backup.dir>/sources/<workflow>/<yyyy-MM-dd>/<runId>/` using atomic `.partial` writes and SHA-256 verification, deduplicating files with matching name, size, and SHA-256 already saved for that workflow. `backup.retentionDays` does not delete `sources/`.

## Downstream Consumption

After `PlugRunner.Fetch` succeeds:
1. `fbmcp-w` parses the CSV files listed in `reply.files` using `fbmp`, verifies the parsed row count against `reply.rows`, runs `fbmdr` rules, and writes signed audit records.
2. `fbmcp-w` shares `fbmcp-c`'s network namespace (`network_mode: "service:fbmcp-c"`) and posts ingest segments over loopback to `http://127.0.0.1:5080` using `FBMCP_API_TOKEN`.
3. `fbmcp-c` stores the ingested records and updated workflow cursor in PostgreSQL (`fbmcpc`), making the data available to the `daph` portal, `fbmcp-query` / `fbmcp-assist`, and `fbmcp-ml`.
