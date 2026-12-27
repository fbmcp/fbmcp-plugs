# fbmcp-plugs

External data-connector executables and shared SDK for `fbmcp-w`.

Each plug is a standalone .NET 10 NativeAOT console program that reads a JSON request from `stdin`, fetches data from a configured external website or API over HTTPS, writes normalized CSV files to an output directory, and writes a JSON reply to `stdout`.

## Included Plugs

| Binary | Project | Data Source |
| :--- | :--- | :--- |
| `dubai-dld` | `src/DubaiDld` | Dubai Land Department open datasets on `data.dubai` |
| `abudhabi-adrec` | `src/AbuDhabiAdrec` | Abu Dhabi Real Estate Centre sales and rent averages via `marketintel-api.quanta.ae` |
| `agency-listings` | `src/AgencyListings` | Daily asking-price snapshots from 8 UAE and Greece estate agency websites |

All three plugs share the `Fbmcp.Plugs.Sdk` library (`src/Fbmcp.Plugs.Sdk`) for the stdin/stdout protocol, host-restricted HTTP client, CSV parsing/writing, and day-level change detection.

## Prerequisites

- .NET SDK `10.0.100` (or a newer 10.0 feature band, per `global.json`)
- NativeAOT build toolchain for the host OS when publishing native binaries (`clang`/`lld` on Linux, Xcode Command Line Tools on macOS)
- `bash` for `scripts/publish.sh`

## Build, Test, and Publish

```bash
# Build the solution
dotnet build fbmcp-plugs.slnx

# Run the unit and integration test suite
dotnet test fbmcp-plugs.slnx

# Publish standalone NativeAOT binaries for the host OS/architecture
# Output defaults to artifacts/<rid>/ (linux-x64, linux-arm64, osx-arm64, or osx-x64)
scripts/publish.sh

# Publish to a custom output directory
scripts/publish.sh /tmp/out-plugs
```

## Format and Lint

```bash
scripts/lint.sh                        # check every source file (needs uv)
scripts/lint.sh --fix                  # fix what the tools can fix
git config core.hooksPath .githooks    # once per clone: run the check before every commit
```

## Documentation

See [index.md](./index.md) for the complete documentation map, including internal architecture, `fbmcp-suite` integration, and per-feature references.
