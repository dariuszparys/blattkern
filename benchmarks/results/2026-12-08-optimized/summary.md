# Benchmark measurements

**PASS.** Both extraction metrics met the 50% target. The geometric mean time ratio was **0.3008×**. The geometric mean allocation ratio over positive pairs was **0.3614×**.

The frozen corpus contains 9 fixtures. Expected 31 samples for each of 4 workloads per fixture. Observed 1116 CSV rows. [raw.csv](<raw.csv>) · [manifest.json](<manifest.json>)

Raw CSV SHA-256 `6c577f9814f0e0a14e1f0187fd04fc48746dd63f053a8dd8ac9da94dcf4b964a`. Manifest SHA-256 `d97bf4b50b47c0bd6189abfb337855f5b4d49cc8d1bbdaab92dc8c70708af871`.

## Open and extract

Ratios divide Blattkern by Raitung. Each cell is the median of the per-operation batch averages. Each fixture contributes equally to the geometric mean. A zero allocation on either side gets the direct test `2 × Blattkern bytes ≤ Raitung bytes` and is excluded from the allocation geometric mean.

| Fixture | Raitung µs/op | Blattkern µs/op | Time ratio | Raitung B/op | Blattkern B/op | Allocation ratio |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| classic | 17.092 | 6.182 | 0.3617× | 30,536 | 12,168 | 0.3985× |
| predictor | 22.063 | 9.196 | 0.4168× | 35,096 | 14,912 | 0.4249× |
| object-stream | 30.937 | 15.776 | 0.5099× | 46,168 | 20,456 | 0.4431× |
| hybrid | 36.449 | 17.96 | 0.4927× | 50,728 | 24,888 | 0.4906× |
| mixed-revisions | 22.479 | 8.607 | 0.3829× | 37,096 | 16,264 | 0.4384× |
| tree-af | 40.826 | 20.644 | 0.5057× | 69,696.38 | 38,440 | 0.5515× |
| pilot | 99.667 | 19.75 | 0.1982× | 149,616 | 36,472 | 0.2438× |
| many-pages | 2,445.463 | 63.51 | 0.0260× | 3,668,008 | 355,816 | 0.0970× |
| near-limit | 8,390.041 | 4,484.25 | 0.5345× | 125,858,760 | 62,926,776 | 0.5000× |

## List and append

Blattkern list measures the first listing on a pre-opened document. Append measures a fresh open and one incremental update to a memory destination. Each figure is per operation.

| Fixture | List µs/op | List B/op | Append µs/op | Append B/op |
| --- | ---: | ---: | ---: | ---: |
| classic | 3.186 | 5,576 | 12.555 | 33,459.5 |
| predictor | 3.167 | 5,576 | 19.117 | 44,107.5 |
| object-stream | 5.491 | 8,296 | 16.525 | 41,899.5 |
| hybrid | 5.494 | 8,296 | 17.55 | 42,699.5 |
| mixed-revisions | 3.031 | 5,328 | 17.59 | 43,315.5 |
| tree-af | 15.579 | 26,312 | 24.324 | 63,059.5 |
| pilot | 7.664 | 11,344 | 55.284 | 172,910 |
| many-pages | 3.807 | 6,192 | 213.042 | 1,416,701 |
| near-limit | 3.292 | 6,208 | 29,373.541 | 134,247,192 |
