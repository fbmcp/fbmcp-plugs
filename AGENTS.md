# AGENTS.md

Mandatory instructions for coding and documentation agents working in `fbmcp-plugs`.

## Documentation Rules

1. **Code is the sole source of truth.** Verify every claim, setting name, column name, HTTP endpoint, limit, and behavior directly against the C# source files, `.csproj`/`.props` files, `global.json`, and `scripts/publish.sh`. Never infer behavior from assumptions or stale comments.
2. **Document only implemented behavior.** Never write roadmaps, placeholders, speculative designs, or markers such as "TODO", "TBD", "FIXME", "planned", "future", "coming soon", or "left for later".
3. **Maintain the documentation layout.**
   - Keep `README.md` flat and starter-friendly with a direct link to `index.md`. Put detailed technical content in `docs/`.
   - Keep `docs/architecture.md` focused on internal repository structure, SDK internals, build/publish mechanics, and tests.
   - Keep `docs/system-architecture.md` focused on how `fbmcp-plugs` integrates into `fbmcp-suite` (`fbmcp-docker`, `fbmcp-w`, `fbmcp-c`, `daph`).
   - Put each implemented feature or plug in its own file under `docs/features/<feature>.md`.
4. **Keep `index.md` synchronized.** Whenever you add, rename, or remove any Markdown document in the repository, update `index.md` in the same change so every document has a relative link and a one-sentence description.
5. **Write plain, technical prose.** Keep explanations direct, specific, and grounded in code. Do not use rhetorical padding or marketing phrasing (for example: "not only ... but also ...", "seamlessly", "leverages", "empowers").
6. **No documents in code comments.** Never name, link to, or cite a documentation file (`*.md`) in a code comment, docstring, or configuration-file comment. Write the reason in the comment itself. When you edit a comment that names one, remove the reference. Files the program reads or packages at run time are not documentation files.

## Repository Layout

```text
fbmcp-plugs/
├── Directory.Build.props          # Shared net10.0, warnings-as-errors, invariant globalization, version 1.0.0
├── fbmcp-plugs.slnx               # Solution file
├── global.json                    # Pinned .NET SDK 10.0.100 (rollForward: latestFeature)
├── scripts/publish.sh             # NativeAOT publish script for all plugs
├── .github/workflows/             # Release pipeline (release.yml) and its tests and packages (ci.yml)
├── src/
│   ├── Plug.props                 # Shared Exe + NativeAOT properties (PlugsAot=true, PlugsRuntimePatch=10.0.15)
│   ├── Fbmcp.Plugs.Sdk/           # Protocol, PlugHttp, CSV, DayStore/DayFeed
│   ├── DubaiDld/                  # dubai-dld binary
│   ├── AbuDhabiAdrec/             # abudhabi-adrec binary
│   └── AgencyListings/            # agency-listings binary
├── tests/
│   └── Fbmcp.Plugs.Tests/         # xUnit tests and local HttpListener FakeSite
└── docs/
    ├── architecture.md
    ├── system-architecture.md
    └── features/
```

## Format and Lint

- Run `scripts/lint.sh --fix` after every change; `scripts/lint.sh` must pass. The release pipeline runs it as the `lint` job, and `.githooks/pre-commit` runs it before a commit in clones where `git config core.hooksPath .githooks` is set.
- The same `scripts/lint.sh` is used in every repository of the suite, with fixed tool versions. It skips vendored and generated files.
- Run `scripts/scan.sh` before a release and after changing packages; it needs Docker and `uv`. It looks for secrets, packages with known weaknesses, and dangerous code. `.github/workflows/security.yml` runs it on pull requests, on `main`, every week and in the release pipeline. An exception (`.gitleaks.toml`, or a `nosemgrep` comment on the line) says why.

## Build, Test, and Publish Commands

- Build: `dotnet build fbmcp-plugs.slnx`
- Test: `dotnet test fbmcp-plugs.slnx`
- Publish NativeAOT binaries: `scripts/publish.sh [output-dir]`

## Coding Constraints Observed in This Repository

- `TreatWarningsAsErrors` is enabled with `AnalysisLevel` set to `latest-recommended`, `Nullable` enabled, and `InvariantGlobalization` enabled in `Directory.Build.props`.
- All projects set `IsAotCompatible=true` and use `System.Text.Json` source generation (`JsonSerializerContext`) rather than reflection-based serialization.
- Plugs must perform all network I/O through `PlugHttp` so host allowlists, HTTPS enforcement, pacing, retry policies, and error sanitization apply uniformly.
- Error messages returned in `PlugException` / `PlugReply.Message` must never include secrets or query strings (use `PlugHttp.Name(uri)` to strip query parameters).
