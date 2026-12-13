# Page-writing benchmark measurements

**VALID.** All 279 measured batches reproduced the checked carrier or hybrid invoice byte for byte. Every hybrid invoice passed Raitung’s checks, veraPDF and Mustang outside the timed interval.

The run measured 3 workloads with page writer `0.5.2+9a418b7247d8c6307da69ccc51b31fa27ccaf130` and Raitung.Pdf 1.5.0 using Blattkern 0.5.1. Expected 31 samples for each of 3 steps per workload, 279 rows in total. Observed 279 CSV rows. [raw.csv](<raw.csv>) · [outputs.json](<outputs.json>) · [environment.json](<environment.json>)

Raw CSV SHA-256 `b59dad24b4ea238a7b14b123498b1015f059279cc79a743710d210a5362831e4`.

The writer used full font embedding with stream compression. Font shares use stored bytes. See [outputs.json](<outputs.json>) for decoded program sizes and hashes.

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
| one-page | 10,089.5 | 358.1 | 10,447.7 | 10,551.7 | 95.62% |
| two-page | 10,070.1 | 374.3 | 10,444.5 | 10,547.3 | 95.48% |
| sixteen-page | 12,944.2 | 3,808.2 | 16,752.5 | 17,172.0 | 75.38% |

The lowest and highest batch averages show the spread of each median.

| Workload | Step | Lowest µs | Median µs | Highest µs |
| --- | --- | ---: | ---: | ---: |
| one-page | pages | 9,959.2 | 10,089.5 | 10,461.1 |
| one-page | attach | 339.9 | 358.1 | 445.9 |
| one-page | end-to-end | 10,456.0 | 10,551.7 | 11,284.5 |
| two-page | pages | 9,982.2 | 10,070.1 | 10,402.2 |
| two-page | attach | 357.0 | 374.3 | 437.4 |
| two-page | end-to-end | 10,453.5 | 10,547.3 | 11,107.7 |
| sixteen-page | pages | 12,730.7 | 12,944.2 | 13,430.9 |
| sixteen-page | attach | 3,718.2 | 3,808.2 | 4,039.1 |
| sixteen-page | end-to-end | 17,031.2 | 17,172.0 | 17,751.0 |

## Managed allocations

Each cell is the median of the per-operation batch averages in bytes allocated on the calling thread. The last column divides the page-creation allocation by the size of the finished carrier.

| Workload | Create pages B | Attach invoice B | End to end B | Create pages ÷ carrier size |
| --- | ---: | ---: | ---: | ---: |
| one-page | 2,491,572 | 1,668,504 | 4,161,362 | 5.92× |
| two-page | 2,498,249 | 1,681,448 | 4,180,430 | 5.93× |
| sixteen-page | 4,519,456 | 5,097,348 | 9,618,554 | 10.05× |

## Output sizes

The font stream is the embedded TrueType program referenced by `/FontFile2`. The remaining carrier bytes hold the pages, content, font dictionaries, character maps and cross-reference table. The attachment step appends its update to the unchanged carrier.

| Workload | Carrier bytes | Font stream bytes | Font share of carrier | Other carrier bytes | Hybrid bytes | Appended bytes | Font share of hybrid |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| one-page | 421,044 | 418,171 | 99.32% | 2,873 | 430,919 | 9,875 | 97.04% |
| two-page | 421,431 | 418,171 | 99.23% | 3,260 | 431,306 | 9,875 | 96.95% |
| sixteen-page | 449,502 | 418,171 | 93.03% | 31,331 | 459,377 | 9,875 | 91.03% |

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
| one-page | `e1bad3c2a0ffaa06370b8e64c82c15f6194478b155d8d7d1fae3ac0a3021bfd7` | `705d5bc491bf027daa6fea46958ac6ef101b4c51d22cebe743818f88e4234214` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 1, BT-110 p. 1, BT-112 p. 1 | [PDF/A-3b report](<one-page/verapdf.xml>) | [Invoice report](<one-page/mustang.xml>) |
| two-page | `1cf800ed83d280d374e885b3a8f10a808d521890614100a763269f001091271b` | `e4f5fdd8735942ea153e55536145c79cc4e9b8e635bcd43dbfe9476dd36511cc` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 2, BT-110 p. 2, BT-112 p. 2 | [PDF/A-3b report](<two-page/verapdf.xml>) | [Invoice report](<two-page/mustang.xml>) |
| sixteen-page | `40149e32686c08f9cc4134fbe9b2f26a2f6740506b83867ce521d7c2e9292d8e` | `fc48ae3b35f849a8988f6217b4e4edfe5b60710a9b57d84aa0fd9cfbe597efd0` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 16, BT-110 p. 16, BT-112 p. 16 | [PDF/A-3b report](<sixteen-page/verapdf.xml>) | [Invoice report](<sixteen-page/mustang.xml>) |
