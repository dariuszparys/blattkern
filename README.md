<h1 align="center">
  <picture>
    <source media="(prefers-reduced-motion: reduce) and (prefers-color-scheme: dark)" srcset="assets/blattkern-dark.png">
    <source media="(prefers-reduced-motion: reduce)" srcset="assets/blattkern-light.png">
    <source media="(prefers-color-scheme: dark)" srcset="assets/blattkern-dark.gif">
    <img alt="Blattkern" src="assets/blattkern-light.gif" width="640">
  </picture>
</h1>

Blattkern is a library for .NET 10 and .NET 11 that creates searchable PDFs, attaches files
and extracts them again. It uses only the .NET runtime libraries and supports Native AOT.

[NuGet](https://www.nuget.org/packages/Blattkern) · [API guide](src/Blattkern/README.md) · [Roadmap](ROADMAP.md) · [Release notes](https://github.com/dariuszparys/blattkern/releases)

## Install

```sh
dotnet add package Blattkern
```

## Create a report with its source data

Put [Lato-Regular.ttf](fixtures/fonts/Lato-Regular.ttf) and [flow.csv](fixtures/report/flow.csv)
in the working directory of a .NET 10 or 11 console app. This example writes a one-page PDF 1.7
report, then reopens it and prints the original measurements.

```csharp
using Blattkern;

var document = new PdfDocumentBuilder();
var font = document.RegisterFont(File.ReadAllBytes("Lato-Regular.ttf"));
var page = document.AddPage(595, 842);
page.DrawText(font, 16, "Flow test", x: 48, baselineY: 790);
page.DrawText(font, 12, "Average flow: 1.000 L/min", x: 48, baselineY: 760);

using var pdf = PdfDocument.Open(document.Finish());
using var csv = File.OpenRead("flow.csv");
pdf.WriteWithAttachment(
    new PdfAttachmentRequest("flow.csv", "text/csv", csv, csv.Length),
    "report.pdf");

using var report = PdfDocument.Open("report.pdf");
var file = report.ListAttachments().Single(a => a.DisplayName == "flow.csv");
report.CopyAttachmentTo(file.Handle, Console.OpenStandardOutput());
```

To start from an existing report, use `PdfDocument.Open("existing.pdf")` instead of
building the pages. Write to a new path each time. Blattkern copies the original bytes
unchanged and appends one revision. The writer refuses signed or encrypted inputs. To read an
encrypted PDF, use [`OpenReadOnly`](src/Blattkern/README.md#read-an-encrypted-pdf). To check
whether signed content was changed and who signed it, use
[`ReadSignatures`](src/Blattkern/README.md#read-signatures). The optional package
[Blattkern.TrustedLists](src/Blattkern.TrustedLists/README.md) recognizes qualified signatures
with the EU trusted lists.

For an archival report, run the [PDF/A-3b example](examples/FlowReport/README.md) from
this checkout. It calculates the flow rate from the CSV, attaches the measurements and
test procedure, and checks both files byte for byte. The guide includes veraPDF commands
to validate each revision. The [pump report example](examples/PumpReport/README.md) links
each result page and each chart to its own measurements and checks the printed values
against them.

## List and extract attachments

To try the CLI with the sample files, run these commands from the repository root with
the .NET 10 SDK. Use a fresh output path for the append command.

```sh
dotnet build src/Blattkern.Cli -c Release -o artifacts/cli
cli=artifacts/cli/Blattkern.Cli
"$cli" append fixtures/no-attachment.pdf flow.csv text/csv fixtures/report/flow.csv artifacts/sample.pdf
"$cli" list --json artifacts/sample.pdf
"$cli" extract artifacts/sample.pdf flow.csv > artifacts/recovered.csv
"$cli" extract --index 0 artifacts/sample.pdf > artifacts/first.csv
```

`list --json` returns an array in discovery order without decoding file contents. Each entry
has a zero-based `index`, `displayName`, `mediaType`, `declaredSize` in bytes and `relationship`.
Missing metadata is `null`. A PDF without attachments returns `[]`. The CLI leaves out files that only an annotation refers to. Use `ListFigureAttachments` in the library for those.

`pages` lists the one-based numbers of the pages that refer to the file. Files that only pages refer to
follow the document’s own attachments. If the pages cannot be read, `pages` is `null`, those files are missing
and standard error explains why.

Extraction by name requires an exact, unique match. The document’s own attachments take precedence
over files that only pages refer to. If names repeat, use the index from
the same PDF. Both forms write raw bytes to standard output and diagnostics to standard error.

| Exit code | Meaning |
| --- | --- |
| 0 | Success |
| 1 | I/O failure |
| 2 | Invalid command or arguments |
| 3 | Missing or ambiguous attachment, or duplicate attachment key |
| 4 | Malformed PDF |
| 5 | Unsupported, protected or over-limit input |
| 130 | Cancelled |

## Documentation

- [Draw and measure text](docs/PAGE-WRITING.md) or [read glyph positions from existing pages](src/Blattkern/README.md#read-page-text-positions).
- [Inspect a PDF before an archival update](src/Blattkern/README.md#append-an-attachment) and [choose repairs](src/Blattkern/README.md#repair-a-carrier-before-attaching-a-file).
- Check [supported inputs](src/Blattkern/README.md#supported-input), [limits and errors](src/Blattkern/README.md#limits-and-errors) and [compatibility across releases](src/Blattkern/README.md#compatibility-across-releases).
- Read the [technical specification](docs/TECHNICAL-SPEC.md) or [build, test and publish Blattkern](docs/DEVELOPMENT.md).

## License

[Apache-2.0](LICENSE). Parts of the PDF/A-3 content inspector are adapted from Raitung
under the same license. See [NOTICE](NOTICE). The [third-party test PDFs](fixtures/corpus/README.md#provenance-and-redistribution-terms)
retain their original licenses and are excluded from the NuGet package.

[Report vulnerabilities privately](SECURITY.md).
