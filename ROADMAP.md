# Blattkern roadmap

Our goal is to help .NET applications keep a readable PDF and the files behind it together.
An engineer who receives a test report should be able to read the result in a PDF viewer,
recover the original measurements and check the calculation years later, even if the system
that produced the report is gone.

## Current focus

**Make it easy to create a PDF/A-3b report with its source data.** A developer should be able
to create searchable pages, attach a CSV file as data and include the test procedure as a
supplement. Blattkern should produce the standard archival metadata from the values the
developer supplies, so a simple report needs no handwritten XML. Applications stay in
control of custom metadata. An independent validator checks the finished PDF.

## Next

**Add a set of files in one update.** A lab may collect dozens of readings for a single
report. It should be able to attach them together, catch conflicting names before publishing
and keep the original PDF bytes and earlier attachments intact.

**Help recipients tell files apart.** When two attachments have the same name, a recipient
should be able to compare their descriptions, roles and recorded dates, then extract the
exact file they chose. A missing date should stay unknown.

## Longer-term direction

**Work with reports from more tools.** When a PDF cannot be updated safely, show which page,
font or attachment stands in the way. Let the caller choose a repair when it can preserve
the appearance of the page. If a plot consists of drawn paths, report that it contains
graphics even when there is no text to extract.

**Make new reports easier to read.** Let applications place photographs and diagrams, reuse
a logo across pages and use colour to distinguish results. Applications choose the layout
and page breaks.

## Ongoing priorities

- **Keep processing local.** Work offline with the .NET runtime alone, including in trimmed
  and Native AOT applications. Keep resource use bounded on unfamiliar PDFs.
- **Keep output reproducible.** Within a package version, identical inputs, options and
  drawing calls should produce identical bytes across supported JIT and Native AOT hosts.
- **Keep upgrades predictable.** Test earlier documents and compiled applications against
  new releases. Explain changes to supported inputs and limits.

[Planned releases](https://github.com/dariuszparys/blattkern/milestones) ·
[Supported inputs](https://github.com/dariuszparys/blattkern/blob/main/src/Blattkern/README.md#supported-input) ·
[Technical specification](https://github.com/dariuszparys/blattkern/blob/main/docs/TECHNICAL-SPEC.md) ·
[Release history](https://github.com/dariuszparys/blattkern/releases)
