# Blattkern roadmap

The first priority after 0.4.0 is to establish which PDFs the reader handles in practice and what it costs to create a document with the page writer. Those results will guide the next feature and the compatibility promise for 1.0. [Completed milestones through 0.4.0](docs/TECHNICAL-SPEC.md#7-implementation-milestones)

## Qualify the 0.4.x reader and writer

The reader task is complete. The writer benchmarks are open.

- **Reader compatibility.** Done. A corpus of 32 redistributable PDFs from independent producers runs through the public reader API, and the expected and observed results are published. Six files fail at least one reader operation although other readers accept them, which makes them candidates for the next reader change. A repeatable fuzz run covers the parser and retains regression fixtures for confirmed defects. [Corpus results](fixtures/corpus/README.md) · [Fuzz run](fixtures/fuzz/README.md) · [Reader qualification · #27](https://github.com/dariuszparys/blattkern/issues/27)
- **Page-writing performance.** Benchmark one-page, two-page, and longer documents. Measure page creation and Raitung’s attachment step separately, then report end-to-end time, allocations by step, and output sizes. Record how much of each carrier the embedded fonts occupy. Verify the resulting invoice outside the timed interval. [Writer and hybrid benchmarks · #28](https://github.com/dariuszparys/blattkern/issues/28)

This milestone is complete when contributors can reproduce the reader compatibility report, fuzz run, and writer measurements from the repository.

## Choose the next writer feature

The first candidate is smaller generated PDFs. Today the writer embeds the full TrueType font once per used handle, even for a short document. If the benchmarks show that fonts account for a substantial share of the output and a consumer needs smaller files, implement deterministic font subsetting for fonts that permit it. Retain full embedding for fonts that prohibit subsetting. [Font embedding contract](docs/PAGE-WRITING.md#fonts-and-text)

For subsetting, publish the size reduction on the same fixtures and verify that text extraction, placement, and the validated Raitung handoff still pass. Identical inputs and drawing calls must still produce identical bytes across supported JIT and Native AOT hosts within the same package version. If file size is acceptable to consumers, use their reported constraints to select a different improvement.

## Define compatibility for 1.0

Publish what consumers can rely on across upgrades for the public .NET API, CLI output and exit codes, error codes, resource limits, and deterministic writing. Document which changes require a major version.

Before tagging 1.0, exercise a consumer built against the previous release with the candidate library, reopen PDFs produced by that release, and run the cross-platform package checks and the Raitung handoff. Publish the compatibility policy alongside the supported-feature matrix. [Package feature matrix](src/Blattkern/README.md) · [Raitung handoff](docs/PAGE-WRITING.md#verify-the-released-raitung-handoff)
