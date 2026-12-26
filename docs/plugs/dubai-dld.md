# dubai-dld: Dubai Land Department

Source: data.dubai. The data may be used commercially with attribution to the Dubai Land Department. Reselling the original data is prohibited.

| Setting | Values |
|---|---|
| `dataset` | `transactions`, `rents`, `buildings` or `price-index` |
| `maxRows` | Rows per run, default 100000. fbmcp-c holds one run in memory when it removes duplicates. The rest follows in the next runs. |
| `site` | Another address, for tests |

Hosts: `data.dubai`, `cdn.data.dubai`.

| Dataset | Date | Id | Size, December 2026 |
|---|---|---|---|
| `transactions` | `instance_date` | `transaction_id` | 2 files, 166 MB packed, 1.2 GB unpacked |
| `rents` | `contract_start_date` | `contract_id` + `line_number` | 11 files, 645 MB packed, 5.5 GB unpacked, about 11 million rows |
| `buildings` | none (`creation_date` may be empty) | `property_id` | 1 file, 19 MB packed |
| `price-index` | `first_date_of_month` | the month | 159 months from March 2011 |

## How it works

1. It opens the dataset's page, which gives every visitor a guest token, and asks for the list of files.
2. If the newest set of files is the one it already handed over, the answer is `nothing`.
3. It downloads the CSV files into the state folder. The links are valid for ten minutes, so it asks for new ones when needed.
4. It checks that the parts are complete, that each has the unpacked size the site states, and that every column is there.
5. It hands over new and changed days, oldest first. The first run of a publication also hands over the original files.
6. When all is handed over, the next run starts at once, finds nothing new, and deletes the state folder's files.

`transactions` holds sales, mortgages and gifts (`trans_group`). The sales workflow keeps the sales with `parse.filter`; the original files keep everything.

The Arabic columns and `load_timestamp` are left out.
