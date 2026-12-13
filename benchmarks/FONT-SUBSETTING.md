# TrueType subsetting benchmark · 13 December 2026

The one-page hybrid invoice shrank from **670,611 to 33,471 bytes**. All three workloads embedded one Lato Regular subset per document. Neither run compressed the carrier streams. [Issue #42](https://github.com/dariuszparys/blattkern/issues/42) · [Full embedding results](results/2026-12-13-font-subsetting/full/summary.md) · [Subset results](results/2026-12-13-font-subsetting/subset/summary.md)

## Output sizes

Each pair shows full embedding → subsetting, in bytes. The carrier is the PDF before Raitung attaches the invoice XML.

| Pages | Distinct characters | Font program | Carrier | Hybrid | Hybrid reduction |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 54 | 656,568 → 19,412 | 660,736 → 23,598 | 670,611 → 33,471 | 95.01% |
| 2 | 55 | 656,568 → 19,540 | 661,092 → 24,082 | 670,967 → 33,955 | 94.94% |
| 16 | 66 | 656,568 → 21,144 | 903,810 → 268,405 | 913,685 → 278,280 | 69.54% |

The sixteen-page workload draws 41,990 characters. Its subset occupies 7.88% of the carrier, leaving 247,261 bytes of page content, mappings and other structures. The [stream compression benchmark](STREAM-COMPRESSION.md) measures how much of that space the development writer saves with FlateDecode.

## Time and allocations

Each value is the median of 31 batch averages per operation after two warm-up batches. The one- and two-page workloads used 16 operations per batch and the sixteen-page workload used eight. End to end measures both steps in a single interval.

| Pages | Create pages (µs) | Attach XML (µs) | End to end (µs) |
| ---: | ---: | ---: | ---: |
| 1 | 449.5 → 350.6 | 455.1 → 147.9 | 915.6 → 503.6 |
| 2 | 450.5 → 353.0 | 462.5 → 156.1 | 917.3 → 515.5 |
| 16 | 2,553.8 → 2,311.6 | 3,574.9 → 3,726.1 | 7,675.1 → 6,716.2 |

| Pages | Create pages (managed bytes) | Attach XML (managed bytes) | End to end (managed bytes) |
| ---: | ---: | ---: | ---: |
| 1 | 3,450,402 → 952,486 | 2,956,016 → 315,592 | 6,407,115 → 1,268,246 |
| 2 | 3,460,062 → 963,036 | 2,967,912 → 329,904 | 6,428,416 → 1,292,829 |
| 16 | 6,825,826 → 3,561,015 | 6,024,269 → 4,340,360 | 12,851,580 → 7,903,227 |

End-to-end medians and allocations fell on all three workloads. The sixteen-page attachment step took about 4% longer. These are warm Release JIT measurements on one Apple M4 Pro running macOS 27.2.1, SDK 10.0.403 and .NET 10.0.14. [Full samples](results/2026-12-13-font-subsetting/full/raw.csv) · [Subset samples](results/2026-12-13-font-subsetting/subset/raw.csv)

## What changed

Both runs used the same [drawing calls](page-writer/Workloads.cs), [font](../fixtures/fonts/README.md), XML, timestamp and [locked Raitung.Pdf 1.5.0 consumer](page-writer/packages.lock.json). The baseline used the released Blattkern 0.5.1 writer. The second run built the page writer from commit `e30f43e` as a separate assembly. Its project version was still 0.5.2. Raitung continued using its pinned Blattkern 0.5.1 backend for both runs.

All 558 measured batches reproduced their reference bytes. Every hybrid passed veraPDF PDF/A-3b and Mustang, returned the exact 4,963 XML bytes and matched all eight visible fields on the expected pages. The two-page subset carrier also matched the [independent Raitung handoff](../docs/PAGE-WRITING.md#verify-the-released-raitung-handoff) byte for byte.

Poppler 26.07.0 rendered all 19 carrier pages identically at 288 dpi. As a separate check, HarfBuzz’s fallback shaper read each embedded subset. Its glyph IDs matched the PDF’s `CIDToGIDMap`, and its advances matched the original font for every drawn character.

## Reproduce

Follow the [benchmark prerequisites](PAGE-WRITING.md#reproduce-the-run), including setting `MUSTANG_JAR`. From the repository root, run the following commands at the measured revision. Each output directory must be new or empty.

```sh
python3 benchmarks/page-writer/run.py artifacts/full
python3 benchmarks/page-writer/run.py artifacts/subset --subset
for workload in one-page two-page sixteen-page; do
    pdftoppm -r 288 "artifacts/full/$workload/carrier.pdf" > artifacts/full.ppm
    pdftoppm -r 288 "artifacts/subset/$workload/carrier.pdf" > artifacts/subset.ppm
    cmp artifacts/full.ppm artifacts/subset.ppm || exit 1
done
```

To recheck the published evidence without generating PDFs, run `python3 benchmarks/page-writer/analyze.py benchmarks/results/2026-12-13-font-subsetting/subset` and repeat with `full`. The archived Mustang reports omit trailing spaces.
