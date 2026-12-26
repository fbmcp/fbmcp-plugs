<!-- Author: Ioannis Brant-Ioannidis -->

# fbmcp-plugs

Small programs that each fetch the data of one website or service for [fbmcp-w](../fbmcp-w). A plug holds only what is special about its site: where the data is, how to ask for it, how to read it. Schedules, storage of the position, rules, backup and dashboards stay in the core suite.

| Plug | What it fetches | Page |
|---|---|---|
| `dubai-dld` | Dubai: sales, rents, buildings and the price index, from data.dubai | [docs/plugs/dubai-dld.md](docs/plugs/dubai-dld.md) |
| `abudhabi-adrec` | Abu Dhabi: sales and average rents, from ADREC | [docs/plugs/abudhabi-adrec.md](docs/plugs/abudhabi-adrec.md) |
| `agency-listings` | Asking prices on estate agencies' websites | [docs/plugs/agency-listings.md](docs/plugs/agency-listings.md) |

Do not write a plug for a plain JSON API or a database: fbmcp-w reads those itself (`source.kind` `api` and `db`).

## Build and test

```sh
dotnet test
scripts/publish.sh          # native programs in artifacts/<rid>/
```

You need the .NET 10 SDK, and for `publish.sh` a C toolchain (clang and zlib on Linux). The tests use a fake site on this machine and never call a real one.

## Use

1. List the program in fbmcp-w's instance config, `runtime.plugs`, with its path and hosts. In Docker, set `FBMCP_PLUGS`.
2. Store a workflow with `source.kind` `plug`. Those for real estate are in `fbmcp-workflows/real-estate`.

To try a plug alone, give it a request:

```sh
echo '{"protocol":1,"settings":{"dataset":"price-index"},"outDir":"/tmp/out","stateDir":"/tmp/state","allowedHosts":["data.dubai","cdn.data.dubai"]}' | artifacts/osx-arm64/dubai-dld
```

## A new plug

1. Read the site's terms in full, not by keywords. If they forbid copying or reuse, ask the owner first.
2. Add a project in `src/` that imports `Plug.props` and references `Fbmcp.Plugs.Sdk`. Its `Program.cs` calls `PlugHost.MainAsync`.
3. Use `PlugHttp` for every request, and `DayStore` and `DayFeed` when the site publishes its whole history again and again.
4. Fail on anything unexpected: a lost column, a smaller file, a page that reads differently. A failed run is tried again; wrong data stays.
5. Leave out names, phone numbers, photos and descriptions.
6. Add tests with a fake site, a page in `docs/plugs/`, the project in `scripts/publish.sh`, and the hosts in fbmcp-docker's `fbmcp-w/plugs.json`.

More: [docs/architecture.md](docs/architecture.md). The protocol is described in fbmcp-w's `docs/features/plugs.md`.
