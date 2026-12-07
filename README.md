# Blattkern

Blattkern’s first .NET 10 reader extracts unfiltered document attachments from a single classic PDF cross-reference table. The library uses the .NET runtime libraries and can be consumed by a Native AOT application.

## Extract the fixture

From the repository root, build and publish the CLI on the machine where it will run. Use the .NET 10 SDK and the platform’s Native AOT compiler prerequisites. [Native AOT build prerequisites](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites)

```sh
dotnet build Blattkern.slnx -c Release
dotnet publish src/Blattkern.Cli -c Release --use-current-runtime -o artifacts/native
artifacts/native/Blattkern.Cli extract fixtures/classic-invoice.pdf factur-x.xml > artifacts/extracted.xml
python3 tests/smoke.py artifacts/native/Blattkern.Cli
```

The CLI matches the attachment’s display name exactly and writes the payload bytes to standard output. Diagnostics go to standard error. Exit code 0 means success, 3 means missing or ambiguous selection, 4 means malformed PDF, and 5 means unsupported, protected or over-limit input. I/O failures use 1, usage errors use 2, and cancellation uses 130.

The smoke check compares the extracted bytes with the original synthetic XML and its recorded SHA-256. It also checks missing attachments, truncated input and a stale object reference. Regenerate the PDFs from the golden XML with `python3 fixtures/generate.py`. The invoice is an extraction fixture with an empty visible page. Invoice and PDF/A conformance are outside this test.

## Library

```csharp
using Blattkern;

using var pdf = PdfDocument.Open("fixtures/classic-invoice.pdf");
var invoice = pdf.ListAttachments().Single(a => a.DisplayName == "factur-x.xml");
using var output = new MemoryStream();
pdf.CopyAttachmentTo(invoice.Handle, output);
```

The first slice follows the classic xref to the catalog, a flat EmbeddedFiles name tree, the Filespec and its embedded stream. It reads payloads by their declared length. Xref and object streams, revision chains, nested name trees, catalog AF discovery, compressed payload extraction and PDF writing are later milestones.

The reader accepts path, borrowed memory and seekable stream inputs. Keep the source stable for the document’s lifetime and use each document on one thread at a time. The slice supports printable ASCII and UTF-16BE filenames with a byte-order mark. Its limits include a 512 MiB input, 250,000 xref entries, a footer within the final 4 KiB and a 64 MiB attachment.

The Raitung baseline measures warm, in-memory extraction on the same PDF with a pinned PdfPig dependency. The report includes raw timings and reproduction commands. [Raitung baseline](benchmarks/README.md)
