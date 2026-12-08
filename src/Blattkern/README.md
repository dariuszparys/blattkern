# Blattkern

Blattkern is a .NET 10 library for the files embedded in a PDF. It lists, extracts and appends document-level attachments, reads and replaces the catalog XMP packet, and writes PDF/A-3 associated files. It changes a PDF only by appending an incremental revision, so the original bytes stay intact. The package has no dependencies beyond the .NET runtime and works in Native AOT and trimmed applications.

[Repository](https://github.com/dariuszparys/blattkern) · [Technical specification](https://github.com/dariuszparys/blattkern/blob/main/docs/TECHNICAL-SPEC.md)

## Extract an attachment

```csharp
using Blattkern;

using var pdf = PdfDocument.Open("invoice.pdf");
var invoice = pdf.ListAttachments().Single(a => a.DisplayName == "factur-x.xml");
ReadOnlyMemory<byte> xml = pdf.ReadAttachment(invoice.Handle);
```

`PdfDocument.Open` accepts a path, a `ReadOnlyMemory<byte>` or a seekable stream. Keep the source unchanged while the document is open, and use each document on one thread at a time. `CopyAttachmentTo` writes decoded bytes to a destination as they become available. If decoding fails or is cancelled, the destination may contain a prefix of the payload.

`ListAttachments` walks the catalog's EmbeddedFiles name tree in key order, then its `/AF` array. A file specification registered in both places has one handle, and `Sources` says where it was found. `ListAttachments` reads the MIME type and declared size from the embedded stream header when available. `ListFileSpecifications` also lists specifications without embedded data. It returns the filenames and AF relationship and leaves `MediaType` and `DeclaredSize` unset. `ReadEmbeddedFile` returns null for a specification without a payload.

## Append an attachment

```csharp
using var pdf = PdfDocument.Open("carrier.pdf");
using var content = File.OpenRead("notes.txt");
pdf.WriteWithAttachment(
    new PdfAttachmentRequest("notes.txt", "text/plain", content, content.Length),
    "updated.pdf");
```

The writer copies the input as the exact prefix of the output and appends one revision. Write to a new file path or to a separate, empty stream. Set `PdfWriteOptions.ReplacementXmp` to replace the catalog metadata, and `IsPdfA3` with a relationship and modification time on the request to register a PDF/A-3 associated file. `TryCopyCatalogXmpTo` reads the existing packet. `ReadInformation` returns the text fields and dates of the document information dictionary, so you can keep them in step with the XMP.

`InspectPdfA3Carrier` reports content that prevents a PDF/A-3b attachment update, such as unembedded fonts, forbidden actions or device colour without an output intent. A `DigitallySigned` finding marks a carrier with a certification signature, a document timestamp or a signed field in any revision, which the writer refuses. `PdfWriteOptions.Conversion` adds an output intent and archival registrations to a carrier you have checked. Validate the result with an external PDF/A validator such as veraPDF.

## Read page text positions

`ReadPageEvidence` returns each page's crop box, rotation, image count and glyphs in painting order. Each glyph carries its Unicode text, baseline start and end, point size, rendering mode and orientation. It supports simple fonts and Identity-H CID fonts with ToUnicode mappings. If an Identity-H code lacks a ToUnicode entry or a simple font uses an unrecognized glyph name, the reader substitutes U+FFFD and sets `HasUnicodeMapping` to false. Its position and dimensions are still available. It reports glyph positions, not lines or reading order.

## Supported input

| Area | Supported |
| --- | --- |
| Cross-references | Classic tables, xref streams, hybrid files, object streams, revision chains and linearized files |
| Attachment filters | `ReadAttachment`, `CopyAttachmentTo` and `ReadEmbeddedFile` accept unfiltered data and chains of up to eight FlateDecode, ASCIIHexDecode, ASCII85Decode or LZWDecode filters, including their short names. Attachment decoding supports predictor 1 and LZW EarlyChange 0 or 1. |
| Xref stream predictors | PNG predictors 10–15 for 8-bit, single-component rows |
| Filenames | Printable ASCII, and UTF-16BE with a byte-order mark |
| Encryption | Reading only, with `OpenReadOnlyWithEmptyPassword`: Standard security handler revision 6 (AES-256) with an empty user password, on a single revision with a classic cross-reference table |

The writer refuses encrypted and signed input. A linearized input gets an ordinary incremental update, so the result is a valid PDF that is no longer linearized. Rendering, PDF creation, page editing, forms, signing and repair of damaged files are outside the library's scope.

## Limits and errors

Blattkern enforces fixed resource limits so that a malformed or hostile PDF fails with an error instead of exhausting memory. The parser has not been fuzzed yet. It accepts PDFs up to 512 MiB, 64 revisions and 250,000 cross-reference entries. Each operation may decode up to 256 MiB. Each filter stage can produce up to 64 MiB and counts toward that total. ASCIIHex, ASCII85, LZW and multi-filter attachments also have a 64 MiB encoded-input limit. The writer accepts attachments up to 64 MiB and output up to 512 MiB.

Failures raise `PdfException`. Its `Code` is `MalformedPdf`, `UnsupportedFeature`, `LimitExceeded`, `ProtectedDocument` or `DuplicateAttachment`. Every operation takes a `CancellationToken`.

## License

Apache-2.0. Parts of the PDF/A-3 content inspector are adapted from [Raitung](https://github.com/dariuszparys/raitung), also under Apache-2.0. [License](https://github.com/dariuszparys/blattkern/blob/main/LICENSE) · [Notice](https://github.com/dariuszparys/blattkern/blob/main/NOTICE) · [Report a vulnerability](https://github.com/dariuszparys/blattkern/blob/main/SECURITY.md)
