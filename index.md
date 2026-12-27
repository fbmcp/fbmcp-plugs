# Documentation Index

Map of all documentation files in `fbmcp-plugs`.

## Repository Guides

- [README.md](./README.md) — Overview of `fbmcp-plugs`, prerequisites, and build, test, and publish commands.
- [AGENTS.md](./AGENTS.md) — Mandatory rules for agents modifying code or documentation in this repository.

## Architecture

- [docs/architecture.md](./docs/architecture.md) — Internal codebase architecture covering the solution layout, `Fbmcp.Plugs.Sdk`, NativeAOT publishing, plug structure, test harness, and releases.
- [docs/system-architecture.md](./docs/system-architecture.md) — How `fbmcp-plugs` builds into the `fbmcp-w` container image, activates via `plugs.json` and `FBMCP_PLUGS`, executes under `fbmcp-w`, and feeds records into `fbmcp-c` and `daph`.

## Features

- [docs/features/sdk-protocol.md](./docs/features/sdk-protocol.md) — Protocol v1 request/reply schema, `PlugHost`, `PlugHttp` network controls, CSV helpers, and `DayStore`/`DayFeed` incremental delivery.
- [docs/features/dubai-dld.md](./docs/features/dubai-dld.md) — `dubai-dld` plug for Dubai Land Department open datasets (`transactions`, `rents`, `buildings`, `price-index`).
- [docs/features/abu-dhabi-adrec.md](./docs/features/abu-dhabi-adrec.md) — `abudhabi-adrec` plug for Abu Dhabi Real Estate Centre sales and quarterly rent averages.
- [docs/features/agency-listings.md](./docs/features/agency-listings.md) — `agency-listings` plug for daily estate agency asking prices across Emirates and Greece markets.
