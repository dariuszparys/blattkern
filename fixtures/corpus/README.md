# Reader corpus

The 41 PDFs include 32 upstream examples, five outputs from Poppler, LibTIFF and Apache PDFBox, and four synthetic controls. The controls isolate specific byte layouts, including those from FreeSpire.PDF and Microsoft Print to PDF. [Manifest](manifest.json) · [Results by operation](RESULTS.md) · [Producer versions and reproduction](PRODUCERS.md)

## Results

All three input routes agree on every operation. There are **29 full passes, 12 files with documented refusals and no unexpected results**. All 39 readable files return page evidence without a page diagnostic.

| Stage | Result |
| --- | --- |
| Open | 37 pass. Two encrypted inputs, which open for reading with their passwords, a file with a 656-byte prefix and the inconsistent `pdfunite` trailer are refused. |
| Read attachments, file specifications, metadata and pages | All 39 readable files match the independent expectations. Two of them are encrypted. |
| Inspect for PDF/A-3 | 35 complete. Four have incompatible stream delimiters. |
| Append and reopen | 29 pass. The two encrypted files open only for reading. Seven carriers are older than PDF 1.4, including the four with incompatible delimiters. The interactive form in `pypdf2-overlay` has uncertain signature status. |

The five codes that WeasyPrint maps to empty strings occur six times in the Arabic fixture. All 13 glyphs keep their positions. The mapped text includes “habibi”. The horizontal extents of the two runs match Poppler 26.12.0 `pdftotext -bbox` to 0.001 point. [Glyph checks](../../tests/ReaderChecks/PageEvidenceChecks.cs)

With recovery disabled, qpdf 12.4.3 reads `pymupdf-xmp` cleanly. It warns that the xref stream’s own entry is missing in both `verapdf-a4e-five-files` and `verapdf-a4f-two-files`. Blattkern uses the exact section pointer for the omitted final row. Both sets of payload hashes match the manifest. The ordinary writer can append to these PDF 2.0 files. The PDF/A-3 writer still requires a PDF 1.x header.

