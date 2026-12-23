# Blattkern roadmap

Every figure in a report should lead back to the data behind it. Years later, a reader who
doubts a number, a table or a chart should be able to recover the exact measurements it came
from, using only the PDF. Blattkern gives .NET applications the means to write such reports
and to read them again, offline and without the system that produced them.

## Current focus

**Link data to the page it explains.** An engineer looks at a pressure curve on page 12 and
recovers the readings behind that page, without searching through forty attached files. An
application should be able to record the link when it attaches the readings and list the files
that belong to a page when it opens the report again.

## Next

**Help recipients tell files apart.** When two attachments have the same name, a recipient
should be able to compare their descriptions, roles and recorded dates, then extract the
exact file they chose. A missing date should stay unknown.

**Link data to a single figure.** When a page shows three charts, each one should lead to its
own readings.

## Longer-term direction

**Show how a result was reached.** A reviewer follows an average back to its raw readings and
to the procedure or script that produced it. If a link is missing, the report says so.

**Keep the trail intact as a report grows.** When a lab adds a correction, a reader can still
recover the earlier data and see which figures the new data concerns.

**Make new reports easier to read.** Let applications place photographs and diagrams, reuse
a logo across pages and use colour to distinguish results. Applications choose the layout
and page breaks.

**Let everyone read the report.** An engineer who uses a screen reader should hear headings,
tables and chart descriptions in a sensible order, and reach the data behind a figure just as
a sighted colleague can.

**Work with reports from more tools.** When a PDF cannot be updated safely, show which page,
font or attachment stands in the way. Let the caller choose a repair when it can preserve
the appearance of the page. If a plot consists of drawn paths, report that it contains
graphics even when there is no text to extract.

## Standards transitions

**Support PDF 2.0 and PDF/A-4 alongside PDF/A-3.** Reports and their links should stay readable
in archives for decades. Let applications choose the archival format their recipients accept,
and keep existing PDF/A-3 reports readable and safe to extend.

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
