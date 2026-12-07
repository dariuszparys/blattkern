# Raitung Factur-X pilot

The pilot embeds a German EN 16931 invoice using Factur-X 1.09.2 / ZUGFeRD 2.5.2. The carrier and result each pass veraPDF 1.30.2’s PDF/A-3b profile. Raitung validates the 4,963 extracted XML bytes against the EN 16931 XSD and completes the FeRD 1.09.2 business rules with zero findings. Its visible-text check finds all eight fields present in the sample. [Input carrier](fixtures/carrier.pdf) · [Output invoice](reports/invoice.pdf) · [XML validation](reports/invoice-validation.json) · [Manifest and hashes](reports/manifest.json)

The adapter defaults to Raitung. Its opt-in write route accepts the verified carrier, its matching XML and fixed timestamp with the EN 16931 defaults. Raitung runs its carrier preflight and merges the Factur-X block into the existing XMP. Blattkern appends the XML and merged metadata. The pilot builds Raitung’s internal XMP merger directly from the pinned source export. The opt-in reader covers the two verified PDF hashes. All other PDFs use Raitung’s existing path. The selection parity checks call the candidate reader directly for historical filename ranking, catalog association priority and first matching name-tree entry. [Adapter](RaitungPilot.cs) · [Round-trip checks](Program.cs)

## Reproduce the checks

Use the .NET 10 SDK, Git, Bash, Docker with Linux amd64 image support, and Python with pikepdf 9.11.0. From the repository root, run the following. An existing Raitung checkout containing the pinned commit also works.

```sh
git clone https://github.com/dariuszparys/raitung.git /tmp/raitung-pilot-source
python3 -m venv /tmp/blattkern-pilot-tools
/tmp/blattkern-pilot-tools/bin/python -m pip install pikepdf==9.11.0
PILOT_PYTHON=/tmp/blattkern-pilot-tools/bin/python bash pilot/run.sh /tmp/raitung-pilot-source
```

The script builds from an isolated export of Raitung commit `57fa70272d86f19f01b3017396a59ae2e59af3d8` with its exact PdfPig dependency. It parses the actual veraPDF XML verdict for each PDF and compares both reader outputs with the input XML. qpdf opens both PDFs with recovery disabled, verifies that the name tree and catalog refer to the same Filespec, and checks the filenames, MIME type, timestamp, relationship, Factur-X extension schema and all four XMP values. It also checks the carrier title, producer, page references and output profile. New evidence goes into `artifacts/pilot/reports/`. The reports include run-specific durations. [Carrier veraPDF report](reports/verapdf-carrier.xml) · [Result veraPDF report](reports/verapdf-invoice.xml) · [Independent inspection](verify.py)

## Fixture provenance

The synthetic HTML and CII XML come from `spike/pdf/samples` at the pinned Raitung commit. Both describe invoice RE-2026-0001 from Muster Software GmbH to Beispiel AG for ten hours at EUR 100, plus EUR 190 VAT. The December 2026 issue date, payment details and EUR 1,190 total appear on the visible page. The source XML is included verbatim. WeasyPrint 70.0 rendered the carrier using the command below and the upstream Dockerfile. The recorded renderer image ID was `sha256:d4788a874c98bd743cf85f8ddc2057c4477d6cef3142fca713603f473b126a9d`. The checked-in carrier fixes the exact font and PDF bytes for replay. [Original sample](https://github.com/dariuszparys/raitung/tree/57fa70272d86f19f01b3017396a59ae2e59af3d8/spike/pdf/samples) · [Renderer Dockerfile](https://github.com/dariuszparys/raitung/blob/57fa70272d86f19f01b3017396a59ae2e59af3d8/spike/pdf/weasyprint/Dockerfile)

```sh
weasyprint --pdf-variant pdf/a-3b invoice.html carrier.pdf
```

The fixture directory includes Raitung’s Apache-2.0 license and notice and the DejaVu font notices for the embedded subsets. [Apache-2.0](fixtures/Apache-2.0.txt) · [Raitung notice](fixtures/Raitung-NOTICE.txt) · [DejaVu notices](fixtures/DejaVu-NOTICE.txt)
