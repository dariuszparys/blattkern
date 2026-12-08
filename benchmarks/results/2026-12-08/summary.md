# Benchmark measurements

**MISSED.** At least one extraction metric exceeded the 50% target. The geometric mean time ratio was **0.4064×**. The geometric mean allocation ratio over positive pairs was **0.9903×**.

The frozen corpus contains 9 fixtures. Expected 31 samples for each of 4 workloads per fixture. Observed 1116 CSV rows. [raw.csv](<raw.csv>) · [manifest.json](<manifest.json>)

Raw CSV SHA-256 `9ebf24f2321bf13912755200278af0b38047053c566c598585ad024daf6cc48c`. Manifest SHA-256 `d97bf4b50b47c0bd6189abfb337855f5b4d49cc8d1bbdaab92dc8c70708af871`.

## Open and extract

Ratios divide Blattkern by Raitung. Each cell is the median of the per-operation batch averages. Each fixture contributes equally to the geometric mean. A zero allocation on either side gets the direct test `2 × Blattkern bytes ≤ Raitung bytes` and is excluded from the allocation geometric mean.

| Fixture | Raitung µs/op | Blattkern µs/op | Time ratio | Raitung B/op | Blattkern B/op | Allocation ratio |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| classic | 17.849 | 6.936 | 0.3886× | 30,536 | 39,480 | 1.2929× |
| predictor | 22.952 | 10.869 | 0.4735× | 35,096 | 50,912 | 1.4506× |
| object-stream | 32.557 | 17.802 | 0.5468× | 46,168 | 72,648 | 1.5736× |
| hybrid | 37.767 | 21.074 | 0.5580× | 50,728 | 76,944 | 1.5168× |
| mixed-revisions | 22.431 | 9.091 | 0.4053× | 37,096 | 43,776 | 1.1801× |
| tree-af | 40.816 | 22.227 | 0.5446× | 69,696.38 | 69,976.38 | 1.0040× |
| pilot | 102.948 | 21.648 | 0.2103× | 149,616 | 78,568 | 0.5251× |
| many-pages | 2,391.75 | 166.812 | 0.0697× | 3,668,008 | 770,152 | 0.2100× |
| near-limit | 9,677.833 | 16,084.958 | 1.6620× | 125,858,760 | 197,166,440 | 1.5666× |

## List and append

Blattkern list measures the first listing on a pre-opened document. Append measures a fresh open and one incremental update to a memory destination. Each figure is per operation.

| Fixture | List µs/op | List B/op | Append µs/op | Append B/op |
| --- | ---: | ---: | ---: | ---: |
| classic | 3.245 | 13,776 | 13.684 | 52,627.5 |
| predictor | 3.389 | 13,776 | 20.852 | 71,339.5 |
| object-stream | 5.516 | 24,680 | 18.213 | 60,755.5 |
| hybrid | 5.643 | 24,680 | 17.883 | 62,043.5 |
| mixed-revisions | 3.072 | 13,528 | 18.547 | 62,683.5 |
| tree-af | 15.516 | 34,512 | 25.463 | 86,551 |
| pilot | 7.625 | 19,544 | 58.982 | 209,918 |
| many-pages | 4.047 | 14,392 | 260.359 | 1,818,301 |
| near-limit | 3.625 | 14,408 | 29,719.291 | 134,269,120 |
