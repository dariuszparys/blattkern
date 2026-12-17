# Reader corpus

This corpus holds 32 PDFs written by independent producers, including pdfTeX, LibreOffice, Skia, WeasyPrint, Ghostscript, Qt, ImageMagick, ReportLab, FPDF2, pypdf, PyMuPDF, qpdf, Mustang and the veraPDF test builder. It shows how the reader behaves on files that Blattkern did not generate. The synthetic fixtures in the parent directory cover the structural edge cases. [Corpus manifest](manifest.json) · [Published results](RESULTS.md)

## Results

Of the 32 fixtures, 23 pass every reader operation and 7 return only documented refusals. The other 2 produce an unexpected result. [Results by fixture and operation](RESULTS.md)

Each unexpected result is a `MalformedPdf` error for a file that qpdf and pypdf read. The results are published as observed. The manifest keeps the independent expectation.

| Fixture | Operation | Cause |
| --- | --- | --- |
| `pypdf-attachment` | `ListAttachments` | The name tree stores the file specification as a direct dictionary. `ListAttachments` requires an indirect reference. `ListFileSpecifications` and `ReadEmbeddedFile` return the file. |
| `weasyprint-arabic` | `ReadPageEvidence` | The ToUnicode CMap maps five codes to an empty string. The reader fails the page with a diagnostic. |

With recovery disabled, qpdf 12.4.3 reads `pymupdf-xmp` cleanly. It warns that the xref stream’s own entry is missing in both `verapdf-a4e-five-files` and `verapdf-a4f-two-files`. Blattkern uses the exact section pointer for the omitted final row. Both sets of payload hashes match the manifest. The ordinary writer can append to these PDF 2.0 files. The PDF/A-3 writer still requires a PDF 1.x header.

## Reproduce the results

Use the .NET 10 SDK. From the repository root, build the solution and run the corpus check.

```sh
dotnet build Blattkern.slnx -c Release
dotnet run --project tests/CorpusChecks -c Release --no-build -- fixtures/corpus
```

The check opens each fixture from a path, from memory and from a stream, and runs the operations in the following table. It then compares the generated report with `RESULTS.md` and exits with code 1 when they differ. CI runs the same command on Windows and Linux.

| Column in the results | Reader operations | Expectation |
| --- | --- | --- |
| Open | `PdfDocument.Open` | The file opens. |
| Attachments | `ListAttachments`, `ReadAttachment`, `CopyAttachmentTo` | Order, display name, media type, relationship, declared size, byte length and SHA-256 of each payload |
| File specifications | `ListFileSpecifications`, `ReadEmbeddedFile` | Display name, relationship and payload SHA-256 |
| XMP | `TryCopyCatalogXmpTo` | Byte length and SHA-256 of the catalog packet, or no packet |
| Information | `ReadInformation` | Title, author, subject, keywords, creator and producer |
| Pages | `ReadPageEvidence` | Page count, no page diagnostics, and the glyphs of selected pages spell a known phrase |
| Inspection | `InspectPdfA3Carrier` | Inspection completes or returns a documented refusal. The finding kinds are listed as observations. |
| Inputs | `PdfDocument.Open` from memory and from a stream | Every operation gives the same outcome as from a path. |
| Empty password | `OpenReadOnlyWithEmptyPassword` | Runs for the two encrypted fixtures, which are outside the supported profile. |

A change in reader behavior changes the report. Review the difference, then write the new report:

```sh
dotnet run --project tests/CorpusChecks -c Release --no-build -- fixtures/corpus --write
```

## Expected results

The expected results come from qpdf and pypdf, not from Blattkern. They were recorded with pikepdf 10.18.4 (qpdf 12.4.2) and pypdf 7.3.1 before the reader ran on the corpus. pikepdf supplies the page count, the information fields, the XMP packet and the attachment list with payload hashes. Each expected phrase is a substring of the page text that pypdf extracts, compared without white space.

The verifier walks the EmbeddedFiles name tree in stored order, then the catalog `/AF` array. Multiple references to the same indirect file specification count once. When a specification has no embedded payload, the verifier also records the full ordered `fileSpecifications` list and sets that specification's `sha256` to null.

