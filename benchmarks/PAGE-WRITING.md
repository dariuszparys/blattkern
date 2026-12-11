# Page-writing and hybrid invoice benchmark · 11 December 2026

**The embedded font program is 99.4% of a one-page carrier, and font subsetting is the recommended next writer feature.** Creating a one-page or two-page invoice and attaching its XML takes about 0.95 ms end to end, so elapsed time gives no reason to change the writer. The run measured the released Blattkern 0.5.1 page writer and the released Raitung.Pdf 1.5.0 hybrid writer on three invoice workloads. [Measurements](results/2026-12-11-page-writer/summary.md) · [Raw samples](results/2026-12-11-page-writer/raw.csv) · [Benchmark task · #28](https://github.com/dariuszparys/blattkern/issues/28)

| Workload | Create pages | Attach invoice | End to end | Carrier bytes | Font share of carrier | Hybrid bytes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| One page, 195 glyphs | 460.5 µs | 476.1 µs | 953.6 µs | 660,736 | 99.37% | 670,611 |
| Two pages, 209 glyphs | 463.1 µs | 488.6 µs | 953.5 µs | 661,092 | 99.32% | 670,967 |
| Sixteen pages, 41,990 glyphs | 2,437.8 µs | 3,372.9 µs | 6,044.8 µs | 903,810 | 72.64% | 913,685 |

Each time is the median of 31 batch averages per operation. End to end is a separate measurement of both steps in one timed interval. All 279 measured batches reproduced the checked output byte for byte.

## Font subsetting decision

The roadmap makes font subsetting depend on two conditions: fonts account for a substantial share of the output, and a consumer needs smaller files. The measurements settle the first condition. [Roadmap](../ROADMAP.md#choose-the-next-writer-feature)

- **Size.** Every carrier contains the full 656,568-byte Lato Regular program. Everything else in the one-page carrier occupies 4,168 bytes, and in the sixteen-page carrier 247,242 bytes. The attachment step appends 9,875 bytes, so the font is still 97.91% of the one-page hybrid invoice.
- **Unused font data.** The workloads draw between 54 and 66 distinct characters. The font holds 3,023 glyphs. Its `glyf` outlines occupy 60.62% of the font and its `GPOS` positioning table 32.07%. The writer applies no kerning or shaping, so it reads neither `GPOS` nor `GSUB`. [Font and text contract](../docs/PAGE-WRITING.md#fonts-and-text)
- **Consumer.** Raitung.Pdf.Rendering 1.5.0 registers one bundled font for each invoice it renders. That font has the same SHA-256 as the benchmark font, so each rendered invoice starts at about 657 KB before its content. [Raitung renderer](https://github.com/dariuszparys/raitung/blob/v1.5.0/src/Raitung.Pdf.Rendering/InvoicePdfRenderer.cs)

The run measured the size of full embedding. It did not build a subset, so the achievable reduction is still unmeasured. The font share is its upper limit: 99.37% for one page and 72.64% for sixteen pages. Raitung has not yet stated a size limit for rendered invoices. If the current size is acceptable to its users, the roadmap’s alternative applies and their constraints select a different improvement.

Elapsed time and allocations do not argue for or against subsetting on their own. Page creation allocates 3,450,319 bytes for the one-page carrier, 5.22 times its size, and 6,826,019 bytes for the sixteen-page carrier. The benchmark does not separate font handling from drawing within the page-creation step. When subsetting is implemented, rerun these workloads to publish the size reduction and the change in time and allocations.

| Managed bytes per operation | Create pages | Attach invoice | End to end |
| --- | ---: | ---: | ---: |
| One page | 3,450,319 | 2,955,960 | 6,407,103 |
| Two pages | 3,460,096 | 2,968,132 | 6,428,410 |
| Sixteen pages | 6,826,019 | 6,024,269 | 12,851,514 |

## What the measurements cover

Every workload registers the pinned font once, draws on A4 pages and shows the eight values that Raitung compares with the invoice XML. The font bytes and the XML are loaded before timing. [Workload definitions](page-writer/Workloads.cs) · [Font fixture](../fixtures/fonts/README.md) · [Invoice XML](../pilot/fixtures/factur-x.xml)

| Workload | Content |
| --- | --- |
| `one-page` | The handoff invoice with its totals below the seller details. 12 text runs and 2 lines. |
| `two-page` | The carrier of the released Raitung handoff check, drawn by the same code. 13 text runs and 2 lines. |
| `sixteen-page` | The seller page, 14 pages of a synthetic 560-row activity report and the totals page. 1,749 text runs and 30 lines. |

| Step | Inside the timed interval |
| --- | --- |
| Create pages | Create a `PdfDocumentBuilder`, register the font, add the pages, draw every run and line, and call `Finish`. |
| Attach invoice | Call `HybridPdf.Create` with the finished carrier, the XML and a fixed timestamp. The call includes Raitung’s preflight check. |
| End to end | Create the pages and pass the result directly to `HybridPdf.Create`. |

One Release JIT process runs both libraries from their NuGet packages. Raitung.Pdf 1.5.0 depends on exactly Blattkern 0.5.1, so the same backend writes the pages and attaches the invoice. The harness checks the release commit of both loaded assemblies. Two warm-up batches precede 31 measured batches of each step. A batch contains 16 operations for the one-page and two-page workloads and 8 for the sixteen-page workload. Every sample visits all workloads and steps in rotating order. The harness collects the heap before each batch, and collections triggered by the batch stay inside the interval. Allocations are the bytes allocated on the calling thread. [Harness](page-writer/Program.cs) · [Locked packages](page-writer/packages.lock.json)

The checks run outside the timed interval:

- **Before timing.** For each workload, the harness creates one reference carrier and hybrid invoice and applies the checks of the Raitung handoff. The carrier must pass `HybridPdf.Check` with readable pages and no attachment. The invoice must return the exact XML as its associated `factur-x.xml`, and Raitung must find all eight fields in the text of the expected pages. [Shared handoff checks](../tests/RaitungHandoff/HandoffChecks.cs)
- **After every batch.** The harness compares each output with the reference bytes. A difference invalidates the sample.
- **After the run.** veraPDF validates each reference invoice against PDF/A-3b, and Mustang validates the PDF and its embedded invoice. All three invoices passed. [Validation routine](../tests/handoff_conformance.py) · [Validator pins](results/2026-12-11-page-writer/validation.json)

The font share divides the stream length of the font program referenced by `/FontFile2` by the carrier length. The two-page carrier has the same SHA-256 as the carrier of the handoff check, `ea5623fadcebfebcb752c94344a3917d0b33e42d91f6b74c144d34396b403331`. The results directory records sizes and hashes for each carrier and invoice in place of the PDFs. [Sizes, hashes and field matches](results/2026-12-11-page-writer/outputs.json)

The results describe warm in-memory work with one font on one host. Cold start, tail latency, Native AOT performance, file I/O, several fonts per document, and Raitung’s rendering of an invoice model into drawing calls were outside this run.

## Reproduce the run

The recorded run used an Apple M5 Pro with 18 cores and 64 GiB RAM, macOS 27.2 (26B123), .NET SDK 10.0.114 and .NET runtime 10.0.14. Both steps used workstation GC, ReadyToRun enabled and tiered compilation disabled. [Environment and package hashes](results/2026-12-11-page-writer/environment.json) · [Runtime log](results/2026-12-11-page-writer/runner.log)

You need Git, tar, Python 3.10 or later, the .NET 10 SDK, access to nuget.org and a running Docker engine with Linux amd64 image support. The runner measures the committed revision, so commit any change to the harness first.

1. From the repository root, download the pinned Mustang CLI and set `MUSTANG_JAR` to its absolute path. The validator checks the jar’s SHA-256.

   ```sh
   mkdir -p artifacts
   curl -fL -o artifacts/Mustang-CLI-2.26.0.jar https://github.com/ZUGFeRD/mustangproject/releases/download/core-2.26.0/Mustang-CLI-2.26.0.jar
   export MUSTANG_JAR="$PWD/artifacts/Mustang-CLI-2.26.0.jar"
   ```

2. Run the benchmark.

   ```sh
   python3 benchmarks/page-writer/run.py
   ```

   The runner restores the locked packages, measures the three workloads, runs both validators and writes `summary.md`. Each run gets a new directory under `artifacts/benchmarks/`, and the runner prints its path. To choose the directory, pass a new or empty directory as the argument. Each workload’s subdirectory contains `carrier.pdf`, `invoice.pdf` and the validator reports. The runner exits with 0 when the evidence is complete and every check passed. [Runner](page-writer/run.py)

To check the committed evidence without rerunning the benchmark, run the analysis from the repository root. It requires the environment record and checks samples and validator reports for all three workloads. It exits with 0 for valid evidence and 2 for incomplete or invalid evidence. [Analysis script](page-writer/analyze.py)

```sh
python3 benchmarks/page-writer/analyze.py benchmarks/results/2026-12-11-page-writer --samples 31
```
