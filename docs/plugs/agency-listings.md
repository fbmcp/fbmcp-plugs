# agency-listings: asking prices

One row per listing that is online, for each day the site is read. The rows are for internal statistics: do not publish them.

| Setting | Values |
|---|---|
| `site` | One of the sites below |
| `sitemap` | Another address, for tests |

| Site | Where | Listings, December 2026 | Host |
|---|---|---|---|
| `provident` | Dubai | 4,317 | `providentestate.com` |
| `nas-luxury` | Abu Dhabi | about 77 | `nasluxury.com` |
| `moonstay` | Abu Dhabi | 179 | `www.moonstayad.com` |
| `skoreal` | Thessaloniki | 1,656 | `skoreal.gr` |
| `invista` | Thessaloniki, Halkidiki and around | 1,878 | `invista.gr` |
| `kentriki` | Athens and the rest of Greece | 833 | `www.kentriki.gr` |
| `barnes` | Athens and the rest of Greece, mostly expensive homes | 1,032 | `barnes-greece.com` |
| `greca-house` | Mostly Athens | 798 | `grecahouse.com` |

The Emirates have prices in AED and sizes in square feet. Greece has euros and square metres, `region`, `area` and `neighbourhood` for the place, and the condition. `Market` in `Listing.cs` holds the columns.

## The facts of a home

These columns are the same for every agency and country. What an agency does not publish stays empty; empty means "not known", never "no".

| Column | Values | SkoReal | Invista | Greca House | Barnes | Provident |
|---|---|---|---|---|---|---|
| `floor` | As written | yes | yes | yes | yes | |
| `year_built` | Year | yes | yes | yes | yes | |
| `renovation_year` | Year | yes | yes | yes | | |
| `energy_class` | A+ to G | yes | yes | yes | yes | |
| `furnishing` | `Furnished`, or as written | yes | yes | yes | | yes |
| `heating` | `Gas`, `Oil`, `Electric`, `Heat pump`, `Air conditioning`, or as written | yes | yes | yes | | |
| `heating_system` | `Individual`, `Autonomous`, `Central`, `Underfloor` | yes | yes | yes | | |
| `orientation` | One of eight directions, such as `South-East` | yes | yes | | | |
| `position` | `Front`, `Through`, `Corner`, `Internal`, `Rear`, `Side` | yes | yes | yes | | |
| `balcony_sqm`, `balcony_sqft` | Number, in the unit of the market | yes | yes | | | |

Kentriki, NAS Luxury and Moonstay publish none of them as separate facts. `HomeWords.cs` turns the words of each agency into these values. A word it does not know is kept as written, so it can be seen and added.

A new agency fills what it has. A new fact is one property in `Listing`, one column in `Market` and one field in each `real-estate-listings-*` workflow.

## How it works

- A read takes the site map, then each listing's page, two seconds apart. Provident takes about two and a half hours.
- Pages read today are kept in the state folder, so a restart goes on where it stopped.
- The workflows read on the 1st of each month, at 00:00 UTC, like every other market source. A second read on one day (Dubai time, or Greek winter time) answers `nothing`.
- A page that is gone, or that says sold or rented, is skipped. A refused page (403) stops the run. After 429 it waits and tries three more times.
- The run fails when more than a tenth of the pages do not read like a listing, when fewer than half show a price, or when the site map has shrunk by half.

A price of 1 counts as no price: SkoReal and Invista use it for "ask us".

It keeps price, size, rooms, type, area, building, state of completion, advert permit, the facts of the home above and the link. It keeps no description, photo, name or phone number, and no copy of the page. Kentriki's addresses hold the name of an employee, so its rows have no link. Several homes of one project share a Kentriki number, so its `listing_id` is the number and a short code of the page address.

## Agencies that were checked and left out

Their terms were read in December 2026. Ask them first.

| Agency | Why |
|---|---|
| PSI (psinv.net), 3,537 Abu Dhabi units | Lists, numbers and data may not be copied or used in any way |
| Espace | No reproduction without written consent |
| Gravity, Allsopp & Allsopp, haus & haus | Private, non-commercial use only |
| Al Mira, Aldar, Henry Wiltshire, Masterpiece, Open Home, Savills | Private, non-commercial use only |
| Engel & Völkers | No automatic reading, no database of its data |
| Metropolitan, Betterhomes, Cluttons, Driven, Capital Avenue | The site refuses automatic readers |
| Golden Home | No mass collection of listings |
| Ktimatoemporiki, Grekodom, RE/MAX Greece | No automatic reading |
| PropertyShop, thessrealestate.gr | No reproduction without written consent |
| thessaloniki-realestate.gr | Its robots file reserves the use for training models |
| Find Real Estate, Protia, Helens, Resales, my-realestate.gr | The robots file refuses all readers |
| DA Estate, Greecing, Exclusive Agents, Art Real Estate | Their lists show nothing without an internal interface; ask for a data feed |
| Mobilia | The terms forbid automatic reading |
| Topos Solutions | 171 pages, most of them sold |
| Kolaris, Efthimiadou, Tsirigotis, Mega, Mega House, JBlue | The site refuses automatic readers |
| Greece Sotheby's | Mostly homes on the islands |

Invista asks for permission before its photos, texts, floor plans or marks are used commercially; none of these is read. SkoReal's, Kentriki's, Greca House's and Moonstay's terms say nothing about reading or using the facts. Barnes shows no terms of use.

A new agency is one class that implements `IAgencySite` and one workflow.
