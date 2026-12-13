# Blattkern roadmap

The next release after [0.5.2](https://www.nuget.org/packages/Blattkern/0.5.2) focuses on smaller generated PDFs. The targets after 0.6.0 are provisional.

## 0.6.0 Smaller generated PDFs

In the [page-writing benchmark](benchmarks/PAGE-WRITING.md), the one-page invoice uses 54 distinct characters. The embedded font accounts for 99.37% of the PDF before the XML is attached. On sixteen pages, the content and other data outside the font occupy another 247,242 bytes.

- [**Subset TrueType fonts across pages** #42](https://github.com/dariuszparys/blattkern/issues/42). The development writer shares one subset per used handle and retains the full font when required. [Measurements with compression held constant](benchmarks/FONT-SUBSETTING.md)
- [**Compress generated PDF streams** #43](https://github.com/dariuszparys/blattkern/issues/43). The development writer compresses page content, font programs and mapping streams when the complete stream object shrinks. Incremental updates preserve the original bytes.

The [four-way comparison](benchmarks/STREAM-COMPRESSION.md) measures each change separately and both together on the one-, two- and sixteen-page invoices. It includes file sizes, elapsed time, managed allocations, rendering and text checks, and veraPDF and Mustang results for the [Raitung invoices](docs/PAGE-WRITING.md#verify-the-released-raitung-handoff). [Original baseline](benchmarks/results/2026-12-11-page-writer/summary.md)

Keep the library dependency-free. Within a package version, identical inputs and drawing calls must produce identical bytes across supported JIT and Native AOT hosts.

## 0.7.0 Reader compatibility and page evidence

- **Resolve the six unexpected results in the [reader corpus](fixtures/corpus/README.md#results).** Start with the pypdf attachment that `ListFileSpecifications` lists but `ListAttachments` rejects. Review the header, cross-reference and empty Unicode mapping cases individually. Document any necessary refusals, preserve parser limits and publish the updated [results by operation](fixtures/corpus/RESULTS.md).
- **Report painted vector paths in page evidence.** Give callers a way to distinguish a blank page from one containing outlines but no readable glyphs. Test a two-page invoice with an outlined invoice number against one with a blank second page. [Raitung](https://github.com/dariuszparys/raitung/blob/main/ROADMAP.md#backlog) can use that evidence to decide when a missing value is impossible to check. A painted path alone does not establish that it represents text.

## 0.8.0 Images and colour

- **Embed JPEG and PNG images.** Let callers place a logo on several pages while embedding its data once. Check placement and image reuse in a multipage fixture.
- **Draw in RGB and fill rectangles.** Support coloured text, rules and filled areas such as table headers. Keep the current black defaults. Callers remain responsible for layout and pagination.

## 1.0.0 Compatibility across releases

Publish the compatibility policy alongside the [supported features](src/Blattkern/README.md). Cover the public .NET API, CLI output and exit codes, error codes, resource limits and deterministic writing. State which changes require a major version.

Automate API comparisons against the previous release. Run a consumer built against that release with the candidate library and reopen PDFs produced by the previous writer. Before tagging 1.0, run the [cross-platform package checks](tests/reports/README.md) and the Raitung handoff, and publish the performance baseline.

## Completed work

- [Milestones through 0.4.0](docs/TECHNICAL-SPEC.md#7-implementation-milestones) include the page writer and searchable text.
- The [0.5 series](docs/TECHNICAL-SPEC.md) added per-document parser limits and incremental carrier repairs. [Reader qualification #27](https://github.com/dariuszparys/blattkern/issues/27) established the 32-file corpus and [repeatable fuzz run](fixtures/fuzz/README.md). [Benchmark #28](https://github.com/dariuszparys/blattkern/issues/28) measured page creation and invoice attachment separately and end to end.
