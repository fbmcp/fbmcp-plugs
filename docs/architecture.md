# Architecture of fbmcp-plugs

Each plug is one native program without dependencies. fbmcp-w starts it for one fetch, gives it a request on standard input, and reads its reply from standard output. A plug keeps no connection to fbmcp-w or fbmcp-c, and knows neither.

## Context

```mermaid
flowchart LR
  sites["Websites and services"] -- "https, listed hosts only" --> plug
  subgraph machine["The agent's machine"]
    w["fbmcp-w"] -- "request: settings, cursor, folders, hosts" --> plug["A plug"]
    plug -- "reply: status, files, cursor" --> w
    plug --> out[("Output folder<br/>CSV files, originals")]
    plug <--> state[("State folder<br/>work in progress")]
    out --> w
  end
  w -- "rows, cursor" --> c["fbmcp-c"]
```

## Parts

| Part | Responsibility |
|---|---|
| `Fbmcp.Plugs.Sdk` | `PlugHost` (request in, reply out, every failure as a reply), `PlugHttp`, `CsvReader` and `CsvLine`, `DayStore` and `DayFeed` |
| `DubaiDld`, `AbuDhabiAdrec`, `AgencyListings` | One site, or one kind of site, each |

- **`PlugHttp`** is the only way to the network. It calls https hosts from `allowedHosts`, checks every redirect, makes one request at a time, waits between requests when the plug asks for it, and tries again after a lost connection, 429 or 5xx. Messages never hold a link's query, which may be a signature. A file appears under its name only when it is complete.
- **`DayStore`** writes rows to one file per month and reads them back month by month. So a file of any size, in any order, becomes days in order, with one month in memory.
- **`DayFeed`** compares each day with a hash of what was handed over before.

## Only what changed

Dubai and ADREC publish their whole history each time.

```mermaid
flowchart TD
  F["Published file"] --> T{"Columns there, complete,<br/>not much smaller than last time?"}
  T -- no --> X["failed: nothing is sent"]
  T -- yes --> D["Rows by day"]
  D --> H{"Same hash as last time?"}
  H -- yes --> K["Skip the day"]
  H -- no --> S["Send the whole day"]
  S --> L{"Row limit reached?"}
  L -- no --> H
  L -- yes --> M["more: go on from this day next run"]
```

- A day is sent whole and never split over two runs. A workflow without a row id uses the key `["@source", "@time"]`, so a corrected day replaces the stored one.
- Rows of a day that are equal in every column get a number (`copy`), because fbmcp-c stores equal rows once.
- A day that is gone at the source is left alone: nothing that was collected is deleted.
- The cursor holds the hashes: about 40 bytes per day, 300 KB for twenty years.
