<h1 align="center">
  <picture>
    <source media="(prefers-reduced-motion: reduce) and (prefers-color-scheme: dark)" srcset="assets/blattkern-dark.png">
    <source media="(prefers-reduced-motion: reduce)" srcset="assets/blattkern-light.png">
    <source media="(prefers-color-scheme: dark)" srcset="assets/blattkern-dark.gif">
    <img alt="Blattkern" src="assets/blattkern-light.gif" width="640">
  </picture>
</h1>

Blattkern is a .NET 10 library for creating PDF 1.7 pages and for listing, extracting and appending document-level PDF attachments. It uses the .NET runtime libraries and supports Native AOT consumers. [Project roadmap](ROADMAP.md)

[Create a PDF/A-3b flow test report](examples/FlowReport/README.md) with the source in this checkout. Draw searchable pages, generate XMP from a title, author and dates, attach the measurements and procedure, then verify both recovered files. The example includes offline inputs and veraPDF commands.

Blattkern 0.7.0 reads direct embedded files and additional cross-reference layouts from Poppler, PyMuPDF and veraPDF. Page evidence keeps glyph positions for empty Unicode mappings. Flate inline images can now precede more images and text containing `EI`. TrueType repair recognizes verified family and style aliases and shares identical embedded font programs. [Upgrade notes](src/Blattkern/README.md#embed-a-supplied-truetype-font) · [Reader results](fixtures/corpus/RESULTS.md)

Blattkern 0.6.5 makes inherited resource dictionaries explicit on pages with content during PDF/A-3 updates. Inspection and both archival write modes reject retained streams that lack a separate line ending after the declared length. Ordinary reading and attachment extraction are unchanged. [PDF/A-3 checks](tests/repair_conformance.py)

Blattkern 0.6.4 checks the original file header and indirect object delimiters before an incremental PDF/A-3 update. The reader and ordinary attachment writer continue to accept padded version lines. Offsets pointing to a line break and whitespace within an object stream remain supported. [Archival requirements](src/Blattkern/README.md#supported-input) · [Regression checks](tests/repair_conformance.py)

Blattkern 0.6.3 reads whitespace padding in PDF headers, cross-reference entries and object streams. It resolves indirect type names in catalogs, object streams and XMP metadata. [Page evidence](src/Blattkern/README.md#read-page-text-positions) preserves inherited values through null entries and reports malformed rotation and resource values on the affected page. PDF/A-3 inspection accepts literal nulls for catalog `/AA` and form `/XFA`. [Reader compatibility and limits](src/Blattkern/README.md#supported-input)

Blattkern 0.6.2 checks the text in tiling patterns independently of the page's rendering mode. [Carrier inspection and repair](src/Blattkern/README.md#embed-a-supplied-truetype-font) require embedding if a font paints or clips text, even in a pattern selected after invisible OCR text (`3 Tr`). Fonts used only for invisible text remain exempt.

Blattkern 0.6.0 creates smaller PDFs with the same drawing calls. `PdfDocumentBuilder` shares a TrueType subset across pages when the font allows it and compresses streams only when they shrink. In the [sixteen-page invoice benchmark](benchmarks/STREAM-COMPRESSION.md), these changes reduced the finished PDF from 913,685 to 55,267 bytes (93.95%).

Blattkern 0.5.2 refuses updates when a page widget is missing from the form’s field tree because the document’s signature status is unclear. PDF/A inspection and opt-in repair now follow chained JavaScript and Launch actions and preserve shared references. The reader reports `MalformedPdf` when a FlateDecode stream requests a preset dictionary.

Blattkern 0.5.0 introduced per-document parser limits and opt-in carrier repairs. Before attaching invoice XML, callers can change image interpolation and annotation print flags, remove supported actions, or embed compatible TrueType programs they supply. [Carrier repair API](src/Blattkern/README.md#repair-a-carrier-before-attaching-a-file)

Blattkern 0.4.0 introduced `PdfDocumentBuilder` for creating pages with searchable text and solid black rules. Register a static TrueType font once, measure a run in points, and draw it at a baseline on any page. Pages using that handle share one embedded font program. [Page-writing example and feature matrix](src/Blattkern/README.md#create-pages-with-searchable-text)

For existing PDFs, Blattkern reads classic cross-reference tables, xref streams, hybrid references, object streams and incremental revisions. Since 0.3.0, you can select an attachment even when several share a filename. Use `list --json` to see each attachment’s zero-based index, then `extract --index` to select it. All three library extraction APIs decode the same attachment filters. [0.3.0 release notes](https://github.com/dariuszparys/blattkern/releases/tag/v0.3.0)

The library also provides archival carrier inspection, incremental PDF/A-3b writing and positioned page glyphs. A separate [interoperability workflow](.github/workflows/interop.yml) passes a two-page PDF to Raitung.Pdf 1.2.0, which uses its pinned Blattkern 0.3.0 backend to attach invoice XML. It runs weekly and on demand, independently of publication. [Reproduce the Raitung handoff](docs/PAGE-WRITING.md#verify-the-released-raitung-handoff)

## Install

```sh
dotnet add package Blattkern
```

This installs the latest published version. The package README covers the library API, supported input and limits. [Blattkern on NuGet](https://www.nuget.org/packages/Blattkern) · [Package README](src/Blattkern/README.md)

Before upgrading, see [compatibility across releases](src/Blattkern/README.md#compatibility-across-releases). Package verification checks the packed API and runs a consumer compiled against the previous stable release with both libraries. The [compatibility reports](docs/TECHNICAL-SPEC.md#previous-release-compatibility) show what each library read and which updates it accepted.

To test the package of a particular commit, open a successful **Package verification** run for it and download **Blattkern-package** under **Artifacts**. The Windows x64 runner creates the `.nupkg` and `.snupkg` once. Windows x64, Linux x64 and macOS arm64 then verify the SHA-256 and test the package with JIT and Native AOT. Each platform uploads its own consumer report. The artifact includes `SHA256SUMS`; you can compare it with `Get-FileHash *.nupkg -Algorithm SHA256` in PowerShell or run `shasum -a 256 -c SHA256SUMS` on macOS. [Workflow runs](https://github.com/dariuszparys/blattkern/actions/workflows/ci.yml) · [Technical specification](docs/TECHNICAL-SPEC.md)

## Publish a release

Update `Version` and `PackageReleaseNotes` in `src/Blattkern/Blattkern.csproj`. Explain any intentional changes to results, errors or limits, including the affected inputs and what callers should do. Keep the [comparison baseline](docs/TECHNICAL-SPEC.md#previous-release-compatibility) on the last published stable package until the new stable package is available on NuGet.

Merge the change, then push a matching `v<version>` tag. The [release workflow](.github/workflows/release.yml) checks the version, runs package verification for that tag and pushes the verified Windows-built package to nuget.org through Trusted Publishing.

After the NuGet push succeeds, the workflow publishes a [GitHub release](https://github.com/dariuszparys/blattkern/releases) for the same tag with the package notes, install command, links and GitHub-generated changelog. Prerelease versions such as `v0.6.0-beta.1` leave the latest stable release in place. NuGet indexing can take a few minutes.

If GitHub publication fails, rerun the failed job. A full rerun skips an existing NuGet version and preserves a published GitHub release. If a draft already exists for the tag, the job stops so you can review it.

## List and extract attachments

From the repository root, build and publish the CLI on the machine where it will run. Use the .NET 10 SDK and the platform’s Native AOT compiler prerequisites. [Native AOT build prerequisites](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites)

```sh
dotnet build Blattkern.slnx -c Release
dotnet publish src/Blattkern.Cli -c Release --use-current-runtime -o artifacts/native
artifacts/native/Blattkern.Cli list --json fixtures/reader/chained-payload.pdf
artifacts/native/Blattkern.Cli extract --index 0 fixtures/reader/chained-payload.pdf > artifacts/invoice.xml
artifacts/native/Blattkern.Cli extract fixtures/classic-invoice.pdf factur-x.xml > artifacts/extracted.xml
artifacts/native/Blattkern.Cli append fixtures/classic-invoice.pdf second.xml text/xml fixtures/factur-x.xml artifacts/updated.pdf
artifacts/native/Blattkern.Cli extract artifacts/updated.pdf second.xml > artifacts/second.xml
python3 tests/smoke.py artifacts/native/Blattkern.Cli
dotnet run --project tests/ReaderChecks -c Release --no-build -- fixtures
```

`list --json` writes a JSON array to standard output in discovery order. Each entry has a zero-based `index`, `displayName`, `mediaType`, `declaredSize` (bytes) and `relationship`. Unavailable metadata is `null`. A document without attachments produces `[]`. Listing reads metadata without decoding the payload.

Use the listed index with the same PDF to select an attachment, including one that shares its name with another. Extraction by name requires an exact, unique display name. Both forms write the payload bytes to standard output. Diagnostics go to standard error. Exit code 0 means success, 3 means missing or ambiguous selection or a duplicate attachment key, 4 means malformed PDF, and 5 means unsupported, protected or over-limit input. I/O failures use 1, usage errors use 2, and cancellation uses 130.

The smoke check compares bytes from the published executable with the golden XML across each layout. The revision fixtures carry different payloads in older revisions, so selecting a stale object fails the check. The library checks exercise discovery order, metadata and extraction by handle when two attachments share a name. [Reader fixtures](fixtures/reader)

Run `python3 fixtures/generate.py` to regenerate the synthetic fixtures with the Python standard library. To regenerate the linearized PDF as well, install pikepdf 9.11.0 with qpdf 12.2.0 and pass `--linearize`.

## Library

```csharp
using Blattkern;

using var pdf = PdfDocument.Open("fixtures/classic-invoice.pdf");
var invoice = pdf.ListAttachments().Single(a => a.DisplayName == "factur-x.xml");
using var output = new MemoryStream();
pdf.CopyAttachmentTo(invoice.Handle, output);
```

When a caller needs the complete payload in memory, `pdf.ReadAttachment(invoice.Handle)` returns an owned `ReadOnlyMemory<byte>` that remains valid after disposal. The reader sizes unfiltered results from the verified stream length. Flate results grow as decoding progresses, up to the decoded-stream limit. Both APIs enforce the same format, size and cancellation checks.

Discovery walks the catalog’s EmbeddedFiles name tree in byte-key order, then its `/AF` array in array order. An indirect Filespec registered more than once has one handle. Its `Sources` flags identify the registrations and `NameTreeKeys` retains each alias’s bytes, text when decodable, and traversal position. Distinct Filespecs, including direct dictionaries with identical display names, have separate handles. External-only associations are skipped. Listing inspects metadata without decoding attachment payloads.

The reader accepts path, borrowed memory and seekable stream inputs. Keep the source stable for the document’s lifetime and use each document on one thread at a time. Supported filenames use printable ASCII or UTF-16BE with a byte-order mark. All attachment extraction APIs support unfiltered data and chains of up to eight FlateDecode, ASCIIHexDecode, ASCII85Decode or LZWDecode filters. Xref streams support unfiltered data or a single FlateDecode filter, including PNG predictors 10–15 for 8-bit, single-component rows matching the record width. A hybrid revision with conflicting table and companion entries produces `UnsupportedFeature`.

The reader limits inputs to 512 MiB, revision chains to 64 revisions, and xref entries examined across revisions and companions to 250,000. The two xref sections of a linearized base PDF count as one revision. The final footer must fit within the last 4 KiB. Attachment discovery allows 64 tree levels and 250,000 visits across nodes, key/value pairs and AF entries. Parsing allows 250,000 values and operators per operation by default. Set `PdfOpenOptions.MaximumParsedValues` when opening a document to change that count for its operations. Each operation can read up to 512 MiB of encoded stream data and decode up to 256 MiB, with a 64 MiB decoded limit per stream.

The first-slice Raitung baseline measures warm, in-memory extraction on the classic fixture with a pinned PdfPig dependency. The report includes raw timings and reproduction commands. [Raitung baseline](benchmarks/README.md)

## Append an attachment

```csharp
using var pdf = PdfDocument.Open("carrier.pdf");
using var content = File.OpenRead("notes.txt");
pdf.WriteWithAttachment(
    new PdfAttachmentRequest("notes.txt", "text/plain", content, content.Length),
    "updated.pdf");
```

The writer copies the input bytes as the exact prefix of a new PDF and appends one revision. Supply a new file path or a separate, empty stream positioned at zero. File publication on macOS and Linux uses the filesystem’s exclusive rename operation. A failed stream write can leave a prefix. Both the content and destination streams stay open. The writer consumes exactly the declared number of bytes from the content’s current position. It accepts up to 64 MiB per attachment, 4 MiB per replacement XMP packet and 512 MiB for the complete output.

| Effective carrier version | Attachment registration |
| --- | --- |
| PDF 1.4–1.6 | Name tree with printable ASCII filenames |
| PDF 1.7 | Name tree with ASCII or UTF-16BE filenames |
| PDF 2.0 | Name tree, plus catalog `/AF` when the request includes a relationship |
| Explicit PDF/A-3 workflow on PDF 1.7 | Name tree and catalog `/AF` with a caller-supplied relationship and modification time |

`TryCopyCatalogXmpTo` reads the existing metadata. Supply a complete packet in `PdfWriteOptions.ReplacementXmp` to replace it. A binary addition requires a binary marker in the source header. The writer refuses encrypted and signed inputs and checks the signature history before adding a revision. `InspectPdfA3Carrier` reports a signed input as a `DigitallySigned` finding, so a pre-flight can reject it before writing. A linearized input gets an ordinary incremental update chained to its first-page section. The result is valid but no longer linearized. The PDF/A-3 workflow expects an externally validated carrier.

## Verify the writer and consumer

```sh
dotnet run --project tests/WriterChecks -c Release -- fixtures
python3 tests/writer.py artifacts/native/Blattkern.Cli
python3 tests/writer_bounds.py artifacts/native/Blattkern.Cli
bash tests/package-consumer.sh
```

The layout checks require qpdf and Poppler’s `pdfdetach`. They append twice on each layout, reopen with recovery disabled, compare the attachment bytes, verify both trailer IDs and check preservation of catalog entries, pages and metadata. The package check builds independent JIT and Native AOT consumers against an isolated NuGet feed. To check the same package on multiple machines, pass the report directory and the path to the `.nupkg` as its two arguments. [Package-consumer results](tests/reports)

The opt-in Raitung pilot includes the German EN 16931 invoice, PDF/A-3b carrier, incremental result and validation reports. Its adapter and validators are separate from the library package. [Pilot and reproduction instructions](pilot/README.md)

The page-writing benchmarks compare full and subset fonts with and without compression on one-, two- and sixteen-page invoices. [Full embedding baseline](benchmarks/PAGE-WRITING.md) · [Subsetting results](benchmarks/FONT-SUBSETTING.md) · [Compression results and time costs](benchmarks/STREAM-COMPRESSION.md)

## Qualify the reader

```sh
dotnet run --project tests/CorpusChecks -c Release --no-build -- fixtures/corpus
dotnet run --project tests/ReaderFuzz -c Release --no-build -- fixtures
```

The corpus check runs 36 PDFs from independent producers and four synthetic controls through the public API from a path, memory and a stream. All 36 readable inputs return page evidence without a diagnostic. All 28 eligible carriers pass append and reopen checks. The other 12 files have documented open or write refusals. [Corpus, provenance and results](fixtures/corpus/README.md)

The fuzz run derives 200,000 inputs from a fixed seed and replays the retained regression cases. Any failure other than `PdfException`, a case that exceeds its time or allocation limit, or an update that changes the input bytes fails the run. [Fuzz scope, budget and results](fixtures/fuzz/README.md)

## License

Apache-2.0. Parts of the PDF/A-3 content inspector are adapted from Raitung, also under Apache-2.0. The third-party PDFs in `fixtures/corpus/files` keep their upstream licenses (CC BY-SA 4.0, CC BY 4.0 or Apache-2.0), which the corpus records for each source. They are not part of the NuGet package. [License](LICENSE) · [Notice](NOTICE) · [Corpus provenance and terms](fixtures/corpus/README.md#provenance-and-redistribution-terms)

Report vulnerabilities privately, not as issues. [Security policy](SECURITY.md)
