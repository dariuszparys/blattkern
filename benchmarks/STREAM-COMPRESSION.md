# Page stream compression · 13 December 2026

The sixteen-page hybrid invoice fell from **278,280 to 55,267 bytes** when the writer compressed streams with the same subset font. That saves **80.14%**. Starting from the original 913,685-byte invoice, [font subsetting](FONT-SUBSETTING.md) and [stream compression](https://github.com/dariuszparys/blattkern/issues/43) together saved **93.95%**.

## File sizes

Each pair shows bytes **without → with compression**. The carrier is the PDF before Raitung attaches the XML. The font column counts the stored program bytes. Both sides of each row decode to the same font program.

| Font | Pages | Stored font | Carrier | Hybrid |
| --- | ---: | ---: | ---: | ---: |
| Full | 1 | 656,568 → 418,171 | 660,736 → 421,044 | 670,611 → 430,919 |
| Full | 2 | 656,568 → 418,171 | 661,092 → 421,431 | 670,967 → 431,306 |
| Full | 16 | 656,568 → 418,171 | 903,810 → 449,502 | 913,685 → 459,377 |
| Subset | 1 | 19,412 → 12,929 | 23,598 → 15,820 | 33,471 → 25,693 |
| Subset | 2 | 19,540 → 12,990 | 24,082 → 16,268 | 33,955 → 26,141 |
| Subset | 16 | 21,144 → 14,045 | 268,405 → 45,394 | 278,280 → 55,267 |

On one page, the subset font accounts for 6,483 of the 7,778 bytes saved on the carrier. On sixteen pages, the largest savings come from the repeating activity rows. The carrier data outside the font shrank from 247,261 to 31,349 bytes.

## Time and allocations

With subset fonts, the end-to-end medians increased by 138 µs on one page, 157 µs on two pages and 63 µs on sixteen pages. Managed allocations fell on all three. Full embedding has a larger time cost. Compressing the 656,568-byte Lato font adds about 9–10 ms to page creation. This matters when a font allows embedding but forbids subsetting.

Each time is the median of 31 batch averages per operation in microseconds. The end-to-end measurement times page creation and attachment in one interval. The columns use the same **without → with** order as the file sizes.

| Font | Pages | Create pages (µs) | Attach XML (µs) | End to end (µs) |
| --- | ---: | ---: | ---: | ---: |
| Full | 1 | 570.3 → 10,089.5 | 565.2 → 358.1 | 1,182.6 → 10,551.7 |
| Full | 2 | 577.4 → 10,070.1 | 575.6 → 374.3 | 1,185.1 → 10,547.3 |
| Full | 16 | 3,072.4 → 12,944.2 | 4,042.6 → 3,808.2 | 8,492.8 → 17,172.0 |
| Subset | 1 | 367.5 → 373.4 | 157.9 → 162.4 | 531.9 → 670.0 |
| Subset | 2 | 368.4 → 353.0 | 168.8 → 174.5 | 541.9 → 698.7 |
| Subset | 16 | 2,478.9 → 3,215.0 | 3,808.0 → 3,478.0 | 6,880.1 → 6,943.3 |

| Font | Pages | Create pages (managed bytes) | Attach XML (managed bytes) | End to end (managed bytes) |
| --- | ---: | ---: | ---: | ---: |
| Full | 1 | 3,450,376 → 2,491,572 | 2,956,016 → 1,668,504 | 6,407,166 → 4,161,362 |
| Full | 2 | 3,460,194 → 2,498,249 | 2,967,912 → 1,681,448 | 6,428,544 → 4,180,430 |
| Full | 16 | 6,825,729 → 4,519,456 | 6,024,269 → 5,097,348 | 12,851,602 → 9,618,554 |
| Subset | 1 | 952,486 → 921,636 | 315,592 → 278,000 | 1,268,246 → 1,199,598 |
| Subset | 2 | 963,036 → 932,744 | 329,904 → 292,792 | 1,292,829 → 1,225,558 |
| Subset | 16 | 3,561,025 → 2,935,993 | 4,340,360 → 3,826,260 | 7,903,227 → 6,762,600 |

The [benchmark](PAGE-WRITING.md#what-the-measurements-cover) used a warm Release JIT process per configuration, two warm-up batches and 16 operations per batch for short invoices or eight for the long one. Allocations cover the calling thread. All runs used the same Apple M4 Pro, macOS 27.2.1, SDK 10.0.403 and .NET 10.0.14. Host load varied between runs. Small time differences may reflect that variation.

## What ran

The [runner](page-writer/run.py) used commit `9a418b7`, the same [drawing calls](page-writer/Workloads.cs), Lato file, XML and fixed timestamp, and the same [Raitung.Pdf 1.5.0 consumer](page-writer/packages.lock.json) with Blattkern 0.5.1 for attachment. The controls change only the temporary benchmark build. The library has no public compression or subsetting switch.

| Configuration | Page writer | Evidence |
| --- | --- | --- |
| Full | Released Blattkern 0.5.1 | [Summary and validators](results/2026-12-13-stream-compression/full/summary.md) · [Samples](results/2026-12-13-stream-compression/full/raw.csv) |
| Full with Flate | Candidate with the 0.5.1 `PdfPageFont.cs` | [Summary and validators](results/2026-12-13-stream-compression/full-flate/summary.md) · [Samples](results/2026-12-13-stream-compression/full-flate/raw.csv) |
| Subset | Candidate with the 0.5.1 `PdfPageWriter.cs` | [Summary and validators](results/2026-12-13-stream-compression/subset/summary.md) · [Samples](results/2026-12-13-stream-compression/subset/raw.csv) |
| Subset with Flate | Unmodified candidate | [Summary and validators](results/2026-12-13-stream-compression/subset-flate/summary.md) · [Samples](results/2026-12-13-stream-compression/subset-flate/raw.csv) |

Both uncompressed configurations reproduced the carrier and hybrid hashes from [issue #42](FONT-SUBSETTING.md). For each pair, qpdf 12.4.3 opened the carriers with recovery disabled and returned identical decoded objects after excluding the trailer IDs. Poppler 26.07.0 returned identical text and bounding boxes and rendered identical pixels at 288 dpi. All 19 pages also rendered identically between the full uncompressed baseline and the combined writer.

All 1,116 measured batches reproduced their checked outputs. Each hybrid preserved the original carrier prefix, returned the exact 4,963 XML bytes and matched all eight fields on the expected pages. All 12 hybrids passed veraPDF PDF/A-3b and Mustang. The two-page combined carrier and invoice also matched the [source and packed Raitung 1.2.0 handoffs](../docs/PAGE-WRITING.md#verify-the-released-raitung-handoff) byte for byte. Archived Mustang reports omit trailing spaces.

## Reproduce

Follow the [benchmark prerequisites](PAGE-WRITING.md#reproduce-the-run), including setting `MUSTANG_JAR`. Use a checkout containing the 0.5.1 commit `8434af4` for the two controls. The comparisons require qpdf, pdftotext and pdftoppm. Start with new or empty output directories.

```sh
python3 benchmarks/page-writer/run.py artifacts/full
python3 benchmarks/page-writer/run.py artifacts/full-flate --compression
python3 benchmarks/page-writer/run.py artifacts/subset --subset
python3 benchmarks/page-writer/run.py artifacts/subset-flate --subset --compression
python3 benchmarks/page-writer/compare_streams.py artifacts/full artifacts/full-flate
python3 benchmarks/page-writer/compare_streams.py artifacts/subset artifacts/subset-flate
```

To recheck the archived samples and validator reports without generating new PDFs, run the following from the repository root.

```sh
for run in benchmarks/results/2026-12-13-stream-compression/*; do
    python3 benchmarks/page-writer/analyze.py "$run" || exit 1
done
```
