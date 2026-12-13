# Page-writing benchmark measurements

**VALID.** All 279 measured batches reproduced the checked carrier or hybrid invoice byte for byte. Every hybrid invoice passed Raitung’s checks, veraPDF and Mustang outside the timed interval.

The run measured 3 workloads with page writer `0.5.2+9a418b7247d8c6307da69ccc51b31fa27ccaf130` and Raitung.Pdf 1.5.0 using Blattkern 0.5.1. Expected 31 samples for each of 3 steps per workload, 279 rows in total. Observed 279 CSV rows. [raw.csv](<raw.csv>) · [outputs.json](<outputs.json>) · [environment.json](<environment.json>)

Raw CSV SHA-256 `dfa716f12453e89222f029c704963ad95fba8a665ad8729f33b719c3eb73bd99`.

The writer used subset font embedding with stream compression. Font shares use stored bytes. See [outputs.json](<outputs.json>) for decoded program sizes and hashes.

## Workloads

Every workload registers the pinned Lato Regular font once and draws on A4 pages. A text run is one `DrawText` call and a line is one `DrawLine` call.

| Workload | Pages | Text runs | Lines | Glyphs drawn | Distinct characters | Operations per batch |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| one-page | 1 | 12 | 2 | 195 | 54 | 16 |
| two-page | 2 | 13 | 2 | 209 | 55 | 16 |
| sixteen-page | 16 | 1,749 | 30 | 41,990 | 66 | 8 |

## Elapsed time

Each cell is the median of the per-operation batch averages in microseconds. End to end creates the pages and attaches the invoice in one timed interval. The sum adds the two separately measured medians.

| Workload | Create pages µs | Attach invoice µs | Sum µs | End to end µs | Pages share of end to end |
| --- | ---: | ---: | ---: | ---: | ---: |
| one-page | 373.4 | 162.4 | 535.8 | 670.0 | 55.74% |
| two-page | 353.0 | 174.5 | 527.5 | 698.7 | 50.51% |
| sixteen-page | 3,215.0 | 3,478.0 | 6,693.0 | 6,943.3 | 46.30% |

The lowest and highest batch averages show the spread of each median.

| Workload | Step | Lowest µs | Median µs | Highest µs |
| --- | --- | ---: | ---: | ---: |
| one-page | pages | 341.7 | 373.4 | 409.7 |
| one-page | attach | 156.4 | 162.4 | 168.8 |
| one-page | end-to-end | 633.0 | 670.0 | 775.6 |
| two-page | pages | 331.8 | 353.0 | 400.9 |
| two-page | attach | 171.0 | 174.5 | 185.6 |
| two-page | end-to-end | 665.5 | 698.7 | 800.6 |
| sixteen-page | pages | 3,168.3 | 3,215.0 | 3,325.3 |
| sixteen-page | attach | 3,445.0 | 3,478.0 | 3,599.4 |
| sixteen-page | end-to-end | 6,866.0 | 6,943.3 | 7,102.2 |

## Managed allocations

Each cell is the median of the per-operation batch averages in bytes allocated on the calling thread. The last column divides the page-creation allocation by the size of the finished carrier.

| Workload | Create pages B | Attach invoice B | End to end B | Create pages ÷ carrier size |
| --- | ---: | ---: | ---: | ---: |
| one-page | 921,636 | 278,000 | 1,199,598 | 58.26× |
| two-page | 932,744 | 292,792 | 1,225,558 | 57.34× |
| sixteen-page | 2,935,993 | 3,826,260 | 6,762,600 | 64.68× |

## Output sizes

The font stream is the embedded TrueType program referenced by `/FontFile2`. The remaining carrier bytes hold the pages, content, font dictionaries, character maps and cross-reference table. The attachment step appends its update to the unchanged carrier.

| Workload | Carrier bytes | Font stream bytes | Font share of carrier | Other carrier bytes | Hybrid bytes | Appended bytes | Font share of hybrid |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| one-page | 15,820 | 12,929 | 81.73% | 2,891 | 25,693 | 9,873 | 50.32% |
| two-page | 16,268 | 12,990 | 79.85% | 3,278 | 26,141 | 9,873 | 49.69% |
| sixteen-page | 45,394 | 14,045 | 30.94% | 31,349 | 55,267 | 9,873 | 25.41% |

## Input font program

The pinned 656,568-byte font holds 3,023 glyphs in 16 tables. The table lengths come from the font’s table directory and exclude its header and padding.

| Table | Bytes | Share of font |
| --- | ---: | ---: |
| `glyf` | 397,998 | 60.62% |
| `GPOS` | 210,546 | 32.07% |
| `loca` | 12,096 | 1.84% |
| `hmtx` | 12,092 | 1.84% |
| `GSUB` | 9,324 | 1.42% |
| 11 tables below 1% each | 14,230 | 2.17% |

## Checked outputs

The harness checked one reference carrier and hybrid invoice per workload before timing, then compared every timed output with those bytes. The validators ran on the reference invoice.

| Workload | Carrier SHA-256 | Hybrid SHA-256 | Fields found on pages | veraPDF | Mustang |
| --- | --- | --- | --- | --- | --- |
| one-page | `5efbeda824832f18c6a0ace91934df3352993a66d8ec37b94c57646f279b4723` | `ce846dae19a50104c5437a70a850b44832e18c569cc12171e3da45b6fe2f309d` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 1, BT-110 p. 1, BT-112 p. 1 | [PDF/A-3b report](<one-page/verapdf.xml>) | [Invoice report](<one-page/mustang.xml>) |
| two-page | `4cae596131a081282f9cf2423df26b56c18f275d539c92cb146b1d29a0eafd50` | `28e90088890b1aa0bad391a5e9bef532fa6b316fe23a0a8e3a9393df7502717c` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 2, BT-110 p. 2, BT-112 p. 2 | [PDF/A-3b report](<two-page/verapdf.xml>) | [Invoice report](<two-page/mustang.xml>) |
| sixteen-page | `5ce8ae4026b62655604f623dce2b7ad6fc0258ae05968f2b4304b8f1bb8cd821` | `51d59f0ee4d21c4108db69d661095ef85a6632898caecc59119556146c439ce2` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 16, BT-110 p. 16, BT-112 p. 16 | [PDF/A-3b report](<sixteen-page/verapdf.xml>) | [Invoice report](<sixteen-page/mustang.xml>) |
