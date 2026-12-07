# Blattkern

Blattkern is a .NET 10 library for listing and extracting document-level PDF attachments. It reads classic cross-reference tables, xref streams, hybrid references, object streams and incremental revisions. It uses the .NET runtime libraries and supports Native AOT consumers.

## Extract the fixture

From the repository root, build and publish the CLI on the machine where it will run. Use the .NET 10 SDK and the platform’s Native AOT compiler prerequisites. [Native AOT build prerequisites](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites)

```sh
dotnet build Blattkern.slnx -c Release
dotnet publish src/Blattkern.Cli -c Release --use-current-runtime -o artifacts/native
artifacts/native/Blattkern.Cli extract fixtures/classic-invoice.pdf factur-x.xml > artifacts/extracted.xml
python3 tests/smoke.py artifacts/native/Blattkern.Cli
dotnet run --project tests/ReaderChecks -c Release --no-build -- fixtures
```

The CLI matches the attachment’s display name exactly and writes the payload bytes to standard output. Diagnostics go to standard error. Exit code 0 means success, 3 means missing or ambiguous selection, 4 means malformed PDF, and 5 means unsupported, protected or over-limit input. I/O failures use 1, usage errors use 2, and cancellation uses 130.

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

Discovery walks the catalog’s EmbeddedFiles name tree in byte-key order, then its `/AF` array in array order. A Filespec registered more than once has one handle. Its `Sources` flags identify the registrations and `NameTreeKeys` retains each alias’s bytes, text when decodable, and traversal position. Distinct Filespecs with identical display names have separate handles. External-only associations are skipped. Listing inspects metadata without decoding attachment payloads.

The reader accepts path, borrowed memory and seekable stream inputs. Keep the source stable for the document’s lifetime and use each document on one thread at a time. Supported filenames use printable ASCII or UTF-16BE with a byte-order mark. Streams may be unfiltered or use a single FlateDecode filter. Xref streams additionally support PNG predictors 10–15 for 8-bit, single-component rows matching the record width. A hybrid revision with conflicting table and companion entries produces `UnsupportedFeature`.

The reader limits inputs to 512 MiB, revision chains to 64 revisions, and xref entries examined across revisions and companions to 250,000. The two xref sections of a linearized base PDF count as one revision. The final footer must fit within the last 4 KiB. Attachment discovery allows 64 tree levels and 250,000 visits across nodes, key/value pairs and AF entries. Each operation can read up to 512 MiB of encoded stream data and decode up to 256 MiB, with a 64 MiB decoded limit per stream.

The first-slice Raitung baseline measures warm, in-memory extraction on the classic fixture with a pinned PdfPig dependency. The report includes raw timings and reproduction commands. [Raitung baseline](benchmarks/README.md)
