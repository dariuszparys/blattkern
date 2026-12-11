# Blattkern roadmap

The first priority after 0.4.0 is to establish which PDFs the reader handles in practice and what it costs to create a document with the page writer. Those results will guide the next feature and the compatibility promise for 1.0. [Completed milestones through 0.4.0](docs/TECHNICAL-SPEC.md#7-implementation-milestones)

## Qualify the 0.4.x reader and writer

Both tasks are complete.

- **Reader compatibility.** Done. A corpus of 32 redistributable PDFs from independent producers runs through the public reader API, and the expected and observed results are published. Six files fail at least one reader operation although other readers accept them, which makes them candidates for the next reader change. A repeatable fuzz run covers the parser and retains regression fixtures for confirmed defects. [Corpus results](fixtures/corpus/README.md) · [Fuzz run](fixtures/fuzz/README.md) · [Reader qualification · #27](https://github.com/dariuszparys/blattkern/issues/27)
- **Page-writing performance.** Done. A benchmark measures page creation and Raitung’s attachment step separately and end to end on one-page, two-page, and sixteen-page invoices, with allocations by step and output sizes. Creating a one-page hybrid invoice takes about 0.95 ms. The embedded font program occupies 99.4% of the one-page carrier and 72.6% of the sixteen-page carrier. Raitung’s checks, veraPDF, and Mustang verify each invoice outside the timed interval. [Benchmark results](benchmarks/PAGE-WRITING.md) · [Writer and hybrid benchmarks · #28](https://github.com/dariuszparys/blattkern/issues/28)

Contributors can reproduce the reader compatibility report, fuzz run, and writer measurements from the repository.

## Choose the next writer feature

The recommended next feature is smaller generated PDFs. Today the writer embeds the full TrueType font once per used handle, even for a short document. In the benchmark, the font program occupies 656,568 of the 660,736 bytes of a one-page invoice carrier, and Raitung’s invoice renderer embeds the same font in every invoice. Implement deterministic font subsetting for fonts that permit it. Retain full embedding for fonts that prohibit subsetting. [Measured font share](benchmarks/PAGE-WRITING.md#font-subsetting-decision) · [Font embedding contract](docs/PAGE-WRITING.md#fonts-and-text)

For subsetting, publish the size reduction on the benchmark workloads and verify that text extraction, placement, and the validated Raitung handoff still pass. Identical inputs and drawing calls must still produce identical bytes across supported JIT and Native AOT hosts within the same package version. Raitung has not yet reported a size limit for rendered invoices. If the current file size is acceptable to consumers, use their reported constraints to select a different improvement.

## Define compatibility for 1.0

Publish what consumers can rely on across upgrades for the public .NET API, CLI output and exit codes, error codes, resource limits, and deterministic writing. Document which changes require a major version.

Before tagging 1.0, exercise a consumer built against the previous release with the candidate library, reopen PDFs produced by that release, and run the cross-platform package checks and the Raitung handoff. Publish the compatibility policy alongside the supported-feature matrix. [Package feature matrix](src/Blattkern/README.md) · [Raitung handoff](docs/PAGE-WRITING.md#verify-the-released-raitung-handoff)
