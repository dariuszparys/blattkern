# Blattkern

Create searchable PDFs, attach the files behind a report and recover the original data. Blattkern can also read glyph positions, inspect an existing PDF for archival use and generate PDF/A-3b metadata. It works on .NET 10 and .NET 11, uses only the .NET runtime libraries and supports trimming and Native AOT.

[Repository](https://github.com/dariuszparys/blattkern) · [Technical specification](https://github.com/dariuszparys/blattkern/blob/main/docs/TECHNICAL-SPEC.md) · [Release notes](https://github.com/dariuszparys/blattkern/releases)

## Create a PDF/A-3b report with source data

This console app draws a one-page test report, embeds the measurements as a CSV and generates the XMP metadata. It then reopens the PDF and compares the embedded CSV with the original file byte for byte.

Run `dotnet add package Blattkern` in a new console project. Save [Lato-Regular.ttf](https://github.com/dariuszparys/blattkern/blob/main/fixtures/fonts/Lato-Regular.ttf), [flow.csv](https://github.com/dariuszparys/blattkern/blob/main/fixtures/report/flow.csv) and [sRGB-v2-magic.icc](https://github.com/dariuszparys/blattkern/blob/main/fixtures/report/sRGB-v2-magic.icc) in the project directory. Put this code in `Program.cs` and run `dotnet run` there. Choose a new output path for each run.

```csharp
using Blattkern;

var document = new PdfDocumentBuilder();
var font = document.RegisterFont(File.ReadAllBytes("Lato-Regular.ttf"));
var page = document.AddPage(595, 842);
page.DrawText(font, 16, "Flow test", x: 48, baselineY: 790);
page.DrawText(font, 12, "Average flow: 1.000 L/min", x: 48, baselineY: 760);

var measured = new DateTimeOffset(2026, 5, 14, 9, 30, 0, TimeSpan.FromHours(2));
var profile = File.ReadAllBytes("sRGB-v2-magic.icc");
using var pdf = PdfDocument.Open(document.Finish());
using var csv = File.OpenRead("flow.csv");
var data = new PdfAttachmentRequest("flow.csv", "text/csv", csv, csv.Length)
{
    Relationship = "Data",
    ModificationTime = measured
};
pdf.WriteWithAttachment(data, "report.pdf", new PdfWriteOptions
{
    Conversion = new PdfA3ConversionOptions(profile)
    {
        Metadata = new PdfA3Metadata
        {
            Title = "Flow test", Author = "Lab", CreationTime = measured
        }
    }
});

using var report = PdfDocument.Open("report.pdf");
var file = report.ListAttachments().Single(a => a.DisplayName == "flow.csv");
var recovered = report.ReadAttachment(file.Handle);
Console.WriteLine(recovered.Span.SequenceEqual(File.ReadAllBytes("flow.csv")));
```

The example prints `True` when the CSV matches. Check PDF/A-3b conformance separately with `verapdf --flavour 3b --format text report.pdf`. The [full example](https://github.com/dariuszparys/blattkern/tree/main/examples/FlowReport) calculates the displayed rate from the three measurements, adds the test procedure as a supplement and includes validation commands for both revisions.

### Choose how to supply metadata

- **New pages.** Set `PdfA3ConversionOptions.Metadata` to generate standard XMP. Blattkern inspects the PDF first and refuses existing catalog XMP or a document information dictionary. `PdfA3Metadata.CreateXmp()` also returns the packet separately. Null properties are omitted. Creation and modification dates keep their supplied offsets. The encoded UTF-8 packet may contain up to 4 MiB after escaping.
- **Existing or custom metadata.** Inspect the PDF and supply a complete `PdfWriteOptions.ReplacementXmp` packet with `Conversion`. Include any properties you want to keep. Leave `Metadata` unset.
- **Already validated PDF/A-3 documents.** Use `IsPdfA3 = true` without `Conversion` to add an associated file with a relationship and modification time. Omit `ReplacementXmp` to preserve the existing packet. Validate the result again.

## Create pages with searchable text

`PdfDocumentBuilder` creates ordinary PDF 1.7 pages. It subsets TrueType fonts when permitted and compresses streams when doing so saves space. This console example takes the path to a static TrueType font as its first argument and writes `carrier.pdf` in the current directory. The repository includes an embeddable Lato Regular font at `fixtures/fonts/Lato-Regular.ttf`.

```csharp
using System.IO;
using Blattkern;

var document = new PdfDocumentBuilder();
var font = document.RegisterFont(File.ReadAllBytes(args[0]));
var first = document.AddPage(595.28, 841.89);
first.DrawText(font, 16, "Rechnung für Müller", x: 48, baselineY: 790);
first.DrawLine(48, 778, 540, 778, strokeWidth: 0.75);

var second = document.AddPage(595.28, 841.89);
const string amount = "1.234,56\u00A0€";
var metrics = document.MeasureText(font, 11, amount);
second.DrawText(font, 11, "Gesamt", x: 48, baselineY: 735);
second.DrawText(font, 11, amount, x: 540 - metrics.Advance, baselineY: 735);
File.WriteAllBytes("carrier.pdf", document.Finish());
```

The amount ends at 540 pt because measurement and drawing use the same glyph advances. Both pages share one embedded font. See the [page-writing guide](https://github.com/dariuszparys/blattkern/blob/main/docs/PAGE-WRITING.md) for coordinates, pagination and font handling.

### Jump to another page

`LinkToPage` turns an area of a page into a link, for example from a chart to the page that prints its readings. Chrome follows these links, although it does not open attached files. This console example takes the path to a static TrueType font as its first argument.

```csharp
using Blattkern;

var document = new PdfDocumentBuilder();
var font = document.RegisterFont(File.ReadAllBytes(args[0]));
var chart = document.AddPage(595.28, 841.89);
var data = document.AddPage(595.28, 841.89);

const string label = "Data: page 2";
chart.DrawText(font, 11, label, x: 48, baselineY: 520);
var metrics = document.MeasureText(font, 11, label);
chart.LinkToPage(new PdfPageBounds(48, 520 + metrics.Descent, 48 + metrics.Advance, 520 + metrics.Ascent), data);
data.DrawText(font, 11, "Run 1: 2.480 bar", x: 48, baselineY: 790);
File.WriteAllBytes("linked-pages.pdf", document.Finish());
```

The link itself is invisible, so draw a label that tells readers where it leads. It opens the top of the target page and keeps the zoom.

### Page-writing feature matrix

| Area | Supported behavior and limits |
| --- | --- |
| Pages | 1–256 unrotated pages per document. Width and height are 3–14,400 pt. Coordinates start at the lower left and can extend outside the page, where drawing is clipped. |
| Drawing | Positioned, horizontal, left-to-right black text and solid black line segments with flat ends. Supply each baseline, stroke width and page break. Up to 4,096 nonempty runs and segments combined per document. |
| Links between pages | Jumps from an area within a page to the top of a page in the same document. Up to 1,024 per document. |
| Fonts | Caller-supplied, static, single-face TrueType fonts with embeddable `glyf` outlines, a supported Unicode `cmap` and horizontal metrics. Up to 8 registrations, 8 MiB each and 32 MiB total before subsetting. Collections, variable fonts, CFF and web fonts are unsupported. |
| Embedding | `Finish()` shares one subset per used handle across all pages, including nested composite components. If the font permits embedding but forbids subsetting, the full program is preserved. |
| Compression | For each page, font program, glyph map and Unicode map, `Finish()` uses lossless FlateDecode only when it reduces the complete stream object size. Incremental updates preserve all original bytes. |
| Scripts and characters | Printable ASCII, U+00A0–U+00FF except soft hyphen, capital ẞ, selected dashes and quotation marks, ellipsis and €. Each scalar needs a glyph in the registered font. Use precomposed Latin letters. Text shaping, combining marks, bidirectional layout, kerning and font fallback are unsupported. |
| Measurement and extraction | `MeasureText` returns advance, ascent and signed descent in points. A run can contain up to 4,096 Unicode scalars, with up to 250,000 drawn per document. Searchable text preserves the original scalars, including nonbreaking spaces. |
| Output | `Finish()` returns an owned PDF snapshot of up to 32 MiB, including embedded fonts. |

## Extract an attachment

```csharp
using Blattkern;

using var pdf = PdfDocument.Open("invoice.pdf");
var invoice = pdf.ListAttachments().Single(a => a.DisplayName == "factur-x.xml");
ReadOnlyMemory<byte> xml = pdf.ReadAttachment(invoice.Handle);
```

`PdfDocument.Open` accepts a path, a `ReadOnlyMemory<byte>` or a seekable stream. Keep the source unchanged while the document is open, and use each document on one thread at a time. `CopyAttachmentTo` writes decoded bytes to a destination as they become available. If decoding fails or is cancelled, the destination may contain a prefix of the payload.

`ListAttachments` walks the catalog's EmbeddedFiles name tree in key order, then its `/AF` array. Each direct dictionary has its own handle, even when two files share a name and embedded stream. An indirect file specification registered in both places has one handle, and `Sources` says where it was found. `ListAttachments` reads the MIME type, declared size and dates from the embedded stream header when available. `ListFileSpecifications` also lists specifications without embedded data. It returns the filenames, AF relationship and description and leaves `MediaType`, `DeclaredSize`, `CreationTime` and `ModificationTime` unset. `ReadEmbeddedFile` returns null for a specification without a payload.

### Tell files with the same name apart

Two attachments can have the same name. Show the reader what the PDF records about each one, then extract the chosen file by its handle.

```csharp
using var report = PdfDocument.Open("report.pdf");
foreach (var file in report.ListAttachments().Where(a => a.DisplayName == "flow.csv"))
    Console.WriteLine($"{file.Description ?? "no description"}, {file.Relationship ?? "no role"}, " +
        $"modified {file.ModificationTime?.ToString("yyyy-MM-dd HH:mm zzz") ?? "unknown"}");
```

- `Description` comes from the file specification, `CreationTime` and `ModificationTime` from the embedded file. `ListPageAttachments` returns the same values.
- A missing value is null. A description that is not a text string and an invalid date are null too, and the file stays available. The same applies to a value in its own PDF object that is damaged or longer than 1 MiB. Broken syntax or an oversized string inside the file specification itself still fails the listing. Invalid characters in a description become U+FFFD, as in `ReadInformation`.
- Dates keep their recorded offset. A date without a time zone gets a zero offset, as in `ReadInformation`.
- Blattkern records the offset of a request's `ModificationTime` when it converts a report with `Conversion`. Other updates write the same instant in UTC.
- The values are claims by the program that wrote the PDF. Blattkern does not verify them.

### List the files that belong to a page

A PDF can also link files to single pages. `ListPageAttachments` returns one entry per page in page order, with the page's files in the order of its `/AF` array.

```csharp
using var report = PdfDocument.Open("report.pdf");
foreach (var page in report.ListPageAttachments())
    foreach (var file in page.Attachments)
        Console.WriteLine($"Page {page.Number}: {file.DisplayName}, {report.ReadAttachment(file.Handle).Length} bytes");
```

- A page without files has an empty list. `Number` starts at 1 and matches `ReadPageEvidence`.
- A file has the same handle here and in `ListAttachments`, so match files by `Handle`. A file linked from several pages is listed on each of them. A repeated reference on one page counts once.
- `Sources` includes `PageAf` and, for files registered in the document, `EmbeddedFiles` or `CatalogAf`. `ListAttachments` never visits pages, so it omits files that only a page refers to and never reports `PageAf`.
- Links without embedded data are skipped. An `/AF` entry on a page tree node does not apply to the pages below it. Links from structure elements and page content are not read. For links from annotations, see [the next section](#list-the-files-behind-a-chart-or-table).
- A malformed page tree, `/AF` entry or document-level registration raises `MalformedPdf`. Long documents can require a higher [`MaximumParsedValues`](#limits-and-errors).

### List the files behind a chart or table

An annotation can link files to one area of a page, such as a single chart. `ListFigureAttachments` returns these areas in page order, then in the order of the page's annotations.

```csharp
using var report = PdfDocument.Open("report.pdf");
foreach (var figure in report.ListFigureAttachments())
    foreach (var file in figure.Attachments)
        Console.WriteLine($"Page {figure.PageNumber}, {figure.Title ?? "untitled"}: {file.DisplayName}");
```

- An area counts if it is a file attachment annotation or any annotation with an `/AF` array, whichever program wrote it. Areas without embedded files and references to deleted annotations are skipped.
- `Bounds` uses the displayed page coordinates of `ReadPageEvidence`, so you can compare it with the glyphs. It can extend beyond the page.
- `Title` is the annotation's `/Contents`, otherwise its `/Subj`. It is null if neither has readable text.
- The file that a viewer opens comes first, followed by the `/AF` array. A repeated file on one annotation counts once.
- Handles match those from `ListAttachments` and `ListPageAttachments`. `Sources` includes `Annotation`, and never `PageAf`.
- A damaged annotation, a reference to a missing file specification or a damaged rectangle of a linked area raises `MalformedPdf`, and a file whose name Blattkern cannot decode raises `UnsupportedFeature`. The other listings still work.
- The listing reads every annotation, including ordinary links. A document with many of them can raise `LimitExceeded`. Set a higher [`MaximumParsedValues`](#limits-and-errors), but the walk stops at 250,000 visits: page tree nodes, attachment keys, annotations and file references.
- Links from page content, images and structure elements are not read.

## Append an attachment

```csharp
using var pdf = PdfDocument.Open("carrier.pdf");
using var content = File.OpenRead("notes.txt");
pdf.WriteWithAttachment(
    new PdfAttachmentRequest("notes.txt", "text/plain", content, content.Length),
    "updated.pdf");
```

Ordinary updates preserve direct file specifications in the name tree and catalog `/AF`. PDF/A-3 conversion promotes embedded direct specifications to indirect objects. Registration on an already validated PDF/A-3 carrier (`IsPdfA3`) still requires indirect embedded specifications in both places.

The writer copies the input as the exact prefix of the output and appends one revision. Write to a new file path or to a separate, empty stream. Set `PdfWriteOptions.ReplacementXmp` to replace the catalog metadata, and `IsPdfA3` with a relationship and modification time on the request to register a PDF/A-3 associated file. `TryCopyCatalogXmpTo` reads the existing packet. `ReadInformation` returns the text fields and dates of the document information dictionary, so you can keep them in step with the XMP.

### Attach several files in one update

`WriteWithAttachments` adds a set of files in a single revision. This console example attaches every CSV file in the `readings` directory to `carrier.pdf`.

```csharp
using Blattkern;

using var pdf = PdfDocument.Open("carrier.pdf");
var files = Directory.GetFiles("readings", "*.csv").Select(File.OpenRead).ToList();
try
{
    pdf.WriteWithAttachments(
        [.. files.Select(file => new PdfAttachmentRequest(Path.GetFileName(file.Name), "text/csv", file, file.Length))],
        "report.pdf");
}
finally
{
    foreach (var file in files) file.Dispose();
}
```

A PDF can hold at most 64 revisions, so adding dozens of files one at a time can reach that limit. A set uses one revision however many files it contains.

- Blattkern checks every request, name and declared size before it reads any content. If a filename repeats within the set or already identifies an attachment in the PDF, `DuplicateAttachment` names the file. When a path-based update fails or is cancelled, no PDF is published.
- Each request needs its own content stream and keeps its own media type, description, relationship and modification time. New associated files follow the request order.
- The set shares one `PdfWriteOptions`, so `Conversion` and `IsPdfA3` work as they do for one file. In both modes every request needs a relationship and a modification time.
- A set can contain up to 256 MiB, with up to 64 MiB per file. The writer holds the whole set in memory.
- Listing more than about 15,000 attachments can require a higher [`MaximumParsedValues`](#limits-and-errors).

### Link files to the pages they explain

Set `PageNumbers` on a request to record which pages show the results of a file. This console example adds two files to `report.pdf`, a validated PDF/A-3b report with at least three pages.

```csharp
using Blattkern;

using var pdf = PdfDocument.Open("report.pdf");
using var flow = File.OpenRead("flow.csv");
using var pressure = File.OpenRead("pressure.csv");
var recorded = new DateTimeOffset(2026, 5, 14, 9, 30, 0, TimeSpan.FromHours(2));
pdf.WriteWithAttachments(
[
    new("flow.csv", "text/csv", flow, flow.Length)
        { Relationship = "Data", ModificationTime = recorded, PageNumbers = [2] },
    new("pressure.csv", "text/csv", pressure, pressure.Length)
        { Relationship = "Data", ModificationTime = recorded, PageNumbers = [2, 3] }
], "linked.pdf", new PdfWriteOptions { IsPdfA3 = true });
```

- Numbers start at 1 and match [`ListPageAttachments`](#list-the-files-that-belong-to-a-page), which reads the links again. New files follow the ones a page already has, in request order. A repeated number adds one link.
- A linked file is also attached to the document, so `ListAttachments` and other PDF readers still find it. Leave `PageNumbers` empty for a file that belongs to the whole document.
- Links work with `Conversion`, with `IsPdfA3` and on ordinary PDF 2.0 files. Every linked file needs a relationship. Other PDFs raise `UnsupportedFeature`, because their version does not define links between pages and files.
- A page number outside the document raises `ArgumentOutOfRangeException` before any content is read.
- The writer records the page numbers during validation. Changes to the caller’s list during later PDF reads cannot redirect the file to another page.
- If an existing page reference would pick up a new attachment by accident, the write fails with `MalformedPdf` before reading the files. This can happen when a damaged PDF refers to an object number that the next revision would allocate.
- If listing the result would exceed 250,000 visits, a write with page links raises `LimitExceeded` before reading the files. Count the nodes in the page and `EmbeddedFiles` trees, the keys in `EmbeddedFiles` and every entry in the document and page `/AF` arrays. A shared array counts on each page. This limit is independent of `MaximumParsedValues`.
- You can link a file only when you attach it.
- Common PDF viewers do not show these links. The [pump report example](https://github.com/dariuszparys/blattkern/tree/main/examples/PumpReport) lists the versions tested, and shows how an application recovers the readings for a page and checks the printed result.

### Link files to a single chart or table

Set `Figures` when a page shows several results and each has its own data. This console example links two files to two charts on page 1 of `report.pdf`, a validated PDF/A-3b report.

```csharp
using Blattkern;

using var pdf = PdfDocument.Open("report.pdf");
using var flow = File.OpenRead("flow.csv");
using var pressure = File.OpenRead("pressure.csv");
var recorded = new DateTimeOffset(2026, 5, 14, 9, 30, 0, TimeSpan.FromHours(2));
var flowChart = new PdfFigure(1, new PdfPageBounds(30, 275, 390, 385), "Mean flow rate");
var pressureChart = new PdfFigure(1, new PdfPageBounds(30, 150, 390, 260), "Mean outlet pressure");
pdf.WriteWithAttachments(
[
    new("flow.csv", "text/csv", flow, flow.Length)
        { Relationship = "Data", ModificationTime = recorded, Figures = [flowChart] },
    new("pressure.csv", "text/csv", pressure, pressure.Length)
        { Relationship = "Data", ModificationTime = recorded, Figures = [pressureChart] }
], "linked.pdf", new PdfWriteOptions { IsPdfA3 = true });
```

- [`ListFigureAttachments`](#list-the-files-behind-a-chart-or-table) reads the areas, titles and files again, unless an annotation from another program is damaged. The file is also linked to the page and attached to the document, so you can leave the page out of `PageNumbers`.
- The bounds are left, bottom, right and top in points, in the displayed page coordinates of `ReadPageEvidence`. An empty area, or one beyond the visible page, raises `ArgumentOutOfRangeException` before any content is read.
- Use an equal `PdfFigure` on several requests to give one chart several files. A viewer that supports the area opens the first one. Different titles for the same area raise `ArgumentException`.
- The area is an invisible file attachment annotation, so the page looks the same. In a viewer that supports these annotations, a double-click on the chart opens the file, but the area can block text selection with the mouse. Chrome ignores the click. Name the file next to the chart for readers of such viewers.
- The requirements and limits of [page links](#link-files-to-the-pages-they-explain) apply. The visit limit also counts every annotation in the document and the files it names.
- New areas go below everything already on the page, so links, form fields and attachment icons inside a chart keep working. Where areas overlap, the older update stays on top. Within one update, name a large area before the smaller ones inside it.
- The writer adds nothing to the structure tree of a tagged PDF. Validate a file that claims PDF/A-3a or PDF/UA again after the update.
- Every update adds new areas. It cannot change or remove existing ones, or add a file to them.

### Prepare a PDF/A-3 update

`InspectPdfA3Carrier` reports content that prevents a PDF/A-3b attachment update, such as unembedded fonts, forbidden actions or device colour without an output intent. A `DigitallySigned` finding means a revision contains a certification signature, document timestamp or signed field, or its signature status is unclear. For example, the writer refuses a page widget missing from the form’s field tree. A declared empty signature field alone is allowed. `PdfWriteOptions.Conversion` adds an output intent and archival registrations to a carrier you have checked. Validate the result with an external PDF/A validator such as veraPDF.

## Repair a carrier before attaching a file

`RepairPdfA3Carrier` returns the updated bytes, the objects it changed and the inspection of the resulting revision. With no repairs selected it returns an exact copy. Check `Inspection.Findings` before using the bytes for an archival update.

```csharp
var result = pdf.RepairPdfA3Carrier(new PdfCarrierRepairOptions
{
    Repairs = PdfCarrierRepairs.ImageInterpolation | PdfCarrierRepairs.AnnotationPrintFlag
});
```

- `ImageInterpolation` writes a replacement image XObject with interpolation switched off. The new revision includes its original encoded pixels.
- `AnnotationPrintFlag` adds the Print bit to a page annotation. Other flag bits keep their original values, and any remaining visibility problems appear in the inspection.
- `Actions` removes additional actions from the catalog, pages, indirect page annotations and indirect fields in the current AcroForm field tree, including fields that inherit their type. It removes JavaScript and Launch actions used as a catalog open action or annotation action, including actions reached through a `/Next` chain. It retires indirect action dictionaries only after their last reference is removed.

Each report entry identifies the object number, generation and first observed page where available. Original bytes, including historical action data, stay in the file. Content streams keep their original bytes unless you permit [width correction](#correct-widths-that-differ-from-the-supplied-font). Signed and encrypted carriers are refused.

### Embed a supplied TrueType font

Set `Repairs = PdfCarrierRepairs.EmbedTrueTypeFonts` and supply a `FontResolver` on the same options. The resolver receives the exact PDF `BaseFont` name and returns the font bytes or null. Each distinct name is resolved once. Inspect `result.Fonts` for the status of each missing indirect font used to draw text.

A font used exclusively for invisible text (`3 Tr`) needs no embedded program. Inspection and repair leave the searchable OCR layer intact and skip the resolver for that font. If the same font paints text or defines a clipping path anywhere in the document, the first such page is reported. Repair checks character codes from all uses of that font, including invisible text.

Tiling patterns start in fill mode even when the page uses invisible text. A pattern can select its own rendering mode without changing the page's text state.

Blattkern first checks for an exact PostScript name. It also accepts a case-sensitive family name for Regular or the family followed by `,Bold` for Bold when the supplied font's English or language-neutral names and style metadata agree. A PDF may omit ordinary spaces in the family name. For example, `NorthWind,Bold` can identify the Bold face of `North Wind`. The existing descriptor's name must agree on both paths. For aliases, its style must also agree.

When a resolver returns Lato Bold for `Lato,Bold`, the report keeps `Lato,Bold`. The revised font's `/BaseFont` and private descriptor's `/FontName` both become `Lato-Bold`. Blattkern never searches system fonts or synthesizes a style.

This operation supports static, nonsymbolic TrueType fonts with explicit WinAnsi or MacRoman encoding and a Microsoft Unicode (3,1) format 4 `cmap`. CID fonts and Type 1 substitution are outside its scope.

Blattkern preserves each font's `/Differences` array. For example, `[64 /A /B]` makes code 65 print B in that font. Other fonts keep their own encodings. Each override must name a single Unicode BMP character in the Adobe Glyph List, even for an unused code. The list is bundled with the library. Unknown names, repeated codes and names that map to multiple characters prevent embedding.

For every used code, Blattkern checks the supplied glyph, any `/ToUnicode` mapping and the advance width. Widths may differ by up to half a thousandth of an em to allow integer rounding. `EmbedTrueTypeFonts` alone leaves widths and page content unchanged.

Byte-identical programs share one embedded stream across different names. Each resolver response may contain up to 8 MiB. A repair can parse up to 32 MiB of font data. Reusing an already parsed program costs no additional parsing bytes. All resolver responses together, including repeats, are limited to 96 MiB.

| `PdfFontEmbeddingStatus` | Reason for refusal |
| --- | --- |
| `Unavailable` | The resolver supplied no bytes. |
| `EmbeddingForbidden` | The program's permissions prohibit full outline embedding. |
| `UnsupportedFont` | The PDF font or supplied program is outside the supported TrueType profile. |
| `NameMismatch` | The name or style differs, or the metadata cannot establish the alias unambiguously. |
| `UnsupportedEncoding` | The base encoding is missing or unsupported, or the `/Differences` array cannot be verified. |
| `IncompatibleMapping` | A used code lacks a matching glyph or the character mapping cannot be verified. |
| `IncompatibleMetrics` | Widths are missing or malformed. Without `CorrectTrueTypeWidths`, also a width outside the rounding tolerance. |
| `UnsupportedWidthCorrection` | `CorrectTrueTypeWidths` is selected and widths differ, but text drawn with the font cannot be repositioned safely. |

### Correct widths that differ from the supplied font

A carrier can declare widths that the supplied program does not have. For example, the font dictionary gives A a width of 693 and the program advances by 677. Embedding the program under those widths breaks [PDF/A-3 rule 6.2.11.5-1](https://github.com/veraPDF/veraPDF-validation-profiles/wiki/PDFA-Parts-2-and-3-rules#rule-62115-1). Replacing the widths alone moves every glyph that follows. `EmbedTrueTypeFonts` therefore refuses the font with `IncompatibleMetrics`.

To permit the correction, add `CorrectTrueTypeWidths`. It is valid only together with `EmbedTrueTypeFonts`.

```csharp
ReadOnlyMemory<byte> program = File.ReadAllBytes("Sample-Regular.ttf");
var result = pdf.RepairPdfA3Carrier(new PdfCarrierRepairOptions
{
    Repairs = PdfCarrierRepairs.EmbedTrueTypeFonts | PdfCarrierRepairs.CorrectTrueTypeWidths,
    FontResolver = name => name == "Sample-Regular" ? program : null
});

foreach (var font in result.Fonts)
{
    if (font.WidthCorrectedPages.Count > 0)
        Console.WriteLine($"{font.BaseFont}: text repositioned on pages {string.Join(", ", font.WidthCorrectedPages)}");
}
```

For each used code outside the tolerance, Blattkern writes the program's advance to `/Widths`, rounded to six decimals. It checks each code on its own and derives no scale factor from other glyphs. Unused codes and codes within the tolerance keep their entries.

Blattkern then rewrites every text operation that shows a corrected code. `Tj`, `'` and `"` become `TJ`, and a number after each corrected glyph takes back the difference. With A corrected from 693 to 677, `(AB) Tj` becomes `[(A) -16 (B)] TJ`. Every glyph keeps its origin, and text after the run starts where it did before, including text in another font. Existing `TJ` adjustments keep their values. The advance of a corrected glyph changes, so page evidence reports a different `End` for it and the same `Start`.

The rewrite covers page content, form XObjects, tiling patterns, soft-mask groups and normal annotation appearances. Each affected stream is replaced under its own object number and compressed with Flate when that is smaller. The original stream stays in the byte prefix.

`AppliedRepairs` contains one `CorrectTrueTypeWidths` entry for each corrected font and one for each replaced content stream. `WidthCorrectedPages` on the font's result lists the pages whose text was repositioned.

A font is corrected completely or not at all. `UnsupportedWidthCorrection` leaves the font dictionary and every stream that draws with it unchanged, and other fonts are still repaired. Blattkern refuses a font in these cases:

- A stream is drawn more than once and its text does not use the same fonts each time. For example, two pages select different fonts before they draw the same form.
- The operands of a text operation continue in the next stream of a page's `/Contents` array, or they are not the operands that the operator defines.
- A Type 3 glyph procedure draws text with the font.
- The stream that draws the text also declares another role, such as an image or an embedded file.

Blattkern refuses every correction in the document when it cannot account for all text or the result exceeds a limit:

- A content stream uses LZW or external data, a form draws itself, or an XObject is neither an image nor a form.
- An annotation has appearances other than the normal one, or an annotation type that PDF/A forbids has an appearance.
- The content has an unmatched `Q`, or a `Tf`, `gs`, `Do` or `scn` operator with unexpected operands. PDF readers resolve these differently.
- Text uses a font name that its resources do not define, or the content names an undefined graphics state, XObject or pattern. Some PDF readers search the resources of the enclosing page.
- A Type 3 font has no resources of its own, and one of its glyph procedures selects a font, graphics state, XObject or pattern by name.
- The corrected carrier exceeds a [parser or size limit](#limits-and-errors). Each corrected glyph adds up to two parsed values. A document with more than about 100,000 corrected glyphs needs a higher `MaximumParsedValues` when you open it.

## Read page text positions

A literal null or a reference to null in `/Resources`, `/MediaBox`, `/CropBox` or `/Rotate` inherits the nearest non-null value in the page tree. Without a crop box, the media box defines the visible area. Missing rotation defaults to zero.

A supplied `/Rotate` must be an integer multiple of 90. For example, `/Rotate 0` is valid and `/Rotate 0.0` is a real number that fails the check. A supplied `/Resources` must resolve to a dictionary. A stream is invalid even if its header contains fonts. These checks also apply to blank pages and inline images that use no named resources.

Check `PdfPageEvidence.Error` before using a page. An invalid rotation or resource value sets `MalformedPdf` on that page, with an empty glyph list, zero images and default geometry. Other pages remain available. A document-wide parser limit still causes `ReadPageEvidence` to throw `PdfException` with `LimitExceeded`.

`ReadPageEvidence` returns each page's crop box, rotation, image count and glyphs in painting order. Each glyph carries its Unicode text, baseline start and end, point size, rendering mode and orientation. It supports simple fonts and Identity-H CID fonts with ToUnicode mappings. Page evidence does not infer lines or reading order.

### Detect incomplete text

By default, an unpaired UTF-16 surrogate in a selected font's ToUnicode map fails the page with `MalformedPdf`, even if the page never uses that code. To keep the readable text and the position and advance of each unresolved glyph, opt in for a single read.

```csharp
using var pdf = PdfDocument.Open("document.pdf");
foreach (var page in pdf.ReadPageEvidence(allowInvalidToUnicodeText: true))
{
    if (page.Error is { } error)
    {
        Console.WriteLine($"Page {page.Number} failed with {error}");
        continue;
    }

    if (page.HasUnresolvedGlyphs)
        Console.WriteLine($"Page {page.Number} has incomplete text");
    Console.WriteLine(string.Concat(page.Glyphs.Select(g => g.Unicode)));
}
```

`HasUnresolvedGlyphs` is true when at least one returned glyph has `HasUnicodeMapping == false`. An unused invalid entry leaves the flag clear. Missing Identity-H mappings and unrecognized simple-font glyph names also produce unresolved glyphs in either mode.

| Glyph | `Unicode` | `HasUnicodeMapping` |
| --- | --- | --- |
| Unresolved | U+FFFD | `false` |
| Explicit replacement character | U+FFFD | `true` |
| Explicit empty destination | `""` | `true` |

Treat an unresolved glyph as a break when matching text. Removing it would turn `1�3` into `13`. The option leaves malformed range structures, odd byte lengths and parser limits subject to the same checks as a strict read.

## Supported input

The reader accepts spaces and tabs after the PDF header version. Indexed object offsets may point at PDF whitespace immediately before the object header, and the first offset in an object stream may skip whitespace. The reader still checks object identities and requires exact cross-reference section pointers. Catalog and XMP type names may be indirect. An indirect object stream type must be uncompressed.

Initial classic tables can split their rows across subsections and omit unused numbers. The reader accepts PyMuPDF’s free object-zero row with offset 0 and generation 65536. For an initial xref stream, it accepts a missing final row when the exact section pointer identifies that stream as object `N 0`, with `/Size` equal to N + 1 and `/Index [0 N]`. The row for object zero may be missing as well, which gives `/Index [1 N-1]`. Inconsistent trailer sizes still produce `MalformedPdf`. Ordinary attachment updates preserve the original index in the input prefix.

Page evidence and carrier inspection use the zlib checksum to locate the end of a Flate inline image. An `EI` inside the compressed data, in a later image, in text or in a comment cannot change the image boundary. This check counts decoded image bytes against the stream and operation limits. It does not render the pixels.

Check both `HasPdfA3Header` and `Findings` on the result of `InspectPdfA3Carrier`. The header must begin at byte zero, use PDF 1.0 through 1.7 and end immediately with CR, LF or CRLF. The next line must start with `%` and at least four bytes above 127. A space or tab before the line ending makes `HasPdfA3Header` false even when the binary comment is correct.

Inspection throws `PdfException` with `UnsupportedFeature` for invalid object spacing that would survive conversion. For example, an offset may point to the LF before an object number, but indenting the number with a space prevents archival use. Both `IsPdfA3` and `Conversion` reject incompatible headers and retained delimiters before writing output. Regenerate an incompatible carrier at its source. Ordinary attachments keep their existing version and binary-comment requirements.

During PDF/A-3 inspection, a literal `null` for catalog `/AA` or AcroForm `/XFA` has the same effect as omitting the entry. A reference to a null object still triggers a finding for either key.

Both `Conversion` and `IsPdfA3` give pages with content an explicit reference to their nearest inherited `/Resources` dictionary. This covers missing entries, literal nulls and references to null. Pages that already supply their own resources keep them. The update preserves the page content streams. Inspection uses the same inheritance rules, so an inherited resource alone produces no finding.

PDF/A-3 requires CR, LF or CRLF between the declared stream data and `endstream`. For example, `q Q\nendstream` needs `/Length 3`. A length of 4 includes the only line ending. Inspection and both archival modes throw `PdfException` with `UnsupportedFeature` if such a stream would survive the update. Conversion can supply a new delimiter when it already has to rewrite an embedded stream with a missing `/Subtype`. It preserves every declared byte.

Always validate the finished PDF.

| Area | Supported |
| --- | --- |
| Cross-references | Classic tables, xref streams, hybrid files, object streams, revision chains and linearized files |
| Attachment filters | `ReadAttachment`, `CopyAttachmentTo` and `ReadEmbeddedFile` accept unfiltered data and chains of up to eight FlateDecode, ASCIIHexDecode, ASCII85Decode or LZWDecode filters, including their short names. Attachment decoding supports predictor 1 and LZW EarlyChange 0 or 1. Flate data that is complete but has no Adler-32 checksum at its end is accepted, because ZUGFeRD.PDF-csharp writes attachments that way. A wrong or partial checksum and data that is cut off are reported as `MalformedPdf`. |
| Xref stream predictors | PNG predictors 10–15 for 8-bit, single-component rows |
| Filenames | Printable ASCII, and UTF-16BE with a byte-order mark |
| Signatures | Listing signatures and timestamps, and checking the signed content. Checking a signer against the application's trusted certificates. No list of authorities is included. [Read signatures](#read-signatures) |
| Encryption | Reading only, with `OpenReadOnly`: password-based encryption with RC4 (40 to 128 bits), AES-128 and AES-256 in every supported file layout. [Read an encrypted PDF](#read-an-encrypted-pdf) |
| WebAssembly | Creating a PDF/A-3b report with attachments and reading them back, with the same bytes as on other platforms. In the browser, .NET lacks the cryptography for the rest: `OpenReadOnly` fails on encrypted files with `CryptographicException` or `PlatformNotSupportedException`, and `ReadSignatures` lists signatures with `NotChecked` |

The incremental writer refuses encrypted and signed input. A linearized input gets an ordinary incremental update, so the result is a valid PDF that is no longer linearized. Rendering, editing existing page content, forms, signing and structural recovery of damaged files are outside the library's scope.

### Read an encrypted PDF

`Open` refuses every encrypted PDF. `OpenReadOnly` reads it, with the user or the owner password. Many encrypted PDFs need no password to open, so leave it out first.

```csharp
try
{
    using var pdf = PdfDocument.OpenReadOnly("protected.pdf", password: "secret");
    foreach (var file in pdf.ListAttachments())
        Console.WriteLine($"{file.DisplayName}: {pdf.ReadAttachment(file.Handle).Length} bytes");
}
catch (PdfException error) when (error.ProtectionReason == PdfProtectionReason.IncorrectPassword)
{
    // Ask for the password, or for another one.
}
```

| `ProtectionReason` | Meaning |
| --- | --- |
| `Encrypted` | The file is encrypted and was opened with `Open`. `OpenReadOnly` may read it. |
| `IncorrectPassword` | The password is neither the user nor the owner password. |
| `UnsupportedEncryption` | Another password does not help. The file uses certificates, a security handler of another vendor or Acrobat 9's AES-256 (revision 5), its encryption settings are damaged, or its revisions disagree on them. |
| `ExtractionNotPermitted` | The document does not permit copying its text, so `ReadPageEvidence` is refused. Attachments and metadata stay readable. The owner password lifts the restriction. |

The code of these errors is `ProtectedDocument`. For RC4 and AES-128, a file whose encryption settings were changed can also report `IncorrectPassword`, because the password check covers those settings. PDF encryption does not detect changed content, so a successful read does not show that a file is genuine.

`OpenReadOnly` also opens unencrypted files. The document cannot be updated in either case, and Blattkern never writes a decrypted copy. If a PDF encrypts only its attachments, `OpenReadOnly` still needs the password to open it.

## Read signatures

`ReadSignatures` lists the signatures and document timestamps in the current revision and checks whether the content that each one covers is unchanged. It does not use the network.

```csharp
using var pdf = PdfDocument.Open("signed.pdf");
foreach (var signature in pdf.ReadSignatures())
{
    Console.WriteLine($"{signature.FieldName}: {signature.Integrity} {signature.IntegrityMessage}");
    if (signature.CoveredLength > 0 && !signature.CoversWholeDocument)
        Console.WriteLine($"The file has content after the {signature.CoveredLength} signed bytes.");
}
```

| `Integrity` | Meaning |
| --- | --- |
| `Intact` | The covered bytes are the ones that the holder of the certificate's key signed. |
| `Invalid` | The covered bytes or the signature were changed, or the signature is damaged or leaves out content other than its own value. |
| `NotChecked` | No statement is possible. `IntegrityMessage` gives the reason, such as SHA-1 or a missing certificate. |

An intact signature does not answer two other questions:

- **Who signed?** Anyone can create a certificate in any name. `CheckTrust` tells whether the certificate leads to an authority that you trust. [Check the signer](#check-the-signer) `Name`, `Reason`, `Location` and `ClaimedSigningTime` are statements by the signing software. A signature does not always protect its certificate, so one with the same key could replace it. The replacement would still have to come from an authority that you trust.
- **Does the whole file belong to the signed version?** A signature covers one revision. If `CoversWholeDocument` is false, later content can change what the document shows, its attachments included. The signed version is the first `CoveredLength` bytes of the file. They open as a PDF of their own if the signer covered a complete revision, as signing software normally does.

`Timestamp` holds the time from a timestamping service, with its own `Integrity`. `Certification` gives the changes that a certifying author permits. Blattkern does not check whether later changes keep to it.

It checks the formats `adbe.pkcs7.detached`, `ETSI.CAdES.detached` and `ETSI.RFC3161` with SHA-256, SHA-384 or SHA-512, and RSA from 1024 bits, ECDSA, or RSA-PSS with a salt as long as the hash. An elliptic curve also needs the support of the operating system. A document can contain up to 256 signatures with up to 256 certificates each, and one call hashes up to 4 GiB. A signature that only a page annotation refers to is not listed. A signature can be stored directly inside another object, such as its field or the form, instead of through a reference. If a later revision rewrites that object, the result is `Invalid`, because the new copy is not signed.

### Check the signer

`CheckTrust` checks whether the signer's certificate leads to one that you trust. Blattkern has no list of authorities, so you supply the certificates or choose the operating system's store.

```csharp
var options = new PdfTrustOptions { TrustedCertificates = [File.ReadAllBytes("company-root.cer")] };
using var pdf = PdfDocument.Open("signed.pdf");
foreach (var signature in pdf.ReadSignatures())
{
    var trust = signature.CheckTrust(options);
    Console.WriteLine($"{signature.FieldName}: {signature.Integrity}, {trust.Status} {trust.Message}");
}
```

- **Accept a signature only if both results are good:** `Integrity` is `Intact` and `Status` is `Trusted`. Look at `CoversWholeDocument` too.
- `NotTrusted` comes with a `Problem`: an unknown authority, a missing issuer certificate, an expired or revoked certificate, one for another purpose such as a web server, or an invalid chain. `NotChecked` means that no statement is possible, for example because the signature is not intact or an issuer signed a certificate with SHA-1.
- **Time.** Certificates have to be valid at the time in a timestamp if you trust its service, which needs its authority among the trusted certificates. `TimestampCertificates` names separate ones for timestamps. Without such a timestamp, the current time counts, so a signature stops being trusted when the certificate expires. `PdfTrustOptions.Time` sets another time. `Time` and `TimeSource` in the result state which one was used. The timestamp service's own certificate has to be valid at the current time, or at the time you set.
- **Revocation.** `CheckRevocation` asks the issuers for revoked certificates. It is off by default, and it is the only setting with which Blattkern uses the network. Windows can update its own store of authorities by itself. The addresses come from the certificates in the PDF. A `Trusted` result with `Revocation` set to `Unknown` means that there is no answer: the server did not respond, a certificate has expired since the signature, or the system cannot check a chain that ends below a root certificate. `RevocationTimeout` applies to each answer. A revoked certificate gives `NotTrusted`, even if a timestamp shows that the signature is older.
- **Issuer certificates.** Blattkern does not download a missing one. Supply it in `IntermediateCertificates`. If the PDF holds another certificate with the key of an authority that you trust, for example an older one, Blattkern tries again without it.

Below the trusted certificate, a chain can use RSA from 1024 bits, RSA-PSS or ECDSA from 224 bits, each with SHA-256, SHA-384 or SHA-512, and Ed25519 or Ed448 where the system supports them. Any other algorithm gives `NotChecked`.

The operating system checks the chain, on Linux through OpenSSL, so rare rules can have different results on different systems.

To recognize qualified signatures under the EU's eIDAS regulation, use the separate package [Blattkern.TrustedLists](https://github.com/dariuszparys/blattkern/blob/main/src/Blattkern.TrustedLists/README.md).

## Limits and errors

Each parser operation allows 250,000 parsed values and operators by default, counted across the operation’s nested streams. To raise the limit for a known carrier, pass a positive `MaximumParsedValues` when opening the document. Inspection and incremental writing each start with that limit.

```csharp
var options = new PdfOpenOptions { MaximumParsedValues = 2_000_000 };
using var pdf = PdfDocument.Open("carrier.pdf", options: options);
var inspection = pdf.InspectPdfA3Carrier();
```

Blattkern enforces independent byte, depth and object limits so that a malformed or hostile PDF fails with an error instead of exhausting memory. A [repeatable fuzz run](https://github.com/dariuszparys/blattkern/blob/main/fixtures/fuzz/README.md) checks the reader on every build. The reader accepts PDFs up to 512 MiB, 64 revisions and 250,000 cross-reference entries. Each operation may decode up to 256 MiB. Each filter stage can produce up to 64 MiB and counts toward that total. ASCIIHex, ASCII85, LZW and multi-filter attachments also have a 64 MiB encoded-input limit. The writer accepts attachments up to 64 MiB each and 256 MiB per update, and output up to 512 MiB.

PDF processing failures raise `PdfException`. Its `Code` is `MalformedPdf`, `UnsupportedFeature`, `LimitExceeded`, `ProtectedDocument` or `DuplicateAttachment`. Reader and incremental writer operations accept a `CancellationToken`. When measuring or drawing text, `PdfTextException` identifies an unsupported scalar, missing glyph or malformed UTF-16 sequence and gives its UTF-16 index.

## Compatibility across releases

During 0.x, patch releases preserve the contracts below. A deliberate break requires a minor version change during 0.x and a major version change from 1.0 onward. Check the release notes for changes that affect your inputs.

- **.NET API.** Existing compiled callers keep working on supported frameworks. Public types, overloads, parameter names, defaults and enum values retain their meaning. New APIs and enum members can be added. Handle unknown values when switching on an enum.
- **Errors and limits.** Use the error code or text error reason for control flow. Names, numeric values and meanings are stable. Diagnostic wording can change. Documented resource ceilings and defaults apply independently. Lowering a ceiling or changing a default is a breaking change. Fixing a check that failed to enforce a documented limit can cause an input to return `LimitExceeded`.
- **CLI.** The [command forms, JSON fields and exit codes](https://github.com/dariuszparys/blattkern#list-and-extract-attachments) are stable. Listing preserves attachment order, zero-based indices, field types and nulls. Ignore unknown fields and JSON formatting. Extraction writes raw bytes to stdout. Diagnostics go to stderr.
- **PDF results.** New readers retain support for earlier writer output. Attachment identity, decoded bytes and page evidence matter. Handles belong to an open document and indices can change after an update. A fix can correct a glyph position or refuse an invalid archival update while leaving ordinary reading available. Check both the header and findings before an archival update.
- **Determinism.** Given the same inputs, options and drawing calls, one package version produces identical bytes across supported JIT and Native AOT hosts, on .NET 10 and .NET 11. New versions may change encoding, compression or object layout. An incremental update still preserves the exact input prefix.

[How the previous release is tested](https://github.com/dariuszparys/blattkern/blob/main/docs/TECHNICAL-SPEC.md#previous-release-compatibility)

## License

Apache-2.0. Parts of the PDF/A-3 content inspector are adapted from [Raitung](https://github.com/dariuszparys/raitung), also under Apache-2.0. [License](https://github.com/dariuszparys/blattkern/blob/main/LICENSE) · [Notice](https://github.com/dariuszparys/blattkern/blob/main/NOTICE) · [Report a vulnerability](https://github.com/dariuszparys/blattkern/blob/main/SECURITY.md)
