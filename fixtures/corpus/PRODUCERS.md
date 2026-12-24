# Reproduce the producer cases

The [manifest](manifest.json) pins the input bytes for every checked-in file. The four Poppler and LibTIFF outputs use only a blank Blattkern test page and a grayscale ramp. The PDFBox output has blank pages and three short text files. Four small structural controls isolate individual parser rules. These nine files and the generator are original test material under the repository’s [Apache-2.0 license](../../LICENSE). No printer driver, proprietary library, customer document or proprietary sample PDF is included.

## Poppler and LibTIFF

Run from the root with Poppler 26.12.0, LibTIFF 4.7.2 and Pillow 13.0.0. The independent Python reader versions are in the [verification instructions](README.md#expected-results).

```sh
python3 fixtures/corpus/producers.py artifacts/producer-check
python3 fixtures/corpus/verify.py describe artifacts/producer-check/*.pdf
python3 fixtures/corpus/verify.py tools
```

[producers.py](producers.py) passes [no-attachment.pdf](../no-attachment.pdf) to `pdfseparate` once and to `pdfunite` twice in a single invocation. It writes the bytes 0 through 255 as a 16 × 16 grayscale TIFF at 72 dpi, then runs `tiff2pdf -n` with `-d` and `-z`. The PDFs in the repository are the unedited outputs. New runs can produce different trailer IDs. Compare the structure and decoded facts when regenerating. The default `verify.py` command compares checked-in file hashes and regenerates the four synthetic controls byte for byte.

| File | Expected structure and observations |
| --- | --- |
| `poppler-split-1` | One blank page, subsections `0 1` and `5 3`, object zero points to omitted slot 1, `/Size 8`. qpdf reads cleanly. [#57](https://github.com/dariuszparys/blattkern/issues/57) first reported this layout with Poppler 26.07.0. |
| `poppler-unite-size` | Two blank pages in the independent readers. qpdf warns about `/Size 4` with highest object 5. Blattkern rejects this negative control at open. |
| `libtiff-plain`, `libtiff-flate` | PDF 1.1 and 1.2 respectively, each with a space before LF in the header. One page and one image each. The effective version is too low for ordinary attachments. [#53](https://github.com/dariuszparys/blattkern/issues/53) |
| `control-object-stream-gap` | A CRLF follows the offset pairs at `/First`. The first pair’s relative offset is 2. One blank page. |
| `control-table-lf` | Every in-use row points to the LF before its object number. One blank page. pypdf 7.3.1 in strict mode logs extra whitespace. |
| `control-xref-self-lf` | One blank page. The xref stream’s type 1 self-row points to byte 208 (LF). `startxref` points exactly to byte 209 (object 4). [Offset checks](../../tests/ReaderChecks/OffsetChecks.cs) reject a wrong object number or generation and a displaced section pointer. |
| `control-flate-contents` | A one-pixel Flate image and a second content stream with the text “left EI right”. One image, no extra operators. [#61](https://github.com/dariuszparys/blattkern/issues/61) |

## Apache PDFBox 3.0.8

`pdfbox-page-files` checks links from pages to files in a PDF written by an independent library. Page 1 refers to `flow.csv` and `method.txt`, page 2 to no file and page 3 to `pressure.csv` and `method.txt`. Only `method.txt` is also in the EmbeddedFiles name tree. PDFBox stores the pages and file specifications in an object stream.

Save the program as `PageFiles.java` next to `pdfbox-app-3.0.8.jar` from the [PDFBox archive](https://archive.apache.org/dist/pdfbox/3.0.8/) and run it with Java 21. PDFBox is available under the Apache License 2.0 and is not part of this repository. New runs differ in the trailer ID.

```sh
java -cp pdfbox-app-3.0.8.jar PageFiles.java pdfbox-page-files.pdf
```

```java
import java.io.ByteArrayInputStream;
import java.nio.charset.StandardCharsets;
import java.util.Map;
import org.apache.pdfbox.cos.COSArray;
import org.apache.pdfbox.cos.COSName;
import org.apache.pdfbox.pdmodel.PDDocument;
import org.apache.pdfbox.pdmodel.PDDocumentNameDictionary;
import org.apache.pdfbox.pdmodel.PDEmbeddedFilesNameTreeNode;
import org.apache.pdfbox.pdmodel.PDPage;
import org.apache.pdfbox.pdmodel.PDResources;
import org.apache.pdfbox.pdmodel.common.filespecification.PDComplexFileSpecification;
import org.apache.pdfbox.pdmodel.common.filespecification.PDEmbeddedFile;

public class PageFiles {
    static PDComplexFileSpecification file(PDDocument pdf, String name, String type, String text) throws Exception {
        byte[] bytes = text.getBytes(StandardCharsets.US_ASCII);
        var embedded = new PDEmbeddedFile(pdf, new ByteArrayInputStream(bytes));
        embedded.setSubtype(type);
        embedded.setSize(bytes.length);
        var spec = new PDComplexFileSpecification();
        spec.setFile(name);
        spec.setFileUnicode(name);
        spec.setEmbeddedFile(embedded);
        spec.setEmbeddedFileUnicode(embedded);
        spec.getCOSObject().setName("AFRelationship", "Data");
        return spec;
    }

    // PDFBox has no page method for associated files, so set the entry on the page dictionary.
    static void link(PDPage page, PDComplexFileSpecification... files) {
        var array = new COSArray();
        for (var file : files) array.add(file);
        page.getCOSObject().setItem(COSName.getPDFName("AF"), array);
    }

    public static void main(String[] args) throws Exception {
        try (var pdf = new PDDocument()) {
            var flow = file(pdf, "flow.csv", "text/csv", "time,flow\n0,1.000\n");
            var pressure = file(pdf, "pressure.csv", "text/csv", "time,pressure\n0,2.500\n");
            var method = file(pdf, "method.txt", "text/plain", "Synthetic method.\n");
            for (int i = 0; i < 3; i++) {
                var page = new PDPage();
                page.setResources(new PDResources());
                pdf.addPage(page);
            }
            link(pdf.getPage(0), flow, method);
            link(pdf.getPage(2), pressure, method);

            var tree = new PDEmbeddedFilesNameTreeNode();
            tree.setNames(Map.of("method.txt", method));
            var names = new PDDocumentNameDictionary(pdf.getDocumentCatalog());
            names.setEmbeddedFiles(tree);
            pdf.getDocumentCatalog().setNames(names);
            pdf.save(args[0]);
        }
    }
}
```

## Local producer recipes

The two recipes below reproduce producer behavior locally. Their outputs are outside the 41-file report. Use the vendor’s software under its own terms. Keep generated files local as they can include machine, user or driver metadata. The committed controls contain only synthetic PDF objects.

## FreeSpire.PDF 12.4.0

On Windows with the .NET 10 SDK and the [FreeSpire.PDF 12.4.0 package](https://www.nuget.org/packages/FreeSpire.PDF/12.4.0), create a disposable console project outside the solution. Run the following in PowerShell from the repository root.

```powershell
dotnet new console -o artifacts/SpireProbe
dotnet add artifacts/SpireProbe package FreeSpire.PDF --version 12.4.0
@'
var pdf = new Spire.Pdf.PdfDocument();
pdf.Pages.Add();
pdf.SaveToFile("artifacts/spire-blank.pdf");
pdf.Close();
'@ | Set-Content artifacts/SpireProbe/Program.cs
dotnet run --project artifacts/SpireProbe
qpdf --suppress-recovery --check artifacts/spire-blank.pdf
python fixtures/corpus/verify.py describe artifacts/spire-blank.pdf
```

The [producer report](https://github.com/dariuszparys/blattkern/issues/48) records one blank page and clean reads with qpdf 12.4.2 and strict pypdf 7.3.1. Check the first relative offset in each decoded object stream with the Python environment used for the manifest.

```python
import pikepdf

with pikepdf.open("artifacts/spire-blank.pdf", attempt_recovery=False) as pdf:
    streams = [obj for obj in pdf.objects if isinstance(obj, pikepdf.Stream) and obj.get("/Type") == "/ObjStm"]
    assert len(pdf.pages) == 1 and streams
    for obj in streams:
        data, first = obj.read_bytes(), int(obj.First)
        assert data[:first].split()[1] == b"2" and data[first:first + 2] == b"\r\n"
```

## Microsoft Print to PDF on Windows 11

The [original report](https://github.com/dariuszparys/blattkern/issues/49) identifies Windows 11 and producer `Microsoft: Print To PDF`. It does not record the driver build. Record the Windows build and driver version alongside a new run. Use Windows PowerShell with Microsoft Print to PDF installed. This sends one synthetic page only to the named virtual printer.

```powershell
Get-CimInstance Win32_OperatingSystem | Select-Object Version, BuildNumber
Get-PrinterDriver -Name 'Microsoft Print To PDF' | Select-Object Name, DriverVersion
Add-Type -AssemblyName System.Drawing
$doc = [System.Drawing.Printing.PrintDocument]::new()
try {
    $doc.PrinterSettings.PrinterName = 'Microsoft Print to PDF'
    if (!$doc.PrinterSettings.IsValid) { throw 'Microsoft Print to PDF is unavailable' }
    $doc.PrinterSettings.PrintToFile = $true
    $doc.PrinterSettings.PrintFileName = Join-Path (Get-Location) 'artifacts/printer.pdf'
    $doc.DocumentName = 'Synthetic page'
    $doc.add_PrintPage({
        param($sender, $page)
        $page.Graphics.DrawRectangle([System.Drawing.Pens]::Black, 72, 72, 144, 72)
        $page.HasMorePages = $false
    })
    $doc.Print()
} finally {
    $doc.Dispose()
}
qpdf --suppress-recovery --check artifacts/printer.pdf
python fixtures/corpus/verify.py describe artifacts/printer.pdf
```

Expect one page, no attachments and no text for this rectangle. Inspect the indexed bytes before attributing the result to this layout. A driver that emits exact offsets exercises a different case. The reported driver produced a clean qpdf 12.4.2 check, a whitespace warning in strict pypdf 7.3.1 and no binary header marker. That last property can prevent binary and archival updates.

```python
from pathlib import Path
import re

data = Path("artifacts/printer.pdf").read_bytes()
offset = int(data.rsplit(b"startxref", 1)[1].split()[0])
assert data[offset:].startswith(b"xref")
rows = re.findall(rb"(?m)^(\d{10}) \d{5} n", data[offset:])
assert rows and all(re.match(rb"\n\d+ \d+ obj", data[int(row):]) for row in rows)
```
