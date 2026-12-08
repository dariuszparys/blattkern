# Release decision · 8 December 2026

**Keep Blattkern 0.1.0-alpha.1 experimental and retain the opt-in Raitung pilot.** All nine fixtures produced the expected invoice with both extractors. Blattkern met the elapsed-time target and missed the managed-allocation target. Optimize extraction allocations and repeat the same corpus before promoting the package or broadening the pilot. [Per-fixture measurements](results/2026-12-08/summary.md) · [Raw samples](results/2026-12-08/raw.csv)

| Warm open + extract | Blattkern as a share of Raitung | Target | Decision |
| --- | ---: | ---: | --- |
| Elapsed time | 40.64% | ≤ 50% | Pass |
| Managed bytes allocated on the calling thread | 99.03% | ≤ 50% | Miss |

The 1,024-page fixture had the largest time reduction, from 2,391.75 to 166.81 µs per extraction. The near-limit fixture reversed that result. Materializing its 62,913,801-byte invoice took 16.08 ms and allocated 197.17 MB with Blattkern, compared with 9.68 ms and 125.86 MB with Raitung. Even on the 458-byte classic invoice, Blattkern allocated 39,480 bytes to Raitung’s 30,536. The nine fixtures carry equal weight.

On the validated pilot PDF, listing took 7.63 µs and allocated 19,544 bytes. Appending a 35-byte note took 58.98 µs and allocated 209,918 bytes. On the near-limit PDF the same operations took 3.63 µs and 29.72 ms, respectively. Listing reads attachment descriptors. Incremental append also copies the entire input prefix into the destination. The full table reports both costs on all nine fixtures. [List and append measurements](results/2026-12-08/summary.md#list-and-append)

## Where extraction allocates

A separate diagnostic measured managed bytes on the calling thread at each stage of the Blattkern pilot extractor. Nine calls per fixture after two warm-ups gave identical results. The phase totals matched both an uninstrumented call and the corpus medians. This diagnostic ran after the timed comparison. [Allocation samples](results/2026-12-08/allocation-profile.csv) · [Profiling script](profile-extraction.py)

| Bytes per extraction | Classic invoice | Near-limit invoice |
| --- | ---: | ---: |
| Open PDF | 12,656 | 15,624 |
| List attachments | 13,776 | 14,408 |
| Select invoice | 1,168 | 1,168 |
| Create destination stream | 64 | 64 |
| Copy attachment into growing destination | 11,272 | 134,221,288 |
| Materialize final byte array with `ToArray()` | 488 | 62,913,832 |
| Construct result and dispose | 56 | 56 |
| **Total** | **39,480** | **197,166,440** |

With an exact-capacity destination allocated before the copy, the near-limit copy itself allocated 11,416 bytes. Growing the default memory stream therefore accounted for 134,209,872 bytes. Growth and the final array together accounted for 99.98% of this fixture’s allocation. On the classic input, opening, listing and copying each construct an 8 KiB parser buffer, totalling 24,576 bytes of buffer storage. These are the first two optimization targets. Any change must still respect decoded stream limits and reproduce the same invoice bytes. [Pilot extraction](../pilot/RaitungPilot.cs) · [Document operations](../src/Blattkern/PdfDocument.cs) · [Parser buffer](../src/Blattkern/PdfSyntax.cs)

## What the measurements cover

The corpus was frozen at `04dcc9a4bd2a0f5096c473663c49164aed46167c`. It covers classic xrefs, predictor and object streams, hybrid xrefs, mixed revisions, nested name trees with catalog associations, the PDF/A-3b pilot, and separate page-count and payload-size cases. The manifest records lengths and SHA-256 hashes for each PDF and invoice. An independent Poppler extraction matched every invoice hash. [Corpus and generation recipe](corpus/README.md) · [Manifest used for this run](results/2026-12-08/manifest.json)

| Workload | Inside the timed interval | Checks after every batch |
| --- | --- | --- |
| Open + extract | Open the same in-memory PDF afresh, select the invoice and materialize its bytes. Run Raitung’s `HybridPdf.Extract(byte[])` and the pilot’s `ExtractCandidate` directly, alternating which runs first. | Check every returned filename, catalog association, relationship, byte length and SHA-256. |
| List only | First `ListAttachments()` on each pre-opened document. Each call starts with an empty attachment cache. | Compare the number and order of all display names, including duplicates. |
| Append once | Open afresh and append `benchmark-note.txt` with `WriteWithAttachment` to a new memory stream. The returned range uses the destination’s backing array. | Check the exact input prefix and deterministic output hash. Reopen, verify the original invoice and attachment list, and check the new descriptor and payload hash. |

The extractors share one Release JIT process and the same input byte array. Two warm-up batches precede each workload. The next 31 batches contain 64 operations per structural fixture, 16 for the pilot, eight for many pages and one for the near-limit invoice. All 1,116 measured batches passed verification. File I/O, fixture generation, startup, warm-up and correctness checks took place outside the timed interval. The results describe warm in-memory work on this host. Cold start, tail latency, Native AOT performance, Raitung’s routing check and full `HybridPdf.Create` costs were outside this run. [Harness](corpus-runner/Program.cs)

Each raw row records elapsed stopwatch ticks, frequency, allocated bytes and operation count. For each fixture and implementation, take the median of the 31 per-operation batch averages. Divide Blattkern’s median by Raitung’s and take the geometric mean across fixtures separately for each metric. All allocation medians were positive. Any failed verification or missing sample invalidates the run. The same-run classic Raitung median was 17.85 µs and 30,536 bytes, compared with 17.93 µs and 30,536 bytes in the original single-fixture baseline. [Analysis script](analyze.py) · [Original baseline](README.md#original-raitung-extraction-baseline)

## Feature matrix for the experimental release

| Area | Verified scope | Limits and unsupported cases |
| --- | --- | --- |
| Read and discover | Classic, stream and hybrid xrefs, compressed objects, revision chains and linearized input. Bounded traversal of nested EmbeddedFiles trees and catalog `/AF`. Aliases and distinct Filespecs with duplicate display names are preserved. | Encrypted PDFs, conflicting hybrid entries, offset repair, external streams and page-level attachments are outside scope. |
| Decode and list | Unfiltered streams and single FlateDecode, with PNG predictors 10–15 for supported xref rows. Listing reads metadata independently of payload decoding. | Other filter chains and predictor layouts are unsupported. Limits include 64 MiB decoded per stream, 256 MiB decoded per operation and 512 MiB input. |
| Incremental append | PDF 1.4–2.0 registration rules, preservation of the original prefix, caller-supplied catalog XMP replacement and explicit PDF/A-3 mode on a validated carrier. | Signed, encrypted and linearized writes are refused. Limits include 64 MiB per new attachment, 4 MiB replacement XMP and 512 MiB output. |
| Invoice pilot | Verified German EN 16931 invoice, PDF/A-3b carrier and result, and eight visible invoice fields. Raitung retains carrier preflight, invoice validation and visible-text checks. | The adapter admits only the pinned pilot inputs. Rendering, text extraction, PDF/A conversion and general PDF/A validation are outside the library. |
| Package and CLI | .NET 10 library, JIT and Native AOT package consumers on macOS arm64 and Linux x64. Linux x64 was exercised under emulation. | Windows deployment and cross-platform performance have no recorded results. |

The reader checks cover the structural cases and refusal paths. The writer suite appends twice and independently checks the resulting files with qpdf and Poppler. The two veraPDF reports, extracted-invoice validation and package-consumer results are retained with the pilot. [Reader and writer checks](../tests) · [Pilot validation](../pilot/README.md) · [Package-consumer results](../tests/reports/README.md)

## Reproduce the comparison

The recorded run used Blattkern `3a9960b3bdfcda45ef11505d02d0dd06141e0b9f`, Raitung `57fa70272d86f19f01b3017396a59ae2e59af3d8` and PdfPig `0.1.17-alpha-202612060029-d6339`. It ran on an Apple M4 Pro with 14 cores and 48 GiB RAM, macOS 27.2.1 (26B131), .NET SDK 10.0.403 and .NET runtime 10.0.14. Both extractors used workstation GC, ReadyToRun enabled and tiered compilation disabled. [Environment and package pin](results/2026-12-08/environment.json) · [Runtime log](results/2026-12-08/runner.log)

From the Blattkern repository root, use Bash, Git, tar, Python 3.10+ and the .NET 10 SDK. The following commands replay the measured revision in a separate checkout. The runner exports the pinned Raitung revision and checks the resolved PdfPig version. The recorded run used an existing Raitung clone and set `RestoreSources="$HOME/.nuget/packages"` for its populated local package cache.

```sh
git clone . /tmp/blattkern-step5
git -C /tmp/blattkern-step5 checkout --detach 3a9960b3bdfcda45ef11505d02d0dd06141e0b9f
git clone https://github.com/dariuszparys/raitung.git /tmp/raitung-step5
cd /tmp/blattkern-step5
bash benchmarks/run-corpus.sh /tmp/raitung-step5
```

Each run gets a fresh directory under `artifacts/benchmarks/`. To check the committed evidence without rerunning the benchmark, execute the following from the repository root containing the results. The analyzer exits with 0 for a pass, 1 for a measured target miss (the expected result here) and 2 for invalid evidence. [Runner](run-corpus.sh)

```sh
cd benchmarks/results/2026-12-08
python3 ../../analyze.py raw.csv --manifest manifest.json --samples 31
```

To repeat the allocation profile, run these commands from the repository root containing the profiling script, using the separate Raitung clone created above.

```sh
git -C /tmp/raitung-step5 checkout --detach 57fa70272d86f19f01b3017396a59ae2e59af3d8
python3 benchmarks/corpus/prepare.py --output-dir artifacts/benchmarks/corpus
python3 benchmarks/profile-extraction.py artifacts/benchmarks/corpus /tmp/raitung-step5
```
