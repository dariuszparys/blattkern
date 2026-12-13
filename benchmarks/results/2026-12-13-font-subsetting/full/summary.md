# Page-writing benchmark measurements

**VALID.** All 279 measured batches reproduced the checked carrier or hybrid invoice byte for byte. Every hybrid invoice passed Raitung’s checks, veraPDF and Mustang outside the timed interval.

The run measured 3 workloads with page writer `0.5.1+8434af4c18646560e6278f08cb36f3e129f5b60d` and Raitung.Pdf 1.5.0 using Blattkern 0.5.1. Expected 31 samples for each of 3 steps per workload, 279 rows in total. Observed 279 CSV rows. [raw.csv](<raw.csv>) · [outputs.json](<outputs.json>) · [environment.json](<environment.json>)

Raw CSV SHA-256 `6adb24b180f4951c15a50dd186d0799fb3df91adc36ac8a3822087748e77a6e1`.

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
| one-page | 449.5 | 455.1 | 904.6 | 915.6 | 49.10% |
| two-page | 450.5 | 462.5 | 913.0 | 917.3 | 49.12% |
| sixteen-page | 2,553.8 | 3,574.9 | 6,128.8 | 7,675.1 | 33.27% |

The lowest and highest batch averages show the spread of each median.

| Workload | Step | Lowest µs | Median µs | Highest µs |
| --- | --- | ---: | ---: | ---: |
| one-page | pages | 438.2 | 449.5 | 522.6 |
| one-page | attach | 444.0 | 455.1 | 496.6 |
| one-page | end-to-end | 880.5 | 915.6 | 1,103.5 |
| two-page | pages | 444.5 | 450.5 | 534.8 |
| two-page | attach | 457.5 | 462.5 | 526.6 |
| two-page | end-to-end | 897.5 | 917.3 | 1,109.5 |
| sixteen-page | pages | 2,517.5 | 2,553.8 | 3,157.2 |
| sixteen-page | attach | 3,514.1 | 3,574.9 | 3,819.1 |
| sixteen-page | end-to-end | 7,607.0 | 7,675.1 | 8,295.5 |

## Managed allocations

Each cell is the median of the per-operation batch averages in bytes allocated on the calling thread. The last column divides the page-creation allocation by the size of the finished carrier.

| Workload | Create pages B | Attach invoice B | End to end B | Create pages ÷ carrier size |
| --- | ---: | ---: | ---: | ---: |
| one-page | 3,450,402 | 2,956,016 | 6,407,115 | 5.22× |
| two-page | 3,460,062 | 2,967,912 | 6,428,416 | 5.23× |
| sixteen-page | 6,825,826 | 6,024,269 | 12,851,580 | 7.55× |

## Output sizes

The font stream is the embedded TrueType program referenced by `/FontFile2`. The remaining carrier bytes hold the pages, content, font dictionaries, character maps and cross-reference table. The attachment step appends its update to the unchanged carrier.

| Workload | Carrier bytes | Font stream bytes | Font share of carrier | Other carrier bytes | Hybrid bytes | Appended bytes | Font share of hybrid |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| one-page | 660,736 | 656,568 | 99.37% | 4,168 | 670,611 | 9,875 | 97.91% |
| two-page | 661,092 | 656,568 | 99.32% | 4,524 | 670,967 | 9,875 | 97.85% |
| sixteen-page | 903,810 | 656,568 | 72.64% | 247,242 | 913,685 | 9,875 | 71.86% |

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
| one-page | `c627cd09e7a4ab5f8cfc65e01964109e192e2e32f0bd08d939c5b2ce35ccdb4f` | `e0ba0cbd578035823409096d12d15dd262ceffda2361196f125de0b7811b96eb` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 1, BT-110 p. 1, BT-112 p. 1 | [PDF/A-3b report](<one-page/verapdf.xml>) | [Invoice report](<one-page/mustang.xml>) |
| two-page | `ea5623fadcebfebcb752c94344a3917d0b33e42d91f6b74c144d34396b403331` | `f3233de9feaa47e2e40d6f33447afc66c3fceecea7b13ab867174cb7a0517e25` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 2, BT-110 p. 2, BT-112 p. 2 | [PDF/A-3b report](<two-page/verapdf.xml>) | [Invoice report](<two-page/mustang.xml>) |
| sixteen-page | `8cea237cd0816cebdd36c7a93d821f0b78c9fe8cf3239ca9201acb2fc81a14b3` | `76521cdef4fe8760472e0a3079bf3d657f1bafb97eb0257660587390b6e57133` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 16, BT-110 p. 16, BT-112 p. 16 | [PDF/A-3b report](<sixteen-page/verapdf.xml>) | [Invoice report](<sixteen-page/mustang.xml>) |
