# PDF attachment benchmarks

The optimized extractor meets both 50% targets on the frozen nine-PDF corpus. Both runs measured open and extract, first listing, and incremental append against the same inputs. [Release decision and reproduction commands](RELEASE-DECISION.md) · [Optimized measurements](results/2026-12-08-optimized/summary.md) · [Raw samples](results/2026-12-08-optimized/raw.csv) · [Pre-optimization measurements](results/2026-12-08/summary.md)

The [font subsetting comparison](FONT-SUBSETTING.md) measures the released 0.5.1 page writer and the development writer with the same Raitung.Pdf 1.5.0 consumer. It reports font, carrier and hybrid sizes, timings and allocations with carrier streams uncompressed. [Original page-writing benchmark](PAGE-WRITING.md) · [Baseline measurements](results/2026-12-11-page-writer/summary.md) · [Raw samples](results/2026-12-11-page-writer/raw.csv)

The [stream compression comparison](STREAM-COMPRESSION.md) measures full and subset fonts with and without FlateDecode. It checks that each pair has the same decoded objects, text positions and rendered pages.

## Original Raitung extraction baseline

On the 1,121-byte classic-xref fixture, Raitung’s `HybridPdf.Extract(byte[])` took **17.93 µs per extraction** and allocated **30,536 managed bytes per extraction** on the calling thread. These are medians of 31 batch averages measured on 2026-12-07. The result covers one warm, in-memory fixture and one implementation. [Raw observations](raitung-classic.csv)

| Input | Bytes | SHA-256 |
| --- | ---: | --- |
| [Classic-xref PDF](../fixtures/classic-invoice.pdf) | 1,121 | `c8a9d07d9100b59e0223b3332c1068d621200d18cc94fdb407488cc3db6782d9` |
| [Extracted factur-x.xml](../fixtures/factur-x.xml) | 458 | `613ef6ad31133c8be9acf813719b41dea43f5c975f0cb4eb1ef90cb9d79a8dde` |

### Reproduce the original baseline

Run from the Blattkern repository root with Bash, Git, tar and the .NET 10 SDK. Supply a local Raitung Git checkout containing the pinned commit. The script exports that revision to a temporary directory, builds the harness there and prints CSV to standard output. It sends build logs to standard error.

```sh
git clone https://github.com/dariuszparys/raitung.git /tmp/raitung-benchmark-source
bash benchmarks/run-raitung-baseline.sh /tmp/raitung-benchmark-source > /tmp/raitung-classic.csv
```

The recorded run used SDK 10.0.403, Microsoft.NETCore.App 10.0.14, Release JIT with `DOTNET_TieredCompilation=0`, macOS 27.2.1 (26B131), arm64, Apple M4 Pro (Mac16,11), 48 GiB RAM. Packages were already cached, so the invocation set `RestoreSources="$HOME/.nuget/packages"`. The Raitung commit is `57fa70272d86f19f01b3017396a59ae2e59af3d8`. Its resolved PdfPig package was `0.1.17-alpha-202612060029-d6339`. [Raitung extractor](https://github.com/dariuszparys/raitung/blob/57fa70272d86f19f01b3017396a59ae2e59af3d8/src/Raitung.Pdf/HybridPdf.cs) · [Package pin](https://github.com/dariuszparys/raitung/blob/57fa70272d86f19f01b3017396a59ae2e59af3d8/Directory.Packages.props)

### What was measured

One process loads the PDF into a byte array and performs 100 warm-up extractions. Each of the next 31 samples times 100 synchronous calls with that same array. Every call opens the PDF afresh and returns the materialized invoice. The harness stores the returned descriptors in a preallocated array, stops timing, then checks every filename and SHA-256 digest. The raw CSV is emitted only after all checks pass. File I/O, process startup, warm-up, validation and reporting are outside the timed interval. [Harness](Program.cs)

For each CSV row, calculate microseconds per extraction as `elapsed_ticks × 1,000,000 / stopwatch_frequency_hz / operations` and managed bytes per extraction as `managed_bytes / operations`. Take the median of each column of batch averages. Times ranged from 16.29 to 23.46 µs per extraction. Every batch allocated 30,536 bytes per extraction using `GC.GetAllocatedBytesForCurrentThread()`.
