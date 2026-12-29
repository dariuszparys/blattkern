# Trace each result and chart back to its measurements

Pages 1 to 3 of a pump test each show one result: the mean flow rate, outlet pressure and water temperature. Page 4 shows the readings of all three in one chart each. Every result page and every chart is linked to its own CSV file, and the test procedure belongs to the whole report. [PumpReport.cs](PumpReport.cs) writes the report, then recovers the readings behind a page or a chart and checks the printed values against them.

Run from the repository root with the .NET 10 SDK. The project references the local library. Choose a fresh output directory for each run. The validation command uses the [veraPDF CLI](https://docs.verapdf.org/cli/).

```sh
dotnet run --project examples/PumpReport -c Release -- create artifacts/pump
verapdf --flavour 3b --format text artifacts/pump/pump.pdf
```

`create` draws four pages and attaches four files in one update. `PageNumbers` links each CSV file to its result page and `Figures` links it to its chart on page 4. `procedure.txt` names no page. The label next to each chart, such as “Data: pressure.csv, page 2”, is a link that `LinkToPage` adds. The example then reopens **pump.pdf**, lists the files for each page and compares all four with the originals byte for byte.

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

## Check a single chart

`chart` needs the title of a chart instead of a page number:

```sh
dotnet run --project examples/PumpReport -c Release -- chart artifacts/pump/pump.pdf "Outlet pressure"
```

```text
Page 4, Outlet pressure: pressure.csv
run,pressure_bar
1,2.480
2,2.510
3,2.510
Printed 2.480 2.510 2.510
```

The command finds the chart with `ListFigureAttachments` and compares the values printed inside its area with the recovered readings. It does not measure the bars. It expects the values in 9-point text, one per line.

## What PDF viewers show

The charts on page 4 were tested on Linux on 29 December 2026.

| Viewer | Double-click on a chart | Click on “Data: pressure.csv, page 2” |
| --- | --- | --- |
| Chrome for Testing 159.0.8154.112 | Nothing happens | Jumps to page 2 |
| pdf.js 6.5.438, the viewer that Firefox includes | Downloads the chart's CSV file | Jumps to page 2 |

The links between files and whole pages are not visible in viewers. An earlier version of the report, without charts, was opened on macOS 27.2.1 on 24 December 2026.

| Viewer | Attached files | Page links |
| --- | --- | --- |
| Firefox 162.0.2 | Lists all files in the sidebar | Not shown |
| Google Chrome 159.0.8154.113 | Not shown | Not shown |
| Preview 11.0 | Not shown | Not shown |

The charts were not tested in Preview, the Firefox application or Adobe Acrobat. Print the readings in the report and link each chart to them, as this report does, so that a reader with an ordinary viewer can still find the right ones. Every linked file is also attached to the document, so viewers that list attachments include it.

## Independent checks

After `dotnet build Blattkern.slnx -c Release`, run `python3 tests/report_conformance.py artifacts/report-checks` with Docker, qpdf and Poppler. It reads the `/AF` array of each page and the area, title and file of each chart with qpdf, compares the files with the originals and validates the report with veraPDF. The [package checks](../../tests/reports/README.md) run the example from the packed library and require identical bytes from the JIT and Native AOT consumers.

## Inputs

The measurements in [flow.csv](../../fixtures/report/flow.csv), [pressure.csv](../../fixtures/report/pressure.csv) and [temperature.csv](../../fixtures/report/temperature.csv) and the [procedure](../../fixtures/report/procedure.txt) are synthetic and use the [Apache-2.0](../../LICENSE) license. The [flow report](../FlowReport/README.md#inputs) lists the source and license of the font and colour profile.
