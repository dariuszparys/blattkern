# Blattkern — Native AOT PDF Library Technical Specification

**Package** `Blattkern` ([releases](https://github.com/dariuszparys/blattkern/releases)) · **Target** .NET 10 / C# 14 · **License** Apache-2.0

[Create a PDF/A-3b report](#create-a-report-from-new-pages) with searchable pages, [generated XMP](#standard-pdfa-3b-metadata) and associated source files. The [flow report example](../examples/FlowReport/README.md) includes sample inputs and independent validation commands.

Version 0.7.0 reads direct file specifications, sparse and split initial tables, PyMuPDF’s object-zero variant and unambiguous missing xref stream self-entries. Page evidence preserves empty Unicode mappings and handles Flate inline images before other uses of `EI`. [Reader rules](#reader-rules) · [Independent results](../fixtures/corpus/RESULTS.md) · [TrueType carrier repair](#truetype-carrier-repair)

Version 0.6.5 makes inherited page resources explicit in PDF/A-3 updates (6.2.2) and requires a separate line ending between a retained stream's declared data and `endstream` (6.1.7.1). [veraPDF controls and rendering comparisons](../tests/repair_conformance.py)

Version 0.6.4 separates permissive PDF reading from archival eligibility. An incremental update preserves the input prefix, so it cannot fix a padded version line or invalid spacing on an object that keeps its original definition. See [ISO 19005-3, 6.1.2 and 6.1.9](https://cdn.standards.iteh.ai/samples/57229/c82288be2ba4477380a07c31c3818eef/ISO-19005-3-2012.pdf#page=12).

Version 0.6.3 accepts whitespace padding and indirect type names under the reader rules below. Page evidence inherits properties through nulls. PDF/A-3 inspection treats literal nulls in catalog `/AA` and AcroForm `/XFA` as absent. Indirect nulls still trigger findings for these two entries, as verified against the [pinned veraPDF profile](../tests/repair_conformance.py).

Version 0.6.2 starts each tiling pattern with the default text state to prevent the page's OCR mode from hiding visible font use. Form XObjects still inherit the caller's text state.

Version 0.6.1 checks the active text rendering mode at each text-showing operation. Under ISO 19005-3 §6.2.11.4.1, fonts used solely in mode 3 need no embedded program. Inspection tracks those uses separately so the first painted or clipping use still triggers the embedding check.

Version 0.6.0 adds [TrueType subsetting](PAGE-WRITING.md#fonts-and-text) across pages and [lossless stream compression](PAGE-WRITING.md#stream-compression) to `PdfDocumentBuilder`. Identical drawing calls can produce different bytes than in 0.5.2. Output remains deterministic across supported hosts within a package version.

Version 0.5.2 checks page widgets when determining signature status, follows `/Next` chains during action inspection and repair, and reports `MalformedPdf` for FlateDecode streams that request a preset dictionary.

Version 0.5.0 added per-document parser limits, incremental dictionary repairs and embedding of supplied TrueType fonts in existing carriers. Version 0.4.0 added an in-memory PDF 1.7 page writer with positioned, searchable text, embedded TrueType fonts and line segments. Version 0.3 extended attachment filter support to all extraction methods and added CLI listing and extraction by index. Sections 5 and 6 record the completed 0.1 pilot and its benchmarks. [API, supported input and limits](../src/Blattkern/README.md)

## 1. Product and first use case

Build a standalone managed PDF library for fast, low-allocation inspection and targeted updates. The first useful workflow is to open an existing PDF, list and extract its document-level attachments, and append an embedded file without rendering or modifying page content. Raitung is the first consumer, not a dependency or a constraint on the core API.

The public release requires a reusable NuGet package, a Native AOT smoke-test CLI, publicly reproducible benchmarks and documented format limits. This repository records the prerelease evidence for warm, in-memory invoice extraction against Raitung’s pinned PdfPig-based implementation. [Release decision and feature matrix](../benchmarks/RELEASE-DECISION.md)

### In scope

| Area | Reader and incremental writer |
| --- | --- |
| Input | Seekable PDFs from memory, a file or a stream. The reader accepts headers for PDF 1.0–1.7 and 2.0. Ordinary attachments require effective PDF 1.4 or newer. Encrypted input only through the opt-in read-only profile below |
| Structure | Classic cross-reference tables, xref streams, hybrid references, object streams and revision chains |
| Reading | Document-level EmbeddedFiles name tree and catalog AF array, page AF arrays, attachment and file-specification metadata, decoded bytes, the catalog XMP packet and the document information dictionary |
| Page glyphs | Crop box, rotation, image count and glyphs in painting order with Unicode, baseline, size, rendering mode and orientation, for simple fonts and Identity-H CID fonts with ToUnicode mappings |
| Inspection | Ordered findings on encryption, signatures, fonts, colour spaces, output intents, filters, images, forms, annotations, graphics state and actions that block a PDF/A-3b attachment update |
| Encryption | Read-only: from memory, a Standard security handler revision 6 (AESV3) file with an empty user password on one classic xref, when its permissions allow extraction |
| Writing | Add one or more document-level attachments per incremental update. Prepare PDF/A-3b with generated standard XMP or a complete caller-supplied packet, an output intent and associated-file registrations |
| Integration | Raitung's PDF backend in a disposable Raitung checkout, compared with the reference implementation on every public operation |
| Deployment | No third-party runtime packages or separately deployed native PDF engine; Native AOT and trimming checked in a consuming application |

**Page-writing features**

| Area | Supported scope |
| --- | --- |
| Document | Create an ordinary PDF 1.7 with 1–256 unrotated pages, each 3–14,400 pt wide and high. `Finish()` returns up to 32 MiB. |
| Drawing | Place black text at a baseline and stroke solid black straight lines with flat ends. Up to 4,096 nonempty runs and lines combined per document. The caller handles layout and page breaks. |
| Fonts | Supply static, single-face TrueType fonts with horizontal metrics, a supported Unicode `cmap` and embeddable `glyf` outlines. Pages share one subset per used handle, including all composite dependencies. Fonts that forbid subsetting retain the full program. Register up to 8 fonts, with 8 MiB per input font and 32 MiB total. |
| Compression | Fresh page content, `FontFile2`, `CIDToGIDMap` and `ToUnicode` use FlateDecode when the complete stream object shrinks. The [managed encoder](../src/Blattkern/PdfFlate.cs) uses a fixed Huffman block and a bounded search in a 32 KiB window. |
| Scripts | Horizontal left-to-right text from the supported Latin repertoire, including precomposed German letters, nonbreaking space and €. One glyph per scalar, up to 4,096 scalars per run and 250,000 drawn per document. [Complete character ranges and font restrictions](PAGE-WRITING.md#fonts-and-text) |
| Measurements | Baseline advance, ascent and signed descent in points. Measurement uses the same widths as drawing. [Two-page example](PAGE-WRITING.md#write-two-invoice-pages) |
| Invoice handoff | Separate processes exchange an ordinary PDF. Raitung.Pdf 1.2.0 opens it with released Blattkern 0.3.0 and adds the invoice XML and archival metadata. The independent [interoperability workflow](../.github/workflows/interop.yml) checks the final hybrid with veraPDF and Mustang. [Reproduce the handoff](PAGE-WRITING.md#verify-the-released-raitung-handoff) |

### Out of scope

Blattkern excludes rendering, automatic layout, reading-order and line text extraction, performing OCR, editing existing page content, creating annotations and page-level attachments, forms, redaction, writing encrypted files, signing or editing digitally signed files, full rewrites, structural recovery of damaged files and an internal PDF/A validator. Glyph reading reports positioned glyphs. Archival preparation updates a carrier the caller has checked. Use an external validator to verify the resulting PDF/A file.

## 2. Architecture

| Layer | Responsibility |
| --- | --- |
| Byte source | Positional reads with 64-bit offsets and bounded slices; allow a zero-copy read path for caller-owned memory; do not copy the full input merely to open it |
| Syntax | Span-based tokenization of PDF names, strings, numbers, arrays, dictionaries, references and stream headers; preserve raw forms where needed for faithful rewrite of touched structures |
| Index | Read xref sections at open and resolve referenced objects on demand by object number and generation |
| Document | Build only the reachable graph needed for the catalog, name tree, associated files and metadata; expose attachment descriptors, not parser internals |
| Page writer | Measure text from caller-supplied font bytes, record positioned text and lines on new pages, and serialize a complete PDF 1.7 snapshot |
| Writer | Plan and validate one update before output; preserve untouched dictionaries and references; serialize new and revised objects and append a minimal xref/trailer |
| Consumer adapter | Raitung supplies invoice XML bytes and profile-specific filename, MIME type, AF relationship and XMP; the core does not interpret invoice data |

No global mutable caches. A document instance is disposable and not thread-safe. Independent documents may be processed concurrently. Use pooled scratch buffers only where measurements justify them. Borrowed buffers must not escape their lifetime. Keep Bash, BenchmarkDotNet and external validators in tooling or tests, not in the distributed package.

### Reader rules

1. Locate the final `%%EOF` and `startxref`. Resolve entries newest first by object number, including free entries that mask older live objects. In a hybrid revision consult the primary table, its `/XRefStm` companion, then the table trailer’s `/Prev`. Treat conflicting definitions within the same table/companion pair as unsupported. Check offset bounds and cycles. A linearized PDF can legitimately have a forward `/Prev` from its first-page section. [ISO 32000-1, §§7.5.5–7.5.8 and Annex F](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf)
2. Resolve the effective trailer. `Open` rejects encrypted input (`ProtectedDocument`); `OpenReadOnlyWithEmptyPassword` accepts only the encryption profile in §1, authenticates the permissions dictionary and verifies that extraction is permitted. A higher catalog `/Version` can raise the header version. For xref streams, validate the `/W` field widths, the `/Index` ranges (default `[0 /Size]`) and the decoded record count. For a compressed object, check generation zero, the object-stream `/N` and `/First`, and the object number at the indexed slot. Attachment discovery and extraction never traverse page content.
3. Use the encoded `/Length` to delimit stream data and verify the closing token at that boundary. Accept indirect lengths on ordinary streams. Attachment extraction supports unfiltered data and up to eight FlateDecode, ASCIIHexDecode, ASCII85Decode or LZWDecode filters, with predictor 1. Count each filter’s output toward the operation’s decoded-byte budget. Xref and object streams support unfiltered data and a single `/FlateDecode`, including its one-element array form. Xref streams also support PNG predictors 10–15 with one 8-bit component and one complete xref record per row. Listing an attachment reads its metadata without decoding its payload.
4. Walk both the catalog’s `/Names` → `/EmbeddedFiles` tree and `/AF` array. Treat each direct Filespec dictionary as a distinct occurrence. List each embedded Filespec reference once, aggregating its tree keys and discovery flags. Distinct Filespecs remain distinct even if their names or payloads match. Preserve each tree key and its traversal position separately from the `/UF` and `/F` names. For display prefer `/UF`, then `/F`, then the first tree key. List in first-key order, followed by AF-only entries in array order. Skip external-only associations. `ListPageAttachments` then walks the page tree and reads `/AF` from each page dictionary. Never inherit it from page tree nodes. A null or absent entry means no files. List each reference once per page, in array order. An indirect Filespec has one handle per open document, whichever listing finds it first. Page tree nodes and `/AF` entries count against the same 250,000 visits as the document-level walk, and the tree can be 64 levels deep. `ListAttachments` never visits pages. [Page attachment checks](../tests/ReaderChecks/PageAttachmentChecks.cs)
5. Extract through the Filespec’s `/EF` dictionary. Accept `/EF/F` when a Unicode display name is present, and `/EF/UF` when supplied. If these point to different streams, `ReadAttachment` reports `UnsupportedFeature`, while `ReadEmbeddedFile` reads `/EF/UF`. A stream dictionary with its own `/F` pointing to external data yields `UnsupportedFeature` on both paths. Treat a dangling stream reference or malformed tree on the requested path as `MalformedPdf`. Never search external locations or scan the file to repair an offset.

The following compatibility rules apply within the same parser budgets.

- Require `%PDF-` at byte zero. Permit spaces and tabs between the version and one LF, CR or CRLF. Inspect the physical second line for a binary comment.
- For archival updates only, require the line ending immediately after the 1.0–1.7 version. Check the first four bytes after the second line's percent sign. The version line with CRLF and the same line with space-LF produce the same second-line offset. [Header checks](../tests/ReaderChecks/HeaderChecks.cs)
- In the effective index, check the actual object number, generation and `obj` token for single white-space separators. Require a line ending before the number, after `obj` and on both sides of `endobj`. For PDF/A-3, require CR, LF or CRLF immediately after the encoded bytes counted by `/Length`, including for zero-length streams. Compressed slots have no physical object header. Skip superseded definitions, including the catalog and any objects the attachment plan replaces. Conversion can replace a Filespec missing `/AFRelationship` or a stream missing `/Subtype`. Registration alone preserves these definitions. [Offset and replacement checks](../tests/ReaderChecks/OffsetChecks.cs) · [veraPDF controls](../tests/repair_conformance.py)
- A direct xref entry may point at PDF whitespace immediately before the matching object header. This includes an xref stream’s own entry. Require exact section pointers for `startxref`, `/Prev` and `/XRefStm`. In an object stream, accept a positive first relative offset only if every byte it skips after `/First` is PDF whitespace. Keep each member at `/First` plus its own offset.
- An initial classic table can have multiple subsections and omit unused numbers. Require a free object zero, a row for `/Size − 1` and unique, in-range rows. Treat the classic row `0000000000 65536 f` at object zero like generation 65535. A free-list link can name an omitted slot. Neither free nor absent objects resolve.
- For an initial non-linearized xref stream at the exact section pointer, accept the missing self-entry only for object `N 0` with `/Index [0 N]` and `/Size N+1`. Charge that one entry to the original revision. Refuse conflicting offsets or definitions. An ordinary update writes its own complete section and preserves the original bytes. [Cross-reference checks](../tests/ReaderChecks/CrossReferenceChecks.cs)
- Resolve catalog `/Type` in the revision being checked. Permit indirect XMP `/Type` and `/Subtype` names. Object stream `/Type` and `/Length` references must be uncompressed. Xref stream `/Type` remains direct.
- For page evidence, use the nearest non-null resolved `/Resources`, `/MediaBox`, `/CropBox` and `/Rotate` on the path from the page to the root. Default the crop box to the media box and rotation to zero. Resolve shared defaults on first use and cache the result, including absence, per ancestor and key for that traversal. A local override shields the page from an invalid ancestor value.
- For inline images, use unfiltered row geometry or the first filter’s end marker. With `/Fl` or `/FlateDecode` first, inflate a single zlib member through its checksum under the shared budgets. Require whitespace and a delimited `EI`. Discard decoded pixels. For filters without a recognized terminator reject ambiguous boundaries. [Page and inspection checks](../tests/ReaderChecks/InlineImageChecks.cs)
- A non-null `/Rotate` must be an integer multiple of 90. A non-null `/Resources` must resolve to a dictionary. Reject streams even when the stream header contains usable resource entries. Validate both properties even for blank pages and inline images. An invalid value yields a per-page `MalformedPdf` diagnostic with no glyphs or images. Operation limits still propagate as `LimitExceeded`. [Page evidence checks](../tests/ReaderChecks/PageEvidenceChecks.cs) · [Parser limit checks](../tests/ReaderChecks/ParserLimitChecks.cs)

The reader corpus records how these rules hold on 36 PDFs from independent producers and four synthetic controls. All outcomes match the published expectations. [Corpus results](../fixtures/corpus/README.md)

### Standard PDF/A-3b metadata

`new PdfA3Metadata { Title = "Flow test", Author = "Lab" }.CreateXmp()` returns a new UTF-8 packet with `pdfaid:part="3"` and `pdfaid:conformance="B"`. It writes the title as the `x-default` alternative of `dc:title` and the author as the sole item in the ordered `dc:creator` sequence. [Dublin Core properties](https://developer.adobe.com/xmp/docs/xmp-namespaces/dc/)

`CreationTime` and `ModificationTime` map to `xmp:CreateDate` and `xmp:ModifyDate`. Each retains the supplied offset (including `+00:00`) and up to seven fractional digits. Null omits a property. An empty string remains empty. No clock, local time zone or identifier generator supplies defaults. [XMP dates](https://developer.adobe.com/xmp/docs/xmp-namespaces/xmp/)

Invalid UTF-16 or XML 1.0 text raises `ArgumentException`. The 4 MiB limit includes the packet wrapper, escaped text and UTF-8 encoding. Exceeding it raises `PdfException` with `LimitExceeded`. Generation never reads or merges a packet. Applications that need custom properties or extension schemas supply a complete `ReplacementXmp`. [XML and boundary checks](../tests/WriterChecks/MetadataChecks.cs)

### Create a report from new pages

Draw searchable text with an embedded font and open the ordinary PDF 1.7 bytes from `PdfDocumentBuilder.Finish()`. To prepare a report, pass `WriteWithAttachment` a CSV request with `Relationship = "Data"`, `MediaType = "text/csv"` and a modification time. Set `Conversion = new PdfA3ConversionOptions(srgbBytes) { Metadata = metadata }`. Supply the complete sRGB ICC profile. The writer checks for a missing profile and enforces the 64 MiB stream limit. An independent validator must check the profile and finished PDF.

Generated metadata triggers `InspectPdfA3Carrier` before consuming the attachment. The writer rejects findings, existing catalog metadata and a trailer information dictionary with `UnsupportedFeature`. For an existing document, inspect it and supply a synchronized complete packet explicitly. Combining generated metadata with `ReplacementXmp` or `IsPdfA3` raises `ArgumentException`.

Reopen the validated report and set only `IsPdfA3 = true` to append a `Supplement` with its own filename, MIME type and modification time. This preserves the XMP and the earlier revision as an exact prefix. Validate again. To add both files while converting the pages, pass them to `WriteWithAttachments` instead. Each file can contain up to 64 MiB and needs a unique name-tree key. One update can add up to 256 MiB. The 32 MiB page snapshot limit and 512 MiB whole PDF limit apply independently. Use a new destination path for atomic publication. [Writer checks](../tests/WriterChecks/Program.cs)

### Incremental writer rules

| Carrier | Attachment registration | Filename entries |
| --- | --- | --- |
| Ordinary PDF 1.4–1.6 | EmbeddedFiles name tree only | Printable ASCII `/F` |
| Ordinary PDF 1.7 | EmbeddedFiles name tree only | `/F` and Unicode `/UF` |
| PDF 2.0 | Name tree, plus catalog `/AF` when a relationship is supplied | `/F` and `/UF` |
| Explicit PDF/A-3 pilot (PDF 1.7 carrier) | Both registrations and a profile-appropriate relationship | `/F` and `/UF` |

A requested association writes `/AFRelationship` on the same indirect Filespec that both registrations reference. Reject incompatible carrier/relationship combinations before output. Encode the parameter-free MIME type as a PDF name, so `text/xml` becomes `/text#2Fxml`. [PDF Association guidance on associated files](https://pdfa.org/resource/pdf-2-0-application-note-002-associated-files/) · [ISO 32000-2 syntax corrections, Tables 43–45](https://pdf-issues.pdfa.org/32000-2-2020/clause07.html)

- Copy the original bytes verbatim as the prefix of a **new output**. Append new and revised indirect objects, the xref and trailer information, `startxref` and `%%EOF`. Write a binary revision only when the original header has the binary-data comment required by the effective PDF version. Ordinary text-only carriers without that marker accept text-only revisions. The explicit PDF/A-3 workflow requires four high bytes immediately after the second line’s percent sign, even for text-only revisions. [ISO 32000-2 syntax corrections, §7.5.2](https://pdf-issues.pdfa.org/32000-2-2020/clause07.html) · [Writer header checks](../tests/writer_bounds.py)
- Revisions of existing objects retain their number and generation, including objects moved out of an object stream. Allocate fresh numbers from the previous `/Size`. Preserve applicable trailer entries, including `/Root` and existing `/Info`. Set `/Prev` to the previous primary xref offset and `/Size` to one greater than the highest object number across all revisions.
- Write the new and revised objects outside object streams. When the latest primary xref is a table (including hybrid inputs), append a classic table. The previous table still locates its own companion. When the latest primary xref is a stream, append an xref stream with its own entry. Recompute section-specific keys and offsets. Reject values that cannot fit a classic entry. [ISO 32000-1, §§7.5.4–7.5.8](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=48)
- Use the filename as the new tree key. Encode printable ASCII directly and other supported names as UTF-16BE with a BOM. For a Unicode filename, retain the original in `/UF` and replace each non-ASCII scalar with an underscore in the `/F` fallback. Point both `/EF` entries at the same stream when both names are present. Compare keys by unsigned PDF string bytes after lexical unescaping. A shorter equal prefix sorts first. Reject a key that repeats within the update or already exists with `DuplicateAttachment` and name the file. Maintain non-root `/Limits` and preserve sibling name trees, prior associations and unrelated catalog entries.
- Write all files of an update in one revision. Allocate their streams and Filespecs in request order and append new `/AF` references in that order. Insert the sorted keys in one pass over the name tree, copying each changed node once. Add shared entries, such as the XMP packet and output intent, once. Plan the whole set before reading any content, so an invalid request leaves every content stream at its original position. A set of one file produces the same bytes as `WriteWithAttachment`. [Attachment set checks](../tests/WriterChecks/BatchAttachmentChecks.cs)
- Preserve catalog XMP by default. A caller-supplied complete packet goes into a new `/Type /Metadata`, `/Subtype /XML` stream referenced by the updated catalog. The caller owns the packet’s meaning. Preserve the carrier’s output intents, fonts and page content.
- In both archival modes, give each page with `/Contents` and inherited resources its own `/Resources` entry. Reuse an existing indirect dictionary or allocate one reference for all siblings that inherit the same direct dictionary. Leave local overrides and page content unchanged. [Page resource checks](../tests/ReaderChecks/PageResourceChecks.cs)
- With `PdfWriteOptions.Conversion` the caller supplies either standard metadata or the complete archival XMP, the relationship and the modification time. The writer updates the shared file specifications, preserves existing embedded payloads and reuses an existing PDF/A output intent or ICC profile before embedding the caller’s fallback sRGB profile. Without a reusable profile or a fallback it refuses the update. Validate the result externally.
- Preserve the first byte string of a valid trailer `/ID`. If the ID is absent where optional, derive the first 16 bytes from SHA-256 of the original file. For the updated second ID use the first 16 bytes of SHA-256 over the output from offset zero through the last appended non-xref object, inclusive of its terminating line ending. Reject a malformed ID or a carrier missing a profile-required ID. Use invariant formatting, fixed object order, uncompressed new payloads and only caller-supplied timestamps. Identical inputs and options must yield identical bytes on the same library/runtime build.
- Reject signed inputs for writing, including certification signatures and document timestamps. In each revision check catalog permissions, the AcroForm field tree (including inherited `/FT /Sig` and its value) and page annotations. Each page widget must belong to that revision’s field tree. The first-page and main sections of a linearized file form one revision in this check.
- A declared empty signature field is allowed even with `/SigFlags 1`. Refuse inconsistent flags, the append-only flag, malformed values and unknown bits. Refuse updates when signature status is unclear. `InspectPdfA3Carrier` reports one `DigitallySigned` finding with the writer’s reason after any `Encrypted` finding. Traversal limits still raise `LimitExceeded`. [ISO 32000-1, Table 219](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=440) · [Signature checks](../tests/ReaderChecks/SignatureChecks.cs)
- Earlier revisions remain readable, which rules out deletion and redaction by this writer.
- Append to a linearized input like any other. Its final `startxref` points to the first-page section, so the new section’s `/Prev` is that offset, and `/Size` covers every section. Leave the linearization dictionary untouched. Readers detect the stale `/L`, so the result is a valid PDF that is no longer effectively linearized. PDF/A-3 does not require linearization.

### TrueType carrier repair

`RepairPdfA3Carrier` resolves each eligible font by its original `/BaseFont` and retains that name in `PdfFontEmbeddingResult`. An exact PostScript match takes precedence. On both paths, an existing descriptor name must match the carrier name or the supplied PostScript name.

For a family alias, require a consistent [OpenType family and subfamily pair](https://learn.microsoft.com/en-us/typography/opentype/spec/name) (IDs 1 and 2) in the same English or language-neutral locale and encoding. Typographic names (IDs 16 and 17) must agree when present, including spaces. Compare the carrier family ordinally against the verified family or that family with U+0020 removed ([ISO 32000-1 §9.6.3](https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/PDF32000_2008.pdf#page=265)). Require a real, unambiguous PostScript name (ID 6). Never strip a subset prefix or infer a family from a PostScript suffix.

Accept `Family` for an upright Regular face of weight 400 and `Family,Bold` for an upright Bold face of weight 700. Check [OS/2 selection flags](https://learn.microsoft.com/en-us/typography/opentype/spec/os2#fsselection), `head.macStyle` and the italic angle. Refuse aliases with an italic descriptor flag, nonzero `/ItalicAngle` or conflicting `/FontWeight`. Preserve the [ForceBold rendering flag](https://opensource.adobe.com/dc-acrobat-sdk-docs/standards/pdfstandards/pdf/PDF32000_2008.pdf#page=292) for Bold and refuse it for Regular.

After permission, mapping and advance checks, write the program's PostScript name to both the revised `/BaseFont` and its private descriptor's `/FontName`. Drop unverified family, stretch, x-height and width estimates from an alias descriptor. Every used code must have a verified explicit width. Preserve the original content streams unless the caller permits [width correction](#width-correction).

Resolve each name once and check each font dictionary independently. Compare program bytes against owned snapshots and share a single `/FontFile2` stream for identical bytes. Limit each response to 8 MiB and parsing to 32 MiB, including unsuccessful parses. Bound all resolver responses to 96 MiB to accommodate the PostScript, spaced and compact spellings while limiting repeated comparisons.

#### Simple font encodings

Require an explicit `/WinAnsiEncoding` or `/MacRomanEncoding`, either directly or as the encoding dictionary's `/BaseEncoding`. Preserve the dictionary and apply its `/Differences` only to that font. For example, `[64 /A /B]` maps 64 to A and 65 to B. The next code, 66, retains its base mapping. Each run starts with an integer from 0 to 255 followed by one or more names. Refuse an empty array, repeated assignments and runs past 255.

Check every name, including unused overrides, against the embedded [Adobe Glyph List 2.0](https://github.com/adobe-type-tools/agl-aglfn/blob/4036a9ca80a62f64f9de4f7321a9a045ad0ecfd6/glyphlist.txt). Accept only exact names for single Unicode BMP characters. Page evidence can also interpret literal characters and `uniXXXX` names, which alone cannot establish list membership. [PDF/A-3 rule 6.2.11.6-2](https://github.com/veraPDF/veraPDF-validation-profiles/wiki/PDFA-Parts-2-and-3-rules#rule-62116-2)

For each used code, select a nonzero glyph through the supplied face's Microsoft Unicode (3,1) format 4 `cmap`. Refuse competing (3,1) format 4 subtables. Check the glyph's advance against the PDF width within 0.5 units per 1,000. Only the base encodings use the duplicate space and hyphen positions. For a font with overrides, require any `/ToUnicode` stream to use unambiguous, one-byte source mappings without inheritance. Each mapped code used in text must agree with the encoding. Never choose a glyph from `/ToUnicode`. Rewrite a width only under [width correction](#width-correction).

Through 0.6.5, incorrect names and unsupported encodings both returned `IncompatibleMapping`. Check `NameMismatch` for name or style conflicts and `UnsupportedEncoding` for missing or unsupported encodings, including unverifiable override names. Character mapping and width failures return `IncompatibleMapping` and `IncompatibleMetrics` respectively. [Reader checks](../tests/ReaderChecks/CarrierFontChecks.cs) · [Independent PDF/A, text and raster checks](../tests/repair_conformance.py)

#### Width correction

`CorrectTrueTypeWidths` is a separate permission. Reject it as an argument error without `EmbedTrueTypeFonts`. Without the permission, a used code outside the tolerance returns `IncompatibleMetrics` and the carrier stays unchanged.

Embedding a program under widths it does not have violates [PDF/A-3 rule 6.2.11.5-1](https://github.com/veraPDF/veraPDF-validation-profiles/wiki/PDFA-Parts-2-and-3-rules#rule-62115-1). With the permission, replace the `/Widths` entry of each used code outside the tolerance with the program's advance per 1,000 units, rounded half to even at six decimals. Keep every other entry. Verify each used code on its own and derive no scale factor from other glyphs. Missing or malformed widths, a code outside `/FirstChar` to `/LastChar` and a declared width of 1,000,000,000 or more or with more than 18 decimals still return `IncompatibleMetrics`.

A glyph moves the text position by `((w − Tj / 1000) × Tfs + Tc + Tw) × Th` ([ISO 32000-1 §9.4.4](https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/PDF32000_2008.pdf#page=260)). When a width changes from `w` to `w′`, the `TJ` number `w′ − w` after the glyph restores that displacement for every font size, spacing, scaling and matrix. Compute the number in decimal arithmetic from the declared token and the written width, so the two cancel exactly. For example, a width corrected from 693 to 677 needs `-16`.

Rewrite each text-showing operation that shows a corrected code as `TJ` with that number after each corrected glyph. Keep existing adjustments as written and add separate numbers. Write `'` as `T*` and `TJ`. Write `"` as `Tw`, `Tc`, `T*` and `TJ`. Continue in a second `TJ` after 8,191 array items. Keep all other bytes of the stream. Every glyph keeps its origin, and the text position after each run is unchanged. The advance of a corrected glyph follows the program.

Replace each affected stream under its object number. This covers a page stream, each stream of a `/Contents` array separately, form XObjects, tiling patterns, soft-mask groups and normal annotation appearances. Keep the stream dictionary apart from `/Filter`, `/DecodeParms` and `/DL`. Apply the deterministic Flate encoder when the result is smaller. Count the new bytes against the output limit and keep each replacement within the decoded stream limit.

Correct a font completely or not at all. Return `UnsupportedWidthCorrection` and leave the font dictionary and its content unchanged in these cases:

- A stream is interpreted more than once and its text-showing operations do not use the same fonts at the same offsets each time. Refuse every font the stream draws with.
- The operands of a text-showing operation continue in the next stream of a `/Contents` array, or they differ from the operands the operator defines.
- A Type 3 glyph procedure draws with the font. Inspection interprets a glyph procedure once per font.
- The stream that draws the text declares another role through a `/Type` other than `/XObject` or `/Pattern`, or a `/Subtype` other than `/Form`. Examples are an image and an embedded file.

Refuse every correction in the document when content stays uninterpreted, PDF readers can resolve the selected font differently or the result exceeds a limit:

- A content stream that uses LZW or external data, a form that draws itself, or an XObject stream that is neither an image nor a form.
- An annotation with appearances other than `/N`, or an appearance on an annotation type that PDF/A forbids.
- An unmatched `Q`, or a `Tf`, `gs`, `Do` or `scn` operator whose operands differ from the ones it defines.
- Text shown without a font that the current resources define, or a `gs`, `Do` or `scn` name that they do not define. Some readers search the resources of the enclosing page.
- A glyph procedure of a Type 3 font without `/Resources` that selects a font, graphics state, XObject or pattern by name. The name resolves on the page that shows the glyph (ISO 32000-1, Table 112), and inspection interprets the procedure for the first such page only.
- A corrected carrier that exceeds a [resource limit](#4-resource-limits-and-privacy). Each corrected glyph adds up to two parsed values, and the result must pass inspection under the `MaximumParsedValues` of the open document. Plan the repair again without corrections, so the other repairs still apply. Reuse the resolved programs instead of calling the font resolver again.

Record `CorrectTrueTypeWidths` in `AppliedRepairs` for each corrected font dictionary and for each replaced stream with its first page. List in `WidthCorrectedPages` the pages on which text of the font was repositioned. [Reader checks](../tests/ReaderChecks/CarrierWidthChecks.cs) · [veraPDF controls and raster comparison](../tests/repair_conformance.py)

## 3. Public API

Use `PdfDocumentBuilder` to create a fresh PDF. Register fonts, add pages and draw at explicit coordinates, then call `Finish()` for the complete file bytes. [Page-writing API and examples](PAGE-WRITING.md#document-and-page-operations)

This example opens a caller-owned seekable stream, copies the first attachment if present and writes a new PDF with one added attachment. [Reader API](../src/Blattkern/PdfDocument.cs) · [Writer API](../src/Blattkern/PdfDocument.Write.cs)

~~~csharp
using Blattkern;

using var pdf = PdfDocument.Open(input, leaveOpen: true, cancellationToken: cancellationToken);

IReadOnlyList<PdfAttachment> attachments = pdf.ListAttachments(cancellationToken);
if (attachments.Count > 0)
{
    // Use the handle, never the display name as a filesystem path.
    pdf.CopyAttachmentTo(attachments[0].Handle, destination, cancellationToken);
}

pdf.WriteWithAttachment(
    request: new PdfAttachmentRequest(fileName, mediaType, content, contentLength),
    destination: updatedPdf,
    options: PdfWriteOptions.Default,
    cancellationToken: cancellationToken);
~~~

- **Opening.** Provide path, `ReadOnlyMemory<byte>` and readable, seekable `Stream` overloads. Each represents a complete PDF starting at offset zero. Borrowed memory and stream contents must stay stable until disposal. Operations may change the source stream position. The path overload owns its file handle. The stream overload closes its source on disposal unless `leaveOpen` is set.
- **Discovery.** Return an empty list when no embedded files are present. Each descriptor exposes the document-scoped handle, display name, aliases and discovery flags from §2, plus available MIME type, relationship and declared decoded size. Treat the size as unverified metadata until extraction. Foreign handles are argument errors. Operations after disposal throw `ObjectDisposedException`. Consumers select among matching descriptors before requesting bytes. `ListPageAttachments` returns a `PdfPageAttachments` with the page number and its descriptors for every page. It is a separate method so that callers who do not need page links never pay for the page walk or fail on a damaged page tree. `PdfAttachmentSources.PageAf` appears only in its results.
- **Reading bytes.** `CopyAttachmentTo` writes decoded bytes to a writable destination at its current position. `ReadAttachment(handle, cancellationToken)` returns owned decoded bytes as `ReadOnlyMemory<byte>` that remain valid after document disposal. Both paths enforce the same limits. `TryCopyCatalogXmpTo(destination, cancellationToken)` copies the decoded metadata packet under the same limits and returns false only when absent. An unreadable packet produces a diagnostic.
- **Writing.** `PdfAttachmentRequest` takes a filename, MIME type, readable stream and nonnegative `long contentLength`. The relationship and modification time are optional for ordinary attachments. Consume exactly the declared length from the current cursor, looping on short reads and throwing `EndOfStreamException` on premature EOF. The content may be non-seekable and stays open. `PdfWriteOptions` selects the carrier workflow and accepts an optional complete XMP packet. `WriteWithAttachments` takes a nonempty list of requests under one set of options. Two requests cannot share a content stream.
- **Destinations.** All output streams stay open and must use separate storage from the PDF and attachment inputs. Reject detectable aliases. A whole-PDF destination must be empty and at offset zero on entry. For a non-seekable sink the caller guarantees that condition and the writer tracks emitted bytes. After failure or cancellation a stream may contain a prefix. The file overload writes to a unique temporary sibling, closes it, then publishes it without overwriting an existing file. On failure it cleans up its own temporary file.
- **0.2 additions.** `ListFileSpecifications` also lists specifications without embedded data, and `ReadEmbeddedFile` returns their owned decoded bytes or null. `InspectPdfA3Carrier` returns the header and ordered findings. `ReadInformation` returns the document information fields. `OpenReadOnlyWithEmptyPassword` opens the encryption profile from §1.
- **Page evidence.** `ReadPageEvidence` keeps blank pages, image-only pages and per-page diagnostics distinct. Check `Error` first. On a readable page, `HasUnresolvedGlyphs` reports whether any returned glyph has `HasUnicodeMapping` set to false. These glyphs retain their position, advance and sequence with U+FFFD in place of unresolved text. Examples include an unmapped Identity-H code and an unrecognized glyph name in a simple font. An explicitly mapped U+FFFD or empty string retains its mapping flag. An empty destination in a `bfchar`, a single-code range or a range array consumes a mapping and preserves the glyph’s advance.
- **ToUnicode validation.** By default an invalid UTF-16BE destination in a selected font fails the page with `MalformedPdf`, even for an unused code. With `ReadPageEvidence(allowInvalidToUnicodeText: true)`, an unpaired surrogate makes the entire destination for that code unresolved. Never fall back to the base encoding or `/Differences` for that entry. Decode each destination independently, including successive values in a sequential range. Only codes used on the page affect its completeness. Both modes count all mappings against the same budgets and reject odd or oversized strings, mismatched source widths, reversed ranges, incorrect array lengths, empty multi-code sequential starts and destination overflow. [Page evidence checks](../tests/ReaderChecks/PageEvidenceChecks.cs)
- **Errors.** A typed exception identifies expected PDF failures with a stable code (`MalformedPdf`, `UnsupportedFeature`, `LimitExceeded`, `DuplicateAttachment` or `ProtectedDocument`). I/O failures, caller argument errors and cancellation retain their .NET semantics. Report an offset or object ID when useful. Diagnostics omit attachment contents by default.

## 4. Resource limits and privacy

Treat every PDF and attachment as untrusted. Enforce checked arithmetic, bounded recursion or explicit stacks, bounded caches and a single operation budget across nested work. Count decoded bytes cumulatively, including object streams and xref data, not only the final attachment. Limit source bytes, revision count, object count, tree depth, object-stream expansion and decoded bytes. Check cancellation during long reads and decompression. No JavaScript, external file lookup, URI fetch, or automatic extraction to disk. A bounded, repeatable fuzz run checks on every build that the reader operations fail only with `PdfException`, stay within a time and allocation limit and leave the input bytes of an update unchanged. The run is not guided by coverage and does not replace a longer campaign. [Fuzz scope and results](../fixtures/fuzz/README.md) · [Security policy](../SECURITY.md)

**Resource limits.** Allow 512 MiB per input or output PDF, 64 revisions, 250,000 xref entries examined across sections and 64 levels of nesting. Each parser operation allows 250,000 parsed values and operators by default. `PdfOpenOptions.MaximumParsedValues` sets this count for each operation on one document. Each operation may read up to 512 MiB of encoded stream data and decode up to 256 MiB in total, with a 64 MiB decoded limit per stream. Cap a new attachment at 64 MiB, all new attachments in one update at 256 MiB and a replacement XMP packet at 4 MiB. Count work against the budget even when several references lead to the same data being decoded again. Validate declared counts, lengths and computed ranges before allocating. A sparse `/Size` alone must never trigger allocation proportional to its value.

Preflight declared write sizes, and account for the original prefix, new objects and trailer in the output limit. Enforce limits during copying and decoding as well as during planning. Exceeding a resource ceiling yields `LimitExceeded`. Use synthetic or clearly redistributable fixtures and keep customer invoices out of public tests and benchmarks. The frozen corpus includes a 62,913,801-byte invoice, and the boundary tests cover the decoded-stream and whole-output limits. [Corpus manifest](../benchmarks/corpus/manifest.json) · [Owned extraction checks](../tests/ReaderChecks/OwnedAttachmentChecks.cs) · [Writer boundary checks](../tests/WriterChecks/Program.cs)

## 5. Raitung integration

This section records the completed 0.1 pilot, which routed two verified carriers through an opt-in adapter. Since 0.2, Raitung uses Blattkern for its PDF reader, writer and visible-text extraction. Before the switch, a comparison ran Raitung’s tests against the packed library and compared every public operation with the pinned reference. Raitung’s own build and tests now check each Blattkern version when it updates its package pin, so the comparison tooling was removed. [Comparison tooling at its last commit](https://github.com/dariuszparys/blattkern/tree/5f529506d35a6ca1a9bb72b7b1da8361ca853f6d/integration) · [Raitung’s switch to Blattkern](https://github.com/dariuszparys/raitung/pull/23)

The verified pilot uses **Factur-X 1.09.2 / ZUGFeRD 2.5.2, EN 16931**. Its redistributable German invoice has matching visible PDF and CII XML content. The input is a verified PDF/A-3b carrier at effective PDF 1.7 with an output intent and no existing invoice attachment. The pilot manifest pins the fixture origin, hashes, Raitung commit, validation artefacts and tool versions. [Pilot manifest](../pilot/reports/manifest.json) · [Official joint publication](https://fnfe-mpe.org/factur-x/factur-x_en/) · [Raitung’s profile definitions](https://github.com/dariuszparys/raitung/blob/57fa70272d86f19f01b3017396a59ae2e59af3d8/src/Raitung/CodeLists/InvoiceProfiles.cs)

1. Keep the adapter opt-in. For `HybridPdf.Extract`, trim each tree key, `/UF` and `/F` and compare case-insensitively. Rank `factur-x.xml`, `zugferd-invoice.xml`, then `xrechnung.xml`. For equal rank prefer an AF-associated candidate, then the earliest matching entry in Raitung’s traversal order. Preserve the consumer’s null result for a missing invoice. Before adding an invoice, reject any recognized existing invoice name. The core’s duplicate-key check alone cannot catch these aliases. [Raitung extraction and selection](https://github.com/dariuszparys/raitung/blob/57fa70272d86f19f01b3017396a59ae2e59af3d8/src/Raitung.Pdf/HybridPdf.cs)
2. Read the carrier XMP and let Raitung merge its Factur-X extension schema and properties, preserving unrelated metadata. Supply the complete packet, the XML bytes and an explicit timestamp for `/Params/ModDate`. For this fixture use `factur-x.xml`, `text/xml` and `/Alternative`. Assert XMP `DocumentType=INVOICE`, `DocumentFileName=factur-x.xml`, `Version=1.0` and `ConformanceLevel=EN 16931`. [Raitung hybrid writer](https://github.com/dariuszparys/raitung/blob/57fa70272d86f19f01b3017396a59ae2e59af3d8/src/Raitung.Pdf/Internal/HybridWriter.cs)
3. Validate **both** the carrier and the result with `verapdf --flavour 3b`. Require a completed, compliant report for each. Reopen the result independently, check that the tree and catalog `/AF` point to the same Filespec and that its filename, relationship and MIME type agree with the pilot settings. Compare the extracted XML byte-for-byte with the input and run Raitung’s profile-specific XSD and business-rule validation on those extracted bytes. Retain the reports and input/output hashes. [veraPDF CLI and report fields](https://docs.verapdf.org/cli/validation/)
4. Route only the covered carriers through the adapter after parity tests pass. Raitung retains its existing path for other inputs, its carrier preflight, output-intent handling and PdfPig-based visible-text extraction for `CheckConsistency`. Replacing visible-text extraction requires a separate milestone.

## 6. Benchmark and release gates

These gates decided the 0.1 pilot. The separate 0.2 public-path benchmark was part of the removed comparison tooling. [Comparison tooling at its last commit](https://github.com/dariuszparys/blattkern/tree/5f529506d35a6ca1a9bb72b7b1da8361ca853f6d/integration)

Measure **open + extract one invoice**, **list only**, and **append one attachment** separately. Freeze a corpus covering classic xref, xref/object streams, prior revisions, many pages and large embedded files before timing. Use Raitung commit `57fa70272d86f19f01b3017396a59ae2e59af3d8` with its exact PdfPig pin for the initial baseline. [Raitung package versions](https://github.com/dariuszparys/raitung/blob/57fa70272d86f19f01b3017396a59ae2e59af3d8/Directory.Packages.props)

For extraction, compare `HybridPdf.Extract(byte[])` with a fresh document that selects the same invoice and materializes the same decoded bytes. Verify the payload hash outside the timed interval. Compare `HybridPdf.Create` with the adapter only when both perform equivalent preflight, metadata and output work. Report the core append benchmark separately. Match runtime mode, input and destination strategy for every ratio. Separate file I/O and whole-process startup from in-memory timings.

**Decision threshold.** On the declared extraction corpus, aim for elapsed time and managed allocated bytes each at or below 50% of baseline. Take the median per fixture and the geometric mean of the per-fixture ratios for each metric. If either allocation median is zero, apply the 50% test directly to that byte pair and aggregate the remaining positive pairs. Publish every row, including errors. A missing or incorrect payload invalidates the comparison. Record fixture hashes and sizes, machine/OS/CPU, SDK, runtime mode, exact commits, commands, warm/cold definitions and raw results. Report tail latency only for a suitable measured workload. If correctness passes but the speed target misses, label the package experimental and profile before making performance claims.

The optimized extractor passed both gates on the nine pinned PDFs under Release JIT on macOS arm64. Elapsed time was 30.08% of the pinned baseline and managed allocation on the calling thread was 36.14%, using the geometric means above. The release decision approves the existing opt-in Raitung pilot. [Measured results](../benchmarks/results/2026-12-08-optimized/summary.md) · [Raw samples](../benchmarks/results/2026-12-08-optimized/raw.csv) · [Release decision](../benchmarks/RELEASE-DECISION.md)

### Previous release compatibility

[The compatibility policy](../src/Blattkern/README.md#compatibility-across-releases) covers the public API, errors, resource limits, CLI and PDF results. Package verification compares the candidate with the last stable NuGet release pinned in [Blattkern.csproj](../src/Blattkern/Blattkern.csproj). Run from the repository root with an empty package directory.

```sh
dotnet build Blattkern.slnx -c Release
dotnet pack src/Blattkern -c Release --no-build -o artifacts/package
python3 tests/compatibility.py artifacts/package artifacts/compatibility
```

1. The SDK restores the exact `PackageValidationBaselineVersion` for development only. During pack it checks the candidate's public API against that archive, including parameter names.
2. The [runner](../tests/compatibility.py) checks the published archive's SHA-256 and builds a [small consumer](../tests/Compatibility/Program.cs) once from that local package in an isolated restore. The first run writes a two-page PDF with an associated binary file. The second runs the same consumer on the same input after replacing only `Blattkern.dll` with the packed candidate. The runner checks the consumer hash and each process checks its loaded library, even when both package versions match.
3. Both runs compare attachment registrations, keys, decoded bytes, XMP, glyphs and geometry before and after incremental updates. A separate padded-header PDF has a rotated image page, aliases and two files with the same name. Reading and ordinary appending succeed. Both archival modes refuse it before consuming the new payload or writing output. Synthetic profile and metadata bytes isolate API behavior. The [veraPDF checks](../tests/repair_conformance.py) separately verify conformance.
4. The reports identify each package, library, consumer and input PDF by SHA-256. Results cover error codes, default and custom parser budgets, and cases at and just beyond the page, attachment and XMP limits. [CLI checks](../tests/smoke.py), [writer limits](../tests/writer_bounds.py), [corpus results](../fixtures/corpus/RESULTS.md) and [cross-platform determinism](../tests/reports/README.md) remain separate checks.

CI prints a unified diff on a mismatch and saves both JSON reports in **Blattkern-compatibility**. Review any change against the supported inputs. For an intentional correction, test the specific old and new outcomes, keep the comparison for unaffected cases and explain the impact in `PackageReleaseNotes`. For example, 0.6.4 retained ordinary access to padded-header files while refusing archival updates.

After a stable release reaches NuGet, advance `PackageValidationBaselineVersion` in [Blattkern.csproj](../src/Blattkern/Blattkern.csproj) and `BASELINE_SHA256` in the runner together. Verify the downloaded `.nupkg` with `dotnet nuget verify --all` and compute SHA-256 on that signed archive. Rerun the comparison before accepting the new baseline.

### Acceptance checklist

- [x] **Reader.** Cover table, stream and hybrid xrefs, mixed and repeated revisions, a freed object shadowing an older definition, linearization, compressed Filespecs and all supported predictors. Include nested name trees, aliases, AF-only entries, duplicate display names, escaped and Unicode filenames, and a binary payload containing the literal bytes `endstream`. Verify exact decoded hashes. [Fixture and CLI checks](../tests/smoke.py) · [Discovery and handle checks](../tests/ReaderChecks/Program.cs)
- [x] **Writer.** On every supported fixture layout, including linearized carriers with xref tables and streams, append twice with different keys, checking each input is the exact prefix of its output. Repeating an identical operation on the same input gives the same hash. Verify `/Info`, unrelated name trees, page references and existing or replaced XMP. Require `qpdf --suppress-recovery --check output.pdf` to exit cleanly. List tree keys with `--list-attachments` and compare the hash from `--show-attachment=<key>` with the expected bytes for each old and new tree entry. Inspect catalog-only associations separately. [qpdf and Poppler layout checks](../tests/writer.py) · [Writer API and XMP checks](../tests/WriterChecks/Program.cs) · [qpdf inspection options](https://qpdf.readthedocs.io/en/stable/cli.html#option-show-attachment)
- [x] **Failure handling.** Assert stable diagnostics for conflicting xref entries, stale generations, truncated streams, duplicate keys, unsupported filters and protected inputs. Exercise limits exactly at and one past the boundary, cancellation during copying, short reads and premature EOF. A listing must succeed when only a payload’s filter is unsupported. Test linearized reads and updates, signed versus empty signature fields in the writer and the inspection, and a competing file publisher. Check buffer cleanup and that a failed file operation publishes no partial output. [Reader error cases](../tests/smoke.py) · [Writer history and limits](../tests/writer_bounds.py) · [File publication and cancellation](../tests/WriterChecks/Program.cs)
- [x] **Invoice pilot.** Run the carrier, attachment/XMP and extracted-invoice checks from §5. Archive all reports against the exact fixture hashes. [Carrier veraPDF report](../pilot/reports/verapdf-carrier.xml) · [Result veraPDF report](../pilot/reports/verapdf-invoice.xml) · [Invoice validation](../pilot/reports/invoice-validation.json) · [Fixture and report hashes](../pilot/reports/manifest.json)
- [x] **Deployment.** Pack the `net10.0` library with `IsAotCompatible=true` and inspect the NuGet dependency list. Build the smoke CLI from that package with `PublishAot=true`. Fail on trimming or AOT warnings in the library and consumer. Extract a golden payload, append another attachment, reopen and verify both hashes in JIT and Native AOT. The original reports cover macOS arm64 on Apple silicon and Linux x64 under emulation. CI packs on Windows x64 and verifies the same archive on Windows x64, Linux x64 and macOS arm64. [CI workflow](../.github/workflows/ci.yml) · [Package verification script](../tests/package-consumer.py) · [macOS report](../benchmarks/results/2026-12-08-optimized/package-osx-arm64.json) · [Linux report](../benchmarks/results/2026-12-08-optimized/package-linux-x64.json) · [Runner details](../tests/reports/README.md)
- [x] **Release decision.** Record the benchmark report, feature matrix and unsupported cases in this repository. Passing benchmarks cannot waive a correctness gate. [Measurements](../benchmarks/results/2026-12-08-optimized/summary.md) · [Verified scope and unsupported cases](../benchmarks/RELEASE-DECISION.md#scope-of-the-prerelease)
- [x] **Public release.** The first public NuGet package was `0.2.0-alpha.1`. The pilot report links the corpus, raw results, reproduction commands and supported-feature matrix. [Published package](https://www.nuget.org/packages/Blattkern/0.2.0-alpha.1) · [Pilot report](../benchmarks/RELEASE-DECISION.md)

## 7. Implementation milestones

| Completed step | Outcome | Evidence |
| --- | --- | --- |
| 1. Vertical slice | The Native AOT CLI extracts the golden XML from a classic-xref PDF. The pinned Raitung run establishes the original baseline. | [Classic fixture](../fixtures/classic-invoice.pdf) · [Expected SHA-256](../fixtures/factur-x.xml.sha256) · [Baseline samples](../benchmarks/raitung-classic.csv) |
| 2. Reader coverage | Xref streams, hybrid references, compressed objects, revisions and bounded name-tree/AF discovery are covered. | [Generated fixtures](../fixtures/reader_cases.py) · [Extraction and error checks](../tests/smoke.py) · [Discovery checks](../tests/ReaderChecks/Program.cs) |
| 3. Incremental writer | Appends preserve the original prefix. Independent readers checked repeated writes across 22 fixture layouts. | [Layout checks](../tests/writer.py) · [Recorded verification](../benchmarks/RELEASE-DECISION.md#scope-of-the-prerelease) |
| 4. Consumer pilot | The pinned Factur-X invoice completed the PDF/A-3b and invoice-validation round trip. Package consumers passed JIT and Native AOT checks on both recorded targets. | [Pilot reports and reproduction](../pilot/README.md) · [macOS package report](../benchmarks/results/2026-12-08-optimized/package-osx-arm64.json) · [Linux package report](../benchmarks/results/2026-12-08-optimized/package-linux-x64.json) |
| 5. Release decision | Allocation profiling led to an optimized extractor that met both corpus targets. The decision retains the opt-in prerelease and existing pilot scope. | [Initial measurements](../benchmarks/results/2026-12-08/summary.md) · [Optimized measurements](../benchmarks/results/2026-12-08-optimized/summary.md) · [Release decision](../benchmarks/RELEASE-DECISION.md) |
| 6. Raitung backend | Blattkern 0.2 replaced Raitung’s PDF implementation. Raitung’s tests passed against the packed library, and the comparison recorded the deliberate refusals. | [Comparison tooling at its last commit](https://github.com/dariuszparys/blattkern/tree/5f529506d35a6ca1a9bb72b7b1da8361ca853f6d/integration) · [Raitung’s switch to Blattkern](https://github.com/dariuszparys/raitung/pull/23) |

The first issue also established the CLI’s distinct failure outcomes for a missing attachment and a truncated PDF. Both cases remain in the smoke suite. [Empty fixture](../fixtures/no-attachment.pdf) · [Truncated fixture](../fixtures/truncated.pdf) · [CLI checks](../tests/smoke.py)

<a name="planned-page-writing"></a>

### Page writing in 0.4.0

The 0.4.0 writer starts from an empty document. The handoff fixture uses it to create the visible pages of an invoice and passes the PDF to Raitung.Pdf 1.2.0 for its archival attachment update. [Public API contract and two-page example](PAGE-WRITING.md) · [Page-writer acceptance criteria](https://github.com/dariuszparys/blattkern/issues/11)

| Milestone | Work and completion evidence |
| --- | --- |
| Define the contract | Agree on the public calls, geometry, font metrics, text diagnostics and resource limits. [Contract #12](https://github.com/dariuszparys/blattkern/issues/12) |
| Create pages and load fonts | The writer draws ruled pages and measures strings using the horizontal metrics of an embeddable static TrueType font. [Page serialization #13](https://github.com/dariuszparys/blattkern/issues/13) · [Font loading #14](https://github.com/dariuszparys/blattkern/issues/14) |
| Draw searchable text | The writer draws runs at a supplied baseline with the measured advance. Embedded fonts preserve distinct characters that share a glyph outline. [Text drawing #15](https://github.com/dariuszparys/blattkern/issues/15) |
| Qualify the package | The package workflow checks extraction, placement and raster output, and compares packed JIT/AOT writer output across three platforms. The Raitung handoff checks carrier preflight, exact XML recovery, visible invoice fields, PDF/A-3b and Mustang invoice validation. [Independent page checks](PAGE-WRITING.md#verify-the-two-page-fixture) · [Package matrix](../.github/workflows/ci.yml) · [Released Raitung handoff](PAGE-WRITING.md#verify-the-released-raitung-handoff) |

## References

- [ISO 32000-2 and corrections](https://pdfa.org/resource/iso-32000-2/), with PDF 1.7 behavior governed by ISO 32000-1. Verify the supported feature matrix against the normative editions and relevant errata.
- [ISO 19005-3: PDF/A-3](https://www.iso.org/standard/57229.html) and [veraPDF validation rules](https://docs.verapdf.org/validation/).
- [Microsoft Native AOT guidance](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/) and [Raitung](https://github.com/dariuszparys/raitung).
- Implementation references: [hayro-syntax](https://docs.rs/hayro-syntax/latest/hayro_syntax/) for reader design, [lopdf](https://docs.rs/lopdf/latest/lopdf/) for object/index models, and [LibPDF](https://github.com/LibPDF-js/core) for incremental edits. Prefer an original C# implementation. Review file-level licenses and retain required notices before copying code or importing fixtures. These projects are references, not runtime dependencies.
