# Page-writing benchmark measurements

**VALID.** All 279 measured batches reproduced the checked carrier or hybrid invoice byte for byte. Every hybrid invoice passed Raitung’s checks, veraPDF and Mustang outside the timed interval.

The run measured 3 workloads with page writer `0.5.2+9a418b7247d8c6307da69ccc51b31fa27ccaf130` and Raitung.Pdf 1.5.0 using Blattkern 0.5.1. Expected 31 samples for each of 3 steps per workload, 279 rows in total. Observed 279 CSV rows. [raw.csv](<raw.csv>) · [outputs.json](<outputs.json>) · [environment.json](<environment.json>)

Raw CSV SHA-256 `751f0e2fc1879c39517e7afb512f90ea324b405ff98d01ffdbcef1905bdd4f7d`.

The writer used subset font embedding without stream compression. Font shares use stored bytes. See [outputs.json](<outputs.json>) for decoded program sizes and hashes.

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
| one-page | 367.5 | 157.9 | 525.4 | 531.9 | 69.10% |
| two-page | 368.4 | 168.8 | 537.2 | 541.9 | 67.97% |
| sixteen-page | 2,478.9 | 3,808.0 | 6,286.9 | 6,880.1 | 36.03% |

The lowest and highest batch averages show the spread of each median.

| Workload | Step | Lowest µs | Median µs | Highest µs |
| --- | --- | ---: | ---: | ---: |
| one-page | pages | 361.0 | 367.5 | 385.4 |
| one-page | attach | 154.5 | 157.9 | 173.6 |
| one-page | end-to-end | 518.3 | 531.9 | 627.5 |
| two-page | pages | 288.1 | 368.4 | 383.8 |
| two-page | attach | 166.5 | 168.8 | 199.3 |
| two-page | end-to-end | 533.6 | 541.9 | 601.4 |
| sixteen-page | pages | 2,464.4 | 2,478.9 | 2,569.1 |
| sixteen-page | attach | 3,739.7 | 3,808.0 | 4,037.8 |
| sixteen-page | end-to-end | 6,820.8 | 6,880.1 | 7,476.6 |

## Managed allocations

Each cell is the median of the per-operation batch averages in bytes allocated on the calling thread. The last column divides the page-creation allocation by the size of the finished carrier.

| Workload | Create pages B | Attach invoice B | End to end B | Create pages ÷ carrier size |
| --- | ---: | ---: | ---: | ---: |
| one-page | 952,486 | 315,592 | 1,268,246 | 40.36× |
| two-page | 963,036 | 329,904 | 1,292,829 | 39.99× |
| sixteen-page | 3,561,025 | 4,340,360 | 7,903,227 | 13.27× |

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
| one-page | `7697d5aa9d39f894ec6790f041a08a2153b1c7e330a9859d4f695131651d2c2e` | `abf498dff7b213e8929eae8197e8842edea70207f4399e560fc090006ade1b3a` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 1, BT-110 p. 1, BT-112 p. 1 | [PDF/A-3b report](<one-page/verapdf.xml>) | [Invoice report](<one-page/mustang.xml>) |
| two-page | `1e7bc670324ea60dd8fb05d73f45ceda9fc4252900f459007c8bfb9e3cae6810` | `4682ff17c682947dbae40aecd48ad9de149cefe059f2e3cbe84cadc896938332` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 2, BT-110 p. 2, BT-112 p. 2 | [PDF/A-3b report](<two-page/verapdf.xml>) | [Invoice report](<two-page/mustang.xml>) |
| sixteen-page | `95ffe4cad5cc341f9747fc9d8fe63a750a8f6c8b3d8b3c75e9b216daeee0d709` | `78bd4f0a37a8e2485634c190189e553e13418a3e546e3d82ee9e622e791bfce9` | BT-1 p. 1, BT-2 p. 1, BT-9 p. 1, BT-31 p. 1, BT-84 p. 1, BT-109 p. 16, BT-110 p. 16, BT-112 p. 16 | [PDF/A-3b report](<sixteen-page/verapdf.xml>) | [Invoice report](<sixteen-page/mustang.xml>) |
