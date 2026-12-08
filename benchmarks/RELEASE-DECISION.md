# Release decision · 8 December 2026

**Approve the optimized extractor for the existing opt-in Raitung pilot.** Blattkern meets both performance targets on the frozen nine-PDF corpus. The allocation blocker is closed. The package stays at `0.1.0-alpha.1`, with the same supported PDF subset and pilot routing. [Optimized measurements](results/2026-12-08-optimized/summary.md) · [Raw samples](results/2026-12-08-optimized/raw.csv) · [Previous measurements](results/2026-12-08/summary.md)

| Warm open + extract | Previous share of Raitung | Optimized share of Raitung | Target | Result |
| --- | ---: | ---: | ---: | --- |
| Elapsed time | 40.64% | 30.08% | ≤ 50% | Pass |
| Managed allocation on the calling thread | 99.03% | 36.14% | ≤ 50% | Pass |

Each percentage is the geometric mean of nine equally weighted per-fixture ratios, using the Raitung observations from the same run. Both implementations returned the expected invoice for every fixture. The nested name-tree and catalog `/AF` fixture had the highest allocation ratio at 55.15%. It was the only fixture above 50% for allocation. The object-stream, nested-tree and near-limit fixtures individually exceeded 50% for elapsed time. [All nine comparisons](results/2026-12-08-optimized/summary.md#open-and-extract)

## Where allocations fell

| Managed bytes per extraction | Before | After | Pinned Raitung, same run |
| --- | ---: | ---: | ---: |
| Classic PDF, 458-byte invoice | 39,480 | 12,168 | 30,536 |
| Validated pilot, 4,963-byte invoice | 78,568 | 36,472 | 149,616 |
| 1,024 pages, 4,963-byte invoice | 770,152 | 355,816 | 3,668,008 |
| Near-limit PDF, 62,913,801-byte invoice | 197,166,440 | 62,926,776 | 125,858,760 |

The near-limit result is 12,975 allocated bytes above the invoice length. The reader verifies the unfiltered stream’s physical length and budgets before allocating the final array, then copies directly into it. Extraction took 4.48 ms, compared with Raitung’s 8.39 ms in this run and Blattkern’s previous 16.08 ms. Flate streams have an unknown decoded length. Their owned buffer grows as verified bytes arrive, and the reader returns the populated slice directly. The near-limit fixture exercises the unfiltered path. [Stream decoding](../src/Blattkern/PdfStreams.cs) · [Corpus definitions](corpus/README.md)

For memory input the parser reads the caller’s bytes directly. It also reads xref rows, headers and footers in place. File and seekable-stream operations rent an 8 KiB refill buffer and clear it on return. A single xref section supplies the effective index directly. On the classic PDF, open allocations fell from 12,656 to 2,296 bytes and first-list allocations from 13,776 to 5,576 bytes. Nine diagnostic calls per fixture reconciled with the uninstrumented totals. The resulting invoices retained their hashes after the input memory was overwritten. [Before profile](results/2026-12-08/allocation-profile.csv) · [After profile](results/2026-12-08-optimized/allocation-profile.csv) · [Profiling script](profile-extraction.py)

On the validated pilot PDF, listing took 7.66 µs and allocated 11,344 bytes. Appending a 35-byte note took 55.28 µs and allocated 172,910 bytes. On the near-limit PDF the same operations took 3.29 µs and 29.37 ms. Append copies the original PDF into the new destination. [List and append measurements](results/2026-12-08-optimized/summary.md#list-and-append)

## What the measurements cover

The corpus was frozen at `04dcc9a4bd2a0f5096c473663c49164aed46167c`. It covers classic xrefs, predictor and object streams, hybrid xrefs, mixed revisions, nested name trees with catalog associations, the PDF/A-3b pilot, and separate page-count and payload-size cases. The manifest records lengths and SHA-256 hashes for each PDF and invoice. An independent Poppler extraction matched every invoice hash. [Corpus and generation recipe](corpus/README.md) · [Manifest used for this run](results/2026-12-08-optimized/manifest.json)

| Workload | Inside the timed interval | Checks after every batch |
| --- | --- | --- |
| Open + extract | Open the same in-memory PDF afresh, select the invoice and materialize its bytes. Run Raitung’s `HybridPdf.Extract(byte[])` and the pilot’s `ExtractCandidate` directly, alternating which runs first. | Check every returned filename, catalog association, relationship, byte length and SHA-256. |
| List only | First `ListAttachments()` on each pre-opened document. Each call starts with an empty attachment cache. | Compare the number and order of all display names, including duplicates. |
| Append once | Open afresh and append `benchmark-note.txt` with `WriteWithAttachment` to a new memory stream. The returned range uses the destination’s backing array. | Check the exact input prefix and deterministic output hash. Reopen, verify the original invoice and attachment list, and check the new descriptor and payload hash. |

The extractors share one Release JIT process and the same input byte array. Two warm-up batches precede each workload. The next 31 batches contain 64 operations per structural fixture, 16 for the pilot, eight for many pages and one for the near-limit invoice. All 1,116 measured batches passed verification. File I/O, fixture generation, startup, warm-up and correctness checks took place outside the timed interval. The results describe warm in-memory work on this host. Cold start, tail latency, Native AOT performance, Raitung’s routing check and full `HybridPdf.Create` costs were outside this run. [Harness](corpus-runner/Program.cs)

Each raw row records elapsed stopwatch ticks, frequency, allocated bytes and operation count. For each fixture and implementation, take the median of the 31 per-operation batch averages. Divide Blattkern’s median by Raitung’s and take the geometric mean across fixtures separately for each metric. All allocation medians were positive. Any failed verification or missing sample invalidates the run. The same-run classic Raitung median was 17.09 µs and 30,536 bytes, compared with 17.93 µs and 30,536 bytes in the original single-fixture baseline. [Analysis script](analyze.py) · [Original baseline](README.md#original-raitung-extraction-baseline)

## Scope of the prerelease

| Area | Verified scope | Limits and unsupported cases |
| --- | --- | --- |
| Read and discover | Classic, stream and hybrid xrefs, compressed objects, revision chains and linearized input. Bounded traversal of nested EmbeddedFiles trees and catalog `/AF`. Aliases and distinct Filespecs with duplicate display names are preserved. | Encrypted PDFs, conflicting hybrid entries, offset repair, external streams and page-level attachments are outside scope. |
| Decode and list | Unfiltered streams and single FlateDecode, with PNG predictors 10–15 for supported xref rows. Listing reads metadata independently of payload decoding. | Other filter chains and predictor layouts are unsupported. Limits include 64 MiB decoded per stream, 256 MiB decoded per operation and 512 MiB input. |
| Incremental append | PDF 1.4–2.0 registration rules, preservation of the original prefix, caller-supplied catalog XMP replacement and explicit PDF/A-3 mode on a validated carrier. | Signed, encrypted and linearized writes are refused. Limits include 64 MiB per new attachment, 4 MiB replacement XMP and 512 MiB output. |
| Invoice pilot | Verified German EN 16931 invoice, PDF/A-3b carrier and result, and eight visible invoice fields. Raitung retains carrier preflight, invoice validation and visible-text checks. | The adapter admits only the pinned pilot inputs. Rendering, text extraction, PDF/A conversion and general PDF/A validation are outside the library. |
| Package and CLI | .NET 10 library, JIT and Native AOT package consumers on macOS arm64 and Linux x64. Linux x64 was exercised under emulation. | This benchmark run measured performance on macOS arm64. Subsequent Windows, Linux and macOS deployment checks are recorded per [CI run](https://github.com/dariuszparys/blattkern/actions/workflows/ci.yml). |

The reader checks cover input ownership, short reads, cancellation during extraction and the 64 MiB decoded limit. The pilot rerun reproduced the archived invoice PDF byte for byte. The carrier and result passed veraPDF’s PDF/A-3b profile, and the extracted invoice passed the EN 16931 schema, business rules and visible-field checks. [Reader and writer checks](../tests) · [Pilot validation and fixture hashes](../pilot/README.md)

The same optimized NuGet archive passed the extract, append and reopen checks in JIT and Native AOT on macOS arm64 and emulated Linux x64. All four executions produced the same output PDF hash. The Linux native writer also passed qpdf and Poppler checks on 22 layouts after successive and repeat writes. [macOS package report](results/2026-12-08-optimized/package-osx-arm64.json) · [Linux package report](results/2026-12-08-optimized/package-linux-x64.json) · [Deployment check commands](../tests/reports/README.md)

## Reproduce the comparison

The recorded run used Blattkern `0fc226a1757a4c416cc9d6a3dee9e36ae154ba49`, Raitung `57fa70272d86f19f01b3017396a59ae2e59af3d8` and PdfPig `0.1.17-alpha-202612060029-d6339`. It ran on an Apple M4 Pro with 14 cores and 48 GiB RAM, macOS 27.2.1 (26B131), .NET SDK 10.0.403 and .NET runtime 10.0.14. Both extractors used workstation GC, ReadyToRun enabled and tiered compilation disabled. [Environment and package pin](results/2026-12-08-optimized/environment.json) · [Runtime log](results/2026-12-08-optimized/runner.log)

From the Blattkern repository root, use Bash, Git, tar, Python 3.10+ and the .NET 10 SDK. The following commands replay the measured revision in a separate checkout. The runner exports the pinned Raitung revision and checks the resolved PdfPig version. The recorded run used an existing Raitung clone and set `RestoreSources="$HOME/.nuget/packages"` for its populated local package cache.

```sh
git clone . /tmp/blattkern-step5
git -C /tmp/blattkern-step5 checkout --detach 0fc226a1757a4c416cc9d6a3dee9e36ae154ba49
git clone https://github.com/dariuszparys/raitung.git /tmp/raitung-step5
cd /tmp/blattkern-step5
bash benchmarks/run-corpus.sh /tmp/raitung-step5
```

Each run gets a fresh directory under `artifacts/benchmarks/`. To check the committed evidence without rerunning the benchmark, execute the following from the repository root containing the results. The analyzer exits with 0 for a pass, 1 for a measured target miss and 2 for invalid evidence. The optimized run returns 0. [Runner](run-corpus.sh)

```sh
cd benchmarks/results/2026-12-08-optimized
python3 ../../analyze.py raw.csv --manifest manifest.json --samples 31
```

To repeat the allocation profile, run these commands from the repository root containing the profiling script, using the separate Raitung clone created above. Add `--original` to the profiling command to replay the pre-optimization implementation.

```sh
git -C /tmp/raitung-step5 checkout --detach 57fa70272d86f19f01b3017396a59ae2e59af3d8
python3 benchmarks/corpus/prepare.py --output-dir artifacts/benchmarks/corpus
python3 benchmarks/profile-extraction.py artifacts/benchmarks/corpus /tmp/raitung-step5
```
