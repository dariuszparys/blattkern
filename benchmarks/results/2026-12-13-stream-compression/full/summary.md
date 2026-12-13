# Page-writing benchmark measurements

**VALID.** All 279 measured batches reproduced the checked carrier or hybrid invoice byte for byte. Every hybrid invoice passed Raitung’s checks, veraPDF and Mustang outside the timed interval.

The run measured 3 workloads with page writer `0.5.1+8434af4c18646560e6278f08cb36f3e129f5b60d` and Raitung.Pdf 1.5.0 using Blattkern 0.5.1. Expected 31 samples for each of 3 steps per workload, 279 rows in total. Observed 279 CSV rows. [raw.csv](<raw.csv>) · [outputs.json](<outputs.json>) · [environment.json](<environment.json>)

Raw CSV SHA-256 `79dd924fad8432b3f17ee2424733e624ab7b48811e6cec5de0661b3ec3793177`.

The writer used full font embedding without stream compression. Font shares use stored bytes. See [outputs.json](<outputs.json>) for decoded program sizes and hashes.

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
| one-page | 570.3 | 565.2 | 1,135.5 | 1,182.6 | 48.22% |
| two-page | 577.4 | 575.6 | 1,153.0 | 1,185.1 | 48.72% |
| sixteen-page | 3,072.4 | 4,042.6 | 7,114.9 | 8,492.8 | 36.18% |

The lowest and highest batch averages show the spread of each median.

| Workload | Step | Lowest µs | Median µs | Highest µs |
| --- | --- | ---: | ---: | ---: |
| one-page | pages | 551.1 | 570.3 | 627.4 |
| one-page | attach | 528.6 | 565.2 | 617.6 |
| one-page | end-to-end | 1,113.0 | 1,182.6 | 1,310.2 |
| two-page | pages | 533.0 | 577.4 | 650.5 |
| two-page | attach | 538.2 | 575.6 | 625.3 |
| two-page | end-to-end | 1,106.2 | 1,185.1 | 1,302.9 |
| sixteen-page | pages | 2,955.8 | 3,072.4 | 3,255.0 |
| sixteen-page | attach | 3,944.4 | 4,042.6 | 4,285.8 |
| sixteen-page | end-to-end | 7,659.1 | 8,492.8 | 8,856.4 |

## Managed allocations

Each cell is the median of the per-operation batch averages in bytes allocated on the calling thread. The last column divides the page-creation allocation by the size of the finished carrier.

| Workload | Create pages B | Attach invoice B | End to end B | Create pages ÷ carrier size |
| --- | ---: | ---: | ---: | ---: |
| one-page | 3,450,376 | 2,956,016 | 6,407,166 | 5.22× |
| two-page | 3,460,194 | 2,967,912 | 6,428,544 | 5.23× |
| sixteen-page | 6,825,729 | 6,024,269 | 12,851,602 | 7.55× |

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
