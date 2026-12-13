# Page-writing benchmark measurements

**VALID.** All 279 measured batches reproduced the checked carrier or hybrid invoice byte for byte. Every hybrid invoice passed Raitung’s checks, veraPDF and Mustang outside the timed interval.

The run measured 3 workloads with page writer `0.5.2+ed59f91417364790acd89d49c81b4801d5d2c0ac` and Raitung.Pdf 1.5.0 using Blattkern 0.5.1. Expected 31 samples for each of 3 steps per workload, 279 rows in total. Observed 279 CSV rows. [raw.csv](<raw.csv>) · [outputs.json](<outputs.json>) · [environment.json](<environment.json>)

Raw CSV SHA-256 `9e39979a0cec3c0d4f8d491addd7b3fa4bd237b04b67c1159903dd30c5a283fb`.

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
| one-page | 357.4 | 152.9 | 510.4 | 516.8 | 69.16% |
| two-page | 361.3 | 162.2 | 523.5 | 530.4 | 68.12% |
| sixteen-page | 2,400.0 | 3,767.8 | 6,167.8 | 6,838.3 | 35.10% |

The lowest and highest batch averages show the spread of each median.

| Workload | Step | Lowest µs | Median µs | Highest µs |
| --- | --- | ---: | ---: | ---: |
| one-page | pages | 350.0 | 357.4 | 399.5 |
| one-page | attach | 145.7 | 152.9 | 158.2 |
| one-page | end-to-end | 504.2 | 516.8 | 540.0 |
| two-page | pages | 355.2 | 361.3 | 370.5 |
| two-page | attach | 157.9 | 162.2 | 174.4 |
| two-page | end-to-end | 509.2 | 530.4 | 585.0 |
| sixteen-page | pages | 2,372.6 | 2,400.0 | 2,517.4 |
| sixteen-page | attach | 3,683.4 | 3,767.8 | 3,869.0 |
| sixteen-page | end-to-end | 6,776.2 | 6,838.3 | 7,374.6 |

## Managed allocations

Each cell is the median of the per-operation batch averages in bytes allocated on the calling thread. The last column divides the page-creation allocation by the size of the finished carrier.

| Workload | Create pages B | Attach invoice B | End to end B | Create pages ÷ carrier size |
| --- | ---: | ---: | ---: | ---: |
| one-page | 952,493 | 315,592 | 1,268,246 | 40.36× |
| two-page | 963,036 | 329,904 | 1,292,829 | 39.99× |
| sixteen-page | 3,561,015 | 4,340,360 | 7,903,238 | 13.27× |

## Output sizes

The font stream is the embedded TrueType program referenced by `/FontFile2`. The remaining carrier bytes hold the pages, content, font dictionaries, character maps and cross-reference table. The attachment step appends its update to the unchanged carrier.

| Workload | Carrier bytes | Font stream bytes | Font share of carrier | Other carrier bytes | Hybrid bytes | Appended bytes | Font share of hybrid |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| one-page | 23,598 | 19,412 | 82.26% | 4,186 | 33,471 | 9,873 | 58.00% |
| two-page | 24,082 | 19,540 | 81.14% | 4,542 | 33,955 | 9,873 | 57.55% |
| sixteen-page | 268,405 | 21,144 | 7.88% | 247,261 | 278,280 | 9,875 | 7.60% |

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
| one-page | `3df502d2819d7e6698d9e02bc3d4803fb65227cb00b2f2e82a03b7aa0dc4f398` | `b0985add13780d3001ed1443e3250023a8475cf7d69c4e0547e1d3cfe6fb8440` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 1, BT-110 p. 1, BT-112 p. 1 | [PDF/A-3b report](<one-page/verapdf.xml>) | [Invoice report](<one-page/mustang.xml>) |
| two-page | `e728416ddc66dcecddbf66766e1a594ce618e5c54b9b50aa40e2f78865df3b2b` | `ee305c482b2565f5a2c89d6be4c095d0d1a5ccaf96ab8b14a143f370d2c015e5` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 2, BT-110 p. 2, BT-112 p. 2 | [PDF/A-3b report](<two-page/verapdf.xml>) | [Invoice report](<two-page/mustang.xml>) |
| sixteen-page | `69afc228a75e0d2b894f697deec3d039f7ee310bcc01ade8c23cc3367cdd5b8a` | `0438c6948fd2d5b76057e07b78e72f6b89dd426c225b1c82d7280d78833b2956` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 16, BT-110 p. 16, BT-112 p. 16 | [PDF/A-3b report](<sixteen-page/verapdf.xml>) | [Invoice report](<sixteen-page/mustang.xml>) |
