# Create a PDF from positioned text and rules

`PdfDocumentBuilder` takes page sizes, font bytes and drawing calls and returns an ordinary PDF 1.7. You choose the labels, formatting, line breaks and pagination. To create a hybrid invoice, pass the finished PDF to Raitung’s hybrid writer with the matching Cross Industry Invoice (CII) XML. [Supported features](../src/Blattkern/README.md#page-writing-feature-matrix) · [Page-writer specification](https://github.com/dariuszparys/blattkern/issues/11/artifacts/1)

## Create a ruled page

This example creates a 300 × 200 pt page with a horizontal rule 150 pt above its lower edge.

```csharp
using Blattkern;

var document = new PdfDocumentBuilder();
var page = document.AddPage(width: 300, height: 200);
page.DrawLine(24, 150, 276, 150, strokeWidth: 0.75);
byte[] pdf = document.Finish();
```

## Measure an amount before creating a page

Run this example with the repository root as the working directory. It reads the pinned Lato Regular fixture, computes the starting X coordinate for an amount aligned at 540 pt, and gets the baseline spacing from the same font.

```csharp
using System;
using System.IO;
using Blattkern;

var document = new PdfDocumentBuilder();
var font = document.RegisterFont(File.ReadAllBytes("fixtures/fonts/Lato-Regular.ttf"));
var metrics = document.MeasureText(font, 12, "1.234,56\u00A0€");
double x = 540 - metrics.Advance;
double baselineSpacing = metrics.Ascent - metrics.Descent;
Console.WriteLine($"Start at {x} pt, with {baselineSpacing} pt between baselines.");
```

## Write two invoice pages

Both pages draw with the same registered font. The amount on the second page ends at the right margin because `DrawText` uses the same glyph widths as `MeasureText`. Supply a static TrueType font licensed for embedding that contains the characters in the example.

```csharp
using System;
using Blattkern;

public static class InvoiceExample
{
    public static byte[] CreateInvoicePages(ReadOnlySpan<byte> fontBytes)
    {
        var document = new PdfDocumentBuilder();
        var font = document.RegisterFont(fontBytes);
        const double width = 595.28, height = 841.89; // A4 in points
        const double left = 48, right = width - 48;

        var first = document.AddPage(width, height);
        first.DrawText(font, 16, "Rechnung für Müller", x: left, baselineY: 790);
        first.DrawLine(left, 778, right, 778, strokeWidth: 0.75);

        var second = document.AddPage(width, height);
        const double size = 11, baseline = 735;
        const string amount = "1.234,56\u00A0€";
        var metrics = document.MeasureText(font, size, amount);
        second.DrawText(font, size, "Total", x: left, baselineY: baseline);
        second.DrawText(font, size, amount, x: right - metrics.Advance, baselineY: baseline);

        return document.Finish();
    }
}
```

## Document and page operations

| Member | Contract |
| --- | --- |
| `new PdfDocumentBuilder()` | Start an empty, in-memory document. Use each builder and its pages on one thread at a time. |
| `PdfFontHandle RegisterFont(ReadOnlySpan<byte> fontBytes)` | Validate and copy the bytes before returning. The caller can immediately reuse its buffer. The handle is an opaque reference type belonging to this builder. Each registration counts once. All pages drawing with the same handle share one embedded font program. |
| `PdfPageBuilder AddPage(double width, double height)` | Append an unrotated page in insertion order. Its visible box runs from `(0, 0)` to `(width, height)`. The origin is at the lower left. X increases rightwards and Y upwards. One point is 1/72 inch. |
| `PdfTextMetrics MeasureText(PdfFontHandle font, double pointSize, string text)` | Return `double Advance`, `Ascent` and `Descent` in points, even before adding a page. Measuring never allocates character codes or consumes a drawing budget. Extra measurements leave the finished bytes identical. |
| `void PdfPageBuilder.DrawText(PdfFontHandle font, double pointSize, string text, double x, double baselineY)` | Paint one horizontal, left-to-right run in solid black starting at the specified baseline. Validate the whole run before recording it. An empty string measures zero advance with normal ascent and descent. Drawing it validates the arguments and records nothing. |
| `void PdfPageBuilder.DrawLine(double x1, double y1, double x2, double y2, double strokeWidth)` | Stroke a straight solid black segment between the endpoints, with a centered stroke and flat ends. |
| `void PdfPageBuilder.LinkToPage(PdfPageBounds area, PdfPageBuilder target)` | Make a nonempty area within this page an invisible link to the top of a page from the same builder. Keep the reader's zoom. |
| `byte[] Finish()` | Return an independently owned, complete PDF snapshot. A blank page is valid. Zero pages raise `InvalidOperationException`. The builder can be used again after a snapshot. |

Page dimensions, coordinates, point sizes and stroke widths are in points. Accept finite values with magnitude at most 14,400. Round geometry to six decimal places, midpoint to even, with the same result on .NET 10 and .NET 11, and write either sign of zero as `0`. After rounding, `AddPage` requires each dimension to be between 3 and 14,400 pt inclusive so the page box meets Raitung’s PDF/A-3 size requirement. Point sizes and stroke widths must be positive after rounding. [PDF/A page boundary rule](https://github.com/veraPDF/veraPDF-validation-profiles/wiki/PDFA-Parts-2-and-3-rules#rule-6113-11)

Coincident line endpoints produce an empty stroke. For text and lines, coordinates outside the page are valid and painting is clipped at the visible box. Text and rules paint in call order on each page, including calls made after creating a later page.

Nonfinite, out-of-range or invalid positive arguments raise `ArgumentOutOfRangeException` naming the parameter. A null handle or string raises `ArgumentNullException`. Using another document's font raises `ArgumentException` for `font`, even if the two registrations used identical bytes. A link to another document's page raises `ArgumentException` for `target`, and an empty link area or one that extends past the page raises `ArgumentOutOfRangeException` for `area`. Failed calls leave the document as it was before the call. A failed `Finish` returns no bytes.

## Fonts and text

Register a single static TrueType face with `glyf` outlines, a Unicode character map and horizontal metrics. Collections, variable fonts, CFF outlines and web font containers are unsupported. An empty or malformed font raises `ArgumentException` for `fontBytes`. Unsupported formats and permissions that prohibit outline embedding, including restricted and bitmap-only embedding, raise `PdfException` with code `UnsupportedFeature`.

**Font subsetting since 0.6.0.** At each `Finish()`, all pages share one offline subset per used handle. It includes glyph zero (`.notdef`), the glyphs drawn anywhere in the snapshot and every component of those glyphs, including nested composites. Measuring a character adds nothing. Drawing a new character after `Finish()` expands the next snapshot without changing earlier PDFs.

The writer preserves outlines, hinting and advances. It recalculates horizontal metrics for the retained glyphs and keeps the original font bounding box for consistent rendering.

The writer assigns compact glyph IDs, updates composite references and maps PDF character codes to the new IDs through `CIDToGIDMap`. The PDF font name starts with six uppercase letters and a plus sign. The separate `ToUnicode` map preserves each original character even when several share one glyph.

If `OS/2.fsType` prohibits subsetting (bit 8 in version 2 or later) and allows outline embedding, Blattkern embeds the original bytes with the original glyph IDs and name. Registration limits always count the supplied bytes. Versions through 0.5.2 and [repairs of existing carriers](../src/Blattkern/README.md#embed-a-supplied-truetype-font) use full embedding. [OpenType embedding permissions](https://learn.microsoft.com/en-us/typography/opentype/spec/os2#fstype) · [Size and performance comparison](../benchmarks/FONT-SUBSETTING.md)

Select one Unicode `cmap` at registration. In priority order, the supported (platform ID, encoding ID, format) records are `(3, 10, 12)`, `(0, 4, 12)`, `(3, 1, 4)` and `(0, 3, 4)`. Use that subtable for every lookup. If none qualifies, registration raises `UnsupportedFeature`. A missing entry in the chosen map produces the text diagnostic below. [OpenType character maps](https://learn.microsoft.com/en-us/typography/opentype/spec/cmap#encoding-records-and-encodings)

The following Unicode scalars are accepted when the font maps them to a glyph other than glyph zero. Ranges include both endpoints.

| Repertoire | Code points |
| --- | --- |
| Printable ASCII, including digits, space, parentheses and backslash | U+0020–U+007E |
| Nonbreaking space, Latin-1 punctuation and symbols, and precomposed Latin letters including ÄÖÜäöüß | U+00A0–U+00AC and U+00AE–U+00FF |
| Capital sharp S, en and em dash, quotation marks, ellipsis and euro sign | U+1E9E, U+2013–U+2014, U+2018–U+201A, U+201C–U+201E, U+2026, U+20AC |

Consume the original string one scalar at a time, with one glyph advance per scalar. Decoding a run’s PDF character codes through the font’s `ToUnicode` map must reproduce the input scalars in order, including repeated spaces. Ordinary space (U+0020) and nonbreaking space (U+00A0) require distinct codes even when the font maps them to the same glyph. There is no normalization, font fallback, discretionary hyphenation, shaping, bidirectional reordering or kerning. The caller supplies separate runs for line breaks.

`MeasureText` and `DrawText` report the first text error from left to right with a `PdfTextException` (an `ArgumentException` for `text`). Its `PdfTextError Reason` is one of the values below, `int Utf16Index` is the zero-based code-unit offset into the original C# string, and `int Value` holds the offending scalar or code unit. The diagnostic includes the position and hexadecimal value.

| Reason | Example |
| --- | --- |
| `UnsupportedScalar` | `"Mu\u0308ller"` fails at index 2, value U+0308 (combining diaeresis). A supplementary scalar outside the repertoire reports its full value and the index of its high surrogate. |
| `MissingGlyph` | For a font without €, `"9 €"` fails at index 2, value U+20AC. |
| `MalformedUtf16` | `"A\uD800"` fails at index 1, value 0xD800. An unpaired high or low surrogate reports its own raw code unit. |

## Measure and align a run

Use the rounded point size for both operations. For each mapped glyph, compute its width in thousandths of an em as `1000 × hmtx.advanceWidth / head.unitsPerEm` and round to six decimal places, midpoint to even. Write those widths into the PDF. Sum them exactly at that precision, then compute `Advance = roundToEven(sumOfWidths × pointSize / 1000, 6)` in points. For example, widths of 250 and 750 give a 12 pt advance at 12 pt. This keeps long runs aligned without rounding each pen position to a whole point. The advance measures baseline displacement, so a space contributes its full width.

Scale the signed `hhea.ascender` and `hhea.descender` by `pointSize / head.unitsPerEm` and round each to six decimal places, midpoint to even. A descender below the baseline is negative. For equal-size lines, `Ascent - Descent` gives a baseline interval before adding the caller's chosen gap. For example, at 10 pt, metrics of 800 and −200 in a 1,000-unit em give an ascent of 8 pt and a descent of −2 pt. Neither line gap nor glyph ink bounds enter the calculation. [OpenType horizontal metrics](https://learn.microsoft.com/en-us/typography/opentype/spec/hmtx) · [Horizontal header](https://learn.microsoft.com/en-us/typography/opentype/spec/hhea)

## Stream compression

Starting with 0.6.0, the writer tries lossless compression separately for each page content stream, embedded font program, `CIDToGIDMap` and `ToUnicode` map. It uses `/FlateDecode` only if the entire stream object shrinks, counting the filter entry and the digits in `/Length`. A blank page has an empty, unfiltered stream.

`/Length` counts stored bytes between the line endings that delimit the stream. For a TrueType font, `/Length1` counts the decoded program bytes after any subsetting. The 32 MiB output limit applies to the complete serialized PDF. Compression leaves registration and drawing limits unchanged. Appending a revision to an existing PDF preserves its entire original byte sequence.

The [managed encoder](../src/Blattkern/PdfFlate.cs) writes a [zlib stream](https://www.rfc-editor.org/rfc/rfc1950.html) with one [fixed Huffman block](https://datatracker.ietf.org/doc/html/rfc1951#section-3.2.6). It searches up to 16 previous positions for each four-byte prefix and picks the nearest match on ties. The same rules apply on every host. [Size, time and allocation measurements](../benchmarks/STREAM-COMPRESSION.md)

## Resource limits and output

All maxima are inclusive and apply together. MiB means 1,048,576 bytes.

| Resource | Maximum |
| --- | --- |
| Registered fonts | 8 per document, 8 MiB per font, 32 MiB of supplied font bytes in total |
| Pages | 256 per document |
| Text per run | 4,096 Unicode scalars for either measurement or drawing |
| Drawing calls | 4,096 nonempty text runs and line segments **combined** per document. Each line counts once, including a coincident pair of endpoints. |
| Links between pages | 1,024 per document, so that an archival update of the finished PDF stays within the default parsing limit |
| Drawn text | 250,000 scalars across all pages |
| Finished PDF | 32 MiB including embedded fonts, streams and cross-reference data |

Reject the first call that would exceed an input or drawing limit, or fail `Finish` if the complete output would exceed its ceiling. Raise `PdfException` with code `LimitExceeded` and identify the resource and its maximum. For each run, validate the first 4,096 scalars from left to right. If text remains after that valid prefix, report the run limit. Measurements apply the per-run limit independently of prior calls. Count supplied font bytes at registration, including unused fonts. The output cap applies separately to the serialized bytes, including their PDF overhead.

The 0.3.0 reader allows 1,000,000 glyphs and charges content operands and operators against a separate 250,000-value budget. Encode runs as strings of two-byte character codes, with shared indirect fonts and widths for the used characters. One 4,096-scalar run then occupies 8 KiB of decoded string data. Keep the serialized structures and content within the reader's budgets at combined maxima, including its 64 MiB decoded-stream and 256 MiB operation limits. The carrier size leaves room for Raitung's incremental attachment update under the reader's 512 MiB input ceiling. [Page reader](../src/Blattkern/PdfPageInterpreter.cs) · [Parser limits](../src/Blattkern/PdfSyntax.cs) · [Stream and file limits](TECHNICAL-SPEC.md#4-resource-limits-and-privacy)

Identical successful registrations, pages and drawing calls with identical inputs produce byte-identical PDFs in the same packed version. The package workflow compares the SHA-256 digests of the writer fixture under JIT and Native AOT on Windows x64, Linux x64 and macOS arm64. [Package verification workflow](../.github/workflows/ci.yml)

## Verify the two-page fixture

From the repository root, run the following commands with the .NET 10 SDK, Python 3, qpdf and Poppler’s `pdftotext` and `pdftoppm` on your path. The first writer run exercises invalid inputs and resource limits. The second produces a PDF you can open to inspect both pages.

```sh
mkdir -p artifacts/page-writer
dotnet run --project tests/WriterChecks -c Release -- fixtures
dotnet run --project tests/WriterChecks -c Release --no-build -- --write-text-fixture fixtures artifacts/page-writer/searchable.pdf
python3 tests/text_writer.py artifacts/page-writer/searchable.pdf
```

The verifier opens the file with qpdf recovery disabled and checks all five decoded stream hashes against the uncompressed fixture. It checks each stored length, filter and line ending, then compares Poppler’s complete word sequence on each page with the fixture text. It uses an absolute tolerance of **0.01 pt** for page dimensions, run starts, baselines, advances and the 540 pt right edge. The expected advances come from the pinned Lato font. Because word extraction can collapse whitespace, the verifier also decodes the PDF character codes through `ToUnicode` to check repeated spaces and U+00A0 exactly. It checks that both pages use the same embedded font program. [Fixture font and metrics](../fixtures/fonts/README.md) · [Text and geometry checks](../tests/text_writer.py)

At **288 dpi**, one device pixel spans **0.25 pt**. The raster checks allow one pixel at edges for rounding and antialiasing. They inspect ink and whitespace around the umlaut dots, euro signs, horizontal rule and second-page rows. [Raster checks](../tests/text_raster.py)

## Verify the released Raitung handoff

The producer uses the page writer from source or a local package to create a two-page invoice carrier matching the repository’s EN 16931 CII fixture. In a separate process, the consumer opens the PDF with the published Raitung.Pdf 1.2.0 package and its pinned Blattkern 0.3.0 dependency. Only the file crosses the package boundary. [Invoice XML](../pilot/fixtures/factur-x.xml) · [Raitung package versions](https://github.com/dariuszparys/raitung/blob/v1.2.0/Directory.Packages.props)

From the repository root, use the .NET 10 SDK, Python 3 and a running Docker engine with Linux amd64 image support for veraPDF. Download the pinned Mustang CLI and set `MUSTANG_JAR` to its absolute path. The validator checks the jar’s SHA-256.

```sh
mkdir -p artifacts
curl -fL -o artifacts/Mustang-CLI-2.26.0.jar https://github.com/ZUGFeRD/mustangproject/releases/download/core-2.26.0/Mustang-CLI-2.26.0.jar
export MUSTANG_JAR="$PWD/artifacts/Mustang-CLI-2.26.0.jar"
```

Run the check first with the managed writer from source. Then pack Blattkern into a directory containing only that version’s `.nupkg` and run the same check against the package.

```sh
python3 tests/raitung_handoff.py artifacts/handoff/managed
dotnet pack src/Blattkern -c Release -o artifacts/package
python3 tests/raitung_handoff.py artifacts/handoff/packed --package artifacts/package
```

Each run requires `HybridPdf.Check` to return no findings for the ordinary carrier. Raitung attaches the XML with the timestamp `2026-12-03T12:00:00Z`, extracts the associated `factur-x.xml` and compares every byte with the fixture. Its consistency check must find five fields on page 1 (invoice number, issue date, due date, seller VAT ID and IBAN) and three on page 2 (net amount, VAT and gross total). [Carrier example](../tests/HandoffCarrier/HandoffInvoice.cs) · [Released consumer](../tests/RaitungHandoff/Program.cs) · [Carrier and invoice checks](../tests/RaitungHandoff/HandoffChecks.cs)

Each output directory contains `carrier.pdf`, the final `invoice.pdf`, the producer identity in `producer.json`, and the consumer’s package versions, hashes and field matches in `handoff.json`. Check `verapdf.xml` for the final invoice’s PDF/A-3b verdict and `mustang.xml` for its PDF and embedded XML validation results. [Handoff runner](../tests/raitung_handoff.py)

[Raitung interoperability](https://github.com/dariuszparys/blattkern/actions/workflows/interop.yml) runs weekly and on demand. It calls package verification, checks the downloaded package checksum and compares the managed and packed carriers and final invoices byte for byte. Download `raitung-handoff` for both sets of results and the [page-writing benchmark](../benchmarks/PAGE-WRITING.md). The benchmark uses its own pinned Raitung.Pdf 1.5.0 and Blattkern 0.5.1 for attachment.

The release workflow calls package verification directly. The invoice comparisons cannot block publication. They test files with historical consumers. Raitung qualifies an engine upgrade separately against its own invoice corpus.
