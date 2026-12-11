# Page-writing benchmark measurements

**VALID.** All 279 measured batches reproduced the checked carrier or hybrid invoice byte for byte. Every hybrid invoice passed Raitung’s checks, veraPDF and Mustang outside the timed interval.

The run measured 3 workloads with Raitung.Pdf 1.5.0 and Blattkern 0.5.1. Expected 31 samples for each of 3 steps per workload, 279 rows in total. Observed 279 CSV rows. [raw.csv](<raw.csv>) · [outputs.json](<outputs.json>) · [environment.json](<environment.json>)

Raw CSV SHA-256 `bfdda379a594462ad3d66766e098e38ec944487fd1dcb2121dfe14c275ebde27`.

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
| one-page | 460.5 | 476.1 | 936.6 | 953.6 | 48.29% |
| two-page | 463.1 | 488.6 | 951.7 | 953.5 | 48.57% |
| sixteen-page | 2,437.8 | 3,372.9 | 5,810.7 | 6,044.8 | 40.33% |

The lowest and highest batch averages show the spread of each median.

| Workload | Step | Lowest µs | Median µs | Highest µs |
| --- | --- | ---: | ---: | ---: |
| one-page | pages | 428.0 | 460.5 | 490.8 |
| one-page | attach | 438.7 | 476.1 | 499.8 |
| one-page | end-to-end | 910.2 | 953.6 | 987.6 |
| two-page | pages | 436.4 | 463.1 | 482.3 |
| two-page | attach | 455.5 | 488.6 | 526.0 |
| two-page | end-to-end | 920.1 | 953.5 | 1,059.6 |
| sixteen-page | pages | 2,367.1 | 2,437.8 | 2,540.7 |
| sixteen-page | attach | 3,288.5 | 3,372.9 | 3,445.9 |
| sixteen-page | end-to-end | 5,843.8 | 6,044.8 | 6,680.4 |

## Managed allocations

Each cell is the median of the per-operation batch averages in bytes allocated on the calling thread. The last column divides the page-creation allocation by the size of the finished carrier.

| Workload | Create pages B | Attach invoice B | End to end B | Create pages ÷ carrier size |
| --- | ---: | ---: | ---: | ---: |
| one-page | 3,450,319 | 2,955,960 | 6,407,103 | 5.22× |
| two-page | 3,460,096 | 2,968,132 | 6,428,410 | 5.23× |
| sixteen-page | 6,826,019 | 6,024,269 | 12,851,514 | 7.55× |

## Output sizes

The font stream is the embedded TrueType program referenced by `/FontFile2`. The remaining carrier bytes hold the pages, content, font dictionaries, character maps and cross-reference table. The attachment step appends its update to the unchanged carrier.

| Workload | Carrier bytes | Font stream bytes | Font share of carrier | Other carrier bytes | Hybrid bytes | Appended bytes | Font share of hybrid |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| one-page | 660,736 | 656,568 | 99.37% | 4,168 | 670,611 | 9,875 | 97.91% |
| two-page | 661,092 | 656,568 | 99.32% | 4,524 | 670,967 | 9,875 | 97.85% |
| sixteen-page | 903,810 | 656,568 | 72.64% | 247,242 | 913,685 | 9,875 | 71.86% |

## Embedded font program

The pinned font holds 3,023 glyphs in 16 tables, and the writer embeds all 656,568 bytes. The table lengths come from the font’s table directory and exclude its header and padding.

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