All 29 updates with the key `0-test.txt` pass qpdf with recovery disabled. pikepdf confirms the page counts and the metadata and payload hashes of all attachments. In an additional check with `test.txt`, qpdf 12.4.3 warns about key order on both veraPDF updates. The [writer compares PDF string bytes](../../docs/TECHNICAL-SPEC.md#incremental-writer-rules). The ASCII byte for `t` precedes the UTF-16BE byte order mark on each existing key, although the decoded names sort the other way. Both readers extract every old and new payload with matching hashes in this case too. [Round-trip checks](../../tests/ReaderChecks/CrossReferenceChecks.cs)

## Reproduce the results

Use the .NET 10 SDK. From the repository root, build the solution and run the corpus check.

```sh
dotnet build Blattkern.slnx -c Release
dotnet run --project tests/CorpusChecks -c Release --no-build -- fixtures/corpus
```

The check opens each fixture from a path, from memory and from a stream, and runs the operations in the following table. It then compares the generated report with `RESULTS.md` and exits with code 1 when they differ. CI runs the same command on Windows and Linux.

| Column in the results | Operations | Expectation |
| --- | --- | --- |
| Open | `PdfDocument.Open` | The file opens. |
| Password | `OpenReadOnly` | Runs for the two encrypted fixtures. The empty password is refused as incorrect, and the recorded user password opens the file for the other operations. |
| Attachments | `ListAttachments`, `ReadAttachment`, `CopyAttachmentTo` | Order, display name, media type, relationship, declared size, byte length and SHA-256 of each payload |
| File specifications | `ListFileSpecifications`, `ReadEmbeddedFile` | Display name, relationship and payload SHA-256 |
| XMP | `TryCopyCatalogXmpTo` | Byte length and SHA-256 of the catalog packet, or no packet |
| Information | `ReadInformation` | Title, author, subject, keywords, creator and producer |
| Pages | `ReadPageEvidence`, `ListPageAttachments`, `ListFigureAttachments` | Page count, no page diagnostics, selected text and image counts where recorded, the names of the files each page refers to, in order, and the annotations with files. `figures` lists these as `page [left bottom right top] title: files`, taken from `/Rect`, `/Contents` and `/FS` in the output of `qpdf --json` |
| Inspection | `InspectPdfA3Carrier` | Inspection completes or returns a documented refusal. The finding kinds are listed as observations. |
| Append | `WriteWithAttachment`, then reopen | Exact input prefix, new `0-test.txt` payload, original attachments in order with metadata and hashes, unchanged page geometry, glyphs and images |
| Inputs | Opening from memory and from a stream | Every operation matches the path outcome, including the SHA-256 of each successful update. |

A change in reader behavior changes the report. Review the difference, then write the new report:

```sh
dotnet run --project tests/CorpusChecks -c Release --no-build -- fixtures/corpus --write
```

## Expected results

The independent reader expectations use pikepdf 10.18.4 (qpdf 12.4.2) and pypdf 7.3.1. pikepdf supplies the page count, the information fields, the XMP packet, the attachment list with payload hashes and the filenames in each page's `/AF` array. Each expected phrase is a substring of the page text that pypdf extracts, compared without white space.

The verifier walks the EmbeddedFiles name tree in stored order, then the catalog `/AF` array. Multiple references to the same indirect file specification count once. When a specification has no embedded payload, the verifier also records the full ordered `fileSpecifications` list and sets that specification's `sha256` to null.

The independent CLI check uses qpdf 12.4.3 with recovery disabled and the recorded fixture passwords where needed. It checks for a clean exit on 36 inputs and a warning with the recorded reason on five. Two linearized files have hint or ordering warnings. Two xref streams omit their own rows. The last warning covers `pdfunite` reporting `/Size 4` with an entry for object 5. Both independent readers find two pages there. Blattkern deliberately rejects that inconsistent index. The manifest keeps the independent page count and records the refusal separately.

Poppler 26.12.0 `pdfimages -list` supplies the image counts for all eight additions. A refusal counts as documented only when the manifest records the error code and links the relevant rule.

Four files remain readable but fail PDF/A-3 inspection. The pinned veraPDF 3b profile confirms clause 6.1.7.1 test 1 on `qpdf-attach-example`, `qpdf-duplicate-names` and `qpdf-unicode-filename` because stream lengths include the final line ending. In `reportlab-inline-image` there is no line ending before `endstream` (test 2). The manifest retains all original reading and extraction expectations.

To recompute the expectations, put qpdf and Poppler on the path and run the verification script from the repository root. The script prints each value that differs from the manifest.

```sh
python3 -m venv /tmp/blattkern-corpus-tools
/tmp/blattkern-corpus-tools/bin/python -m pip install pikepdf==10.18.4 pypdf==7.3.1 cryptography
/tmp/blattkern-corpus-tools/bin/python fixtures/corpus/verify.py expectations
python3 fixtures/corpus/verify.py tools
/tmp/blattkern-corpus-tools/bin/python fixtures/corpus/verify.py updates src/Blattkern.Cli/bin/Release/net10.0/Blattkern.Cli
```

## Provenance and redistribution terms

The 32 upstream files are unmodified copies pinned to public repository commits. The [nine local examples](PRODUCERS.md) are generated from synthetic inputs. The manifest records the upstream path, byte length and SHA-256 of each file, and the producer with the evidence for it. The invoices from Mustang name fictitious parties. The corpus contains no customer documents.

| Source and pinned commit | Fixtures | Terms | Attribution |
| --- | --- | --- | --- |
| [Blattkern generator](producers.py) | 9 files named `poppler-*`, `libtiff-*`, `pdfbox-*` and `control-*` | [Apache-2.0](../../LICENSE) | Blattkern contributors |
| [py-pdf/sample-files](https://github.com/py-pdf/sample-files/tree/ef81aaf7595f8662f063375a9cd5cb6671ffb295) | 16: `pdftex-*`, `libreoffice-*`, `imagemagick-lzw`, `reportlab-inline-image`, `skia-google-docs`, `weasyprint-arabic`, `ghostscript-pdfa`, `qt-wkhtmltopdf`, `fpdf2-annotations`, `pypdf-attachment`, `pypdf2-overlay`, `pymupdf-xmp`, `script-tagged-2.0` | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/). The repository README places every PDF under this license. | py-pdf sample-files contributors |
| [pdf-association/pdf20examples](https://github.com/pdf-association/pdf20examples/tree/c20f2c17bfcc4baab7cfe62e70fae64caf14d5fa) | 4: `pdfa-*` | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/), stated in the repository's `LICENSE.md` | PDF Association |
| [veraPDF/veraPDF-corpus](https://github.com/veraPDF/veraPDF-corpus/tree/bb75f4f0073d9350dfd058c0162a367e6fadf25e) | 5: `verapdf-*` | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), stated in the repository README | veraPDF Consortium |
| [ZUGFeRD/mustangproject](https://github.com/ZUGFeRD/mustangproject/tree/9728e23956a93bf312dfde66aaded2cd415c6484) | 2: `mustang-*` | [Apache-2.0](../../LICENSE). The files are the project's own test resources. | Mustangproject, Copyright 2014 Jochen Staerk |
| [qpdf/qpdf](https://github.com/qpdf/qpdf/tree/ef1d5e746fff340928cbc8ee4dffe82074abbbc7) | 5: `qpdf-*` | [Apache-2.0](../../LICENSE). The files belong to the qpdf test suite and examples. | qpdf is copyright (c) 2005-2021 Jay Berkenbilt, 2022-2026 Jay Berkenbilt and Manfred Holger |

The py-pdf collection credits Sebastian Krause for `reportlab-inline-image`. [Upstream fixture credit](https://github.com/py-pdf/sample-files/blob/ef81aaf7595f8662f063375a9cd5cb6671ffb295/008-reportlab-inline-image/README.md)

The qpdf collection includes `qpdf-encrypted-attachments`, which Adobe Acrobat XI encrypted. [Upstream encryption test](https://github.com/qpdf/qpdf/blob/ef1d5e746fff340928cbc8ee4dffe82074abbbc7/qpdf/qtest/encryption.test#L20-L28)

These terms apply to the files in `files/` only. The Blattkern NuGet package does not include them. Samples whose terms could not be established for the individual file, such as copies of the FeRD and FNFE invoice examples in other repositories, were left out.

The following command compares the 32 upstream files with their pinned GitHub copies. Without `sources`, the script checks all 41 local files against the manifest and regenerates the four synthetic controls offline.

```sh
python3 fixtures/corpus/verify.py sources
```

## Add a fixture

1. Establish the redistribution terms of the individual file, not only of the repository that hosts it.
2. Copy the unmodified file into `files/` under a name that starts with its producer.
3. Print the independent facts for the file:

   ```sh
   /tmp/blattkern-corpus-tools/bin/python fixtures/corpus/verify.py describe fixtures/corpus/files/NAME.pdf
   ```

   Replace `NAME` with the fixture name.
4. Add an entry to `manifest.json` with the source, upstream path, producer, structure, byte length, SHA-256 and the printed facts as `expected`. Replace `pypdfText` with a `text` entry that maps a page number to a phrase from that page. Add a `refusals` entry only for an error code that the documentation announces.
5. Run the corpus check with `--write` and review the new rows in `RESULTS.md`. Record any qpdf warning and check the independent readings with `verify.py expectations` and `verify.py tools`.
6. Rerun the [default fuzz check](../fuzz/README.md) and refresh its published digest and counts when the seed set changes.