A refusal counts as documented only when the manifest names the error code and quotes the documentation that announces it. Two encrypted PDFs and one PDF that starts 656 bytes into the file are refused at open.

Four other files remain readable but fail PDF/A-3 inspection. The pinned veraPDF 3b profile confirms clause 6.1.7.1 test 1 on `qpdf-attach-example`, `qpdf-duplicate-names` and `qpdf-unicode-filename` because stream lengths include the final line ending. In `reportlab-inline-image` there is no line ending before `endstream` (test 2). The manifest retains all original reading and extraction expectations.

To recompute the expectations, install both tools and run the verification script from the repository root. The script prints each value that differs from the manifest.

```sh
python3 -m venv /tmp/blattkern-corpus-tools
/tmp/blattkern-corpus-tools/bin/python -m pip install pikepdf==10.18.4 pypdf==7.3.1 cryptography
/tmp/blattkern-corpus-tools/bin/python fixtures/corpus/verify.py expectations
```

## Provenance and redistribution terms

Every file is an unmodified copy of a file in a public repository, pinned to a commit. The manifest records the upstream path, byte length and SHA-256 of each file, and the producer with the evidence for it. The invoices from Mustang name fictitious parties. The corpus contains no customer documents.

| Source and pinned commit | Fixtures | Terms | Attribution |
| --- | --- | --- | --- |
| [py-pdf/sample-files](https://github.com/py-pdf/sample-files/tree/ef81aaf7595f8662f063375a9cd5cb6671ffb295) | 16: `pdftex-*`, `libreoffice-*`, `imagemagick-lzw`, `reportlab-inline-image`, `skia-google-docs`, `weasyprint-arabic`, `ghostscript-pdfa`, `qt-wkhtmltopdf`, `fpdf2-annotations`, `pypdf-attachment`, `pypdf2-overlay`, `pymupdf-xmp`, `script-tagged-2.0` | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/). The repository README places every PDF under this license. | py-pdf sample-files contributors |
| [pdf-association/pdf20examples](https://github.com/pdf-association/pdf20examples/tree/c20f2c17bfcc4baab7cfe62e70fae64caf14d5fa) | 4: `pdfa-*` | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/), stated in the repository's `LICENSE.md` | PDF Association |
| [veraPDF/veraPDF-corpus](https://github.com/veraPDF/veraPDF-corpus/tree/bb75f4f0073d9350dfd058c0162a367e6fadf25e) | 5: `verapdf-*` | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), stated in the repository README | veraPDF Consortium |
| [ZUGFeRD/mustangproject](https://github.com/ZUGFeRD/mustangproject/tree/9728e23956a93bf312dfde66aaded2cd415c6484) | 2: `mustang-*` | [Apache-2.0](../../LICENSE). The files are the project's own test resources. | Mustangproject, Copyright 2014 Jochen Staerk |
| [qpdf/qpdf](https://github.com/qpdf/qpdf/tree/ef1d5e746fff340928cbc8ee4dffe82074abbbc7) | 5: `qpdf-*` | [Apache-2.0](../../LICENSE). The files belong to the qpdf test suite and examples. | qpdf is copyright (c) 2005-2021 Jay Berkenbilt, 2022-2026 Jay Berkenbilt and Manfred Holger |

The py-pdf collection credits Sebastian Krause for `reportlab-inline-image`. [Upstream fixture credit](https://github.com/py-pdf/sample-files/blob/ef81aaf7595f8662f063375a9cd5cb6671ffb295/008-reportlab-inline-image/README.md)

The qpdf collection includes `qpdf-encrypted-attachments`, which Adobe Acrobat XI encrypted. [Upstream encryption test](https://github.com/qpdf/qpdf/blob/ef1d5e746fff340928cbc8ee4dffe82074abbbc7/qpdf/qtest/encryption.test#L20-L28)

These terms apply to the files in `files/` only. The Blattkern NuGet package does not include them. Samples whose terms could not be established for the individual file, such as copies of the FeRD and FNFE invoice examples in other repositories, were left out.

To confirm that the checked-in files still equal their pinned upstream copies, run the following command. It downloads each file from GitHub and compares the SHA-256. Without `sources`, the script checks the local files against the manifest and needs no network.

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
5. Run the corpus check with `--write` and review the new rows in `RESULTS.md`.
