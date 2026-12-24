# Trace each result back to its page's measurements

A pump test has one result per page. Page 1 shows the mean flow rate and page 2 the mean outlet pressure. Each page is linked to its own CSV file, and the test procedure belongs to the whole report. [PumpReport.cs](PumpReport.cs) writes the report, then recovers the readings behind a page and checks the printed result against them.

Run from the repository root with the .NET 10 SDK. The project references the local library. Choose a fresh output directory for each run. The validation command uses the [veraPDF CLI](https://docs.verapdf.org/cli/).

```sh
dotnet run --project examples/PumpReport -c Release -- create artifacts/pump
verapdf --flavour 3b --format text artifacts/pump/pump.pdf
```

`create` draws two pages and attaches three files in one update. `PageNumbers` links `flow.csv` to page 1 and `pressure.csv` to page 2. `procedure.txt` names no page. The example then reopens **pump.pdf**, lists the files for each page and compares all three with the originals byte for byte.

## Check a page years later

`read` needs only the PDF and a page number:

```sh
dotnet run --project examples/PumpReport -c Release -- read artifacts/pump/pump.pdf 2
```

```text
Page 2: pressure.csv
run,pressure_bar
1,2.480
2,2.510
3,2.510
Printed 2.500 bar, recalculated 2.500 bar
```

The command finds the page's file with `ListPageAttachments`, calculates the mean from the recovered readings and reads the result with `ReadPageEvidence`. If the values differ, it names both on stderr and exits with code 1.

The check relies on this example's layout. It expects one continuous line of filled, horizontal 22-point text in the result area, aligned to the right edge. Missing, invisible or overlapping result text fails the check. Glyph evidence alone cannot establish what an arbitrary PDF looks like. For example, a shape painted over the result could hide it. Use a renderer to inspect the appearance.

## What PDF viewers show

**pump.pdf** was opened in these viewers on macOS 27.2.1 on 24 December 2026. None of them showed which page a file belongs to.

| Viewer | Attached files | Page links |
| --- | --- | --- |
| Firefox 162.0.2 | Lists all three files in the sidebar | Not shown |
| Google Chrome 159.0.8154.113 | Not shown | Not shown |
| Preview 11.0 | Not shown | Not shown |

Adobe Acrobat was not tested. To follow the links, readers need an application that reads them, such as this example. Name the file in the text of each page, as this report does, so that a reader with an ordinary viewer can still find the right one. Every linked file is also attached to the document, so viewers that list attachments include it.

## Independent checks

After `dotnet build Blattkern.slnx -c Release`, run `python3 tests/report_conformance.py artifacts/report-checks` with Docker, qpdf and Poppler. It reads the `/AF` array of each page with qpdf, compares the files with the originals and validates the report with veraPDF. The [package checks](../../tests/reports/README.md) run the example from the packed library and require identical bytes from the JIT and Native AOT consumers.

## Inputs

The measurements in [flow.csv](../../fixtures/report/flow.csv) and [pressure.csv](../../fixtures/report/pressure.csv) and the [procedure](../../fixtures/report/procedure.txt) are synthetic and use the [Apache-2.0](../../LICENSE) license. The [flow report](../FlowReport/README.md#inputs) lists the source and license of the font and colour profile.
