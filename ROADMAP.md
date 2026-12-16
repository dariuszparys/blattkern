# Blattkern roadmap

Blattkern 0.6.5 handles inherited page resources and checks retained stream boundaries during PDF/A-3 updates. The [reader corpus](fixtures/corpus/README.md#results) has 20 full passes, 7 documented refusals and 5 known mismatches. The targets below are provisional.

Keep the library dependency-free. Within a package version, identical inputs and drawing calls must produce identical bytes across supported JIT and Native AOT hosts.

## Independent releases

Blattkern ships on its own schedule. Applications decide when to adopt a version.

1. [Separate the Raitung handoff and benchmark from publication (#70)](https://github.com/dariuszparys/blattkern/issues/70).
   Keep the PDF checks and packed consumers mandatory. Run the fixed-version invoice comparisons
   separately on demand and on a schedule. [Raitung owns its upgrade decision](https://github.com/dariuszparys/raitung/issues/97).
2. [Check compatibility with the previous release (#71)](https://github.com/dariuszparys/blattkern/issues/71).
   Start before 1.0 with API comparisons, a previously compiled consumer and fixtures from earlier
   writers. Check attachment identity, page evidence and archival updates independently.

## 0.7.0 Reader compatibility and page evidence

- **Resolve the five unexpected results in the [reader corpus](fixtures/corpus/README.md#results).** Start with the pypdf attachment that `ListFileSpecifications` lists but `ListAttachments` rejects. Review the cross-reference and empty Unicode mapping cases individually. Document any necessary refusals, preserve parser limits and publish the updated [results by operation](fixtures/corpus/RESULTS.md).
- **Report painted vector paths in page evidence.** Give callers a way to distinguish a blank page from one containing outlines but no readable glyphs. Test a two-page invoice with an outlined invoice number against one with a blank second page. Consumers such as [Raitung](https://github.com/dariuszparys/raitung/issues/85) decide how to interpret that evidence. A painted path alone does not establish that it represents text.

## 0.8.0 Images and colour

- **Embed JPEG and PNG images.** Let callers place a logo on several pages while embedding its data once. Check placement and image reuse in a multipage fixture.
- **Draw in RGB and fill rectangles.** Support coloured text, rules and filled areas such as table headers. Keep the current black defaults. Callers remain responsible for layout and pagination.

## 1.0.0 Compatibility across releases

Publish the compatibility policy alongside the [supported features](src/Blattkern/README.md). Cover the public .NET API, CLI output and exit codes, error codes, resource limits and deterministic writing. State which changes require a major version.

Before tagging 1.0, verify the policy with the [compatibility checks](#independent-releases) and the [cross-platform package checks](tests/reports/README.md). Publish the performance baseline.

## Completed work

- [Milestones through 0.4.0](docs/TECHNICAL-SPEC.md#7-implementation-milestones) include the page writer and searchable text.
- The [0.5 series](docs/TECHNICAL-SPEC.md) added per-document parser limits and incremental carrier repairs. [Reader qualification #27](https://github.com/dariuszparys/blattkern/issues/27) established the 32-file corpus and [repeatable fuzz run](fixtures/fuzz/README.md). [Benchmark #28](https://github.com/dariuszparys/blattkern/issues/28) measured page creation and invoice attachment separately and end to end.
- [0.6.0](https://github.com/dariuszparys/blattkern/releases/tag/v0.6.0) added [TrueType subsetting across pages](https://github.com/dariuszparys/blattkern/issues/42) and [lossless stream compression](https://github.com/dariuszparys/blattkern/issues/43). The [font measurements](benchmarks/FONT-SUBSETTING.md) isolate subsetting. The [four-way comparison](benchmarks/STREAM-COMPRESSION.md) reports sizes, timings, allocations and validation results for both changes against the [original baseline](benchmarks/results/2026-12-11-page-writer/summary.md).
