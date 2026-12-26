# abudhabi-adrec: Abu Dhabi Real Estate Centre

Source: the service behind ADREC's public market data page.

| Setting | Values |
|---|---|
| `dataset` | `sales` or `rents` |
| `clientKey` | The client key of the service, as `${env:NAME}`: the text after `Basic` |
| `api` | Another address, for tests |

Host: `marketintel-api.quanta.ae`.

## The client key

The service answers only with a client key. ADREC's own page carries one, and the page's code says that it should be kept on a server. So this repository does not contain it, and the plug does not take it from the page. **Ask ADREC for a key or for permission.** Without a key every run fails and says so. To a wrong key the service answers 500, not 401.

## Datasets

| Dataset | Rows | Columns |
|---|---|---|
| `sales` | Every sale since 2019: 130,788 on 24 December 2026 | date, type, layout, district, community, project, price, rate, areas, share, off-plan or ready, first sale or resale, `copy` |
| `rents` | Average yearly rent per quarter, district, type and layout: about 24,000 | end of period, municipality, district, type, layout, average |

- Both come whole every time, and only changed days are handed over.
- The sales have no id. `copy` numbers equal sales of one day.
- The sales export is compared with the number of sales that the service states just before and after it. A difference fails the run.
- The answers are kept as original files, packed, whenever something changed.
