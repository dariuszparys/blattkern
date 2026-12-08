# Raitung PDF backend

The candidate adapter replaces the PDF implementation inside a **disposable** Raitung checkout at `57fa70272d86f19f01b3017396a59ae2e59af3d8`. Its production projects restore the exact Blattkern NuGet package from a local feed. Raitung's normal checkout restores from nuget.org. PdfPig remains available to the tests for generating carriers and independently reading the output.

| Public operation | Blattkern work | Consumer responsibility |
| --- | --- | --- |
| `HybridPdf.Extract`, `InvoiceValidator.ValidatePdf` | Read the xrefs, file specifications, tree aliases, associations and decoded attachment bytes | Rank the three invoice names, preserve original spelling, validate XML and report findings |
| `HybridPdf.Check` | Read the header, final xref, files, catalog XMP, indexed objects, used page resources and drawing instructions | Combine ordered PDF findings with invoice-name and XMP semantics |
| `HybridPdf.Create` | Inspect the carrier, preserve its original bytes, write the revision, metadata stream, output intent, file specifications and registrations | Choose profile, name, relationship and timestamp, merge XMP and supply the fallback sRGB profile |
| `HybridPdf.CheckConsistency` | Extract the invoice and read positioned Unicode glyphs and images from the same open document | Classify readability, group glyphs into lines, normalize text and compare invoice fields |

## API and supported features

`ListFileSpecifications` enumerates direct and indirect specifications in stored tree order, including ones with missing embedded data. Each descriptor retains tree-key positions, both filenames, and registration flags. `ReadEmbeddedFile` prefers the Unicode stream and returns owned decoded bytes or null for a missing payload. It accepts Flate, ASCIIHex, ASCII85 and LZW, including bounded filter chains. `ListAttachments` and `ReadAttachment` retain the stricter original ordering and decoding contracts.

`InspectPdfA3Carrier` supplies ordered content findings for fonts, colour spaces, output intents, filters, images, forms, annotations, graphics state and actions. `ReadInformation` reads document text and dates. `WriteWithAttachment` with `PdfWriteOptions.Conversion` uses caller-supplied XMP, updates the shared file specifications, preserves existing embedded payloads and reuses an existing output intent or ICC profile when possible. A missing profile requires a fallback. External validation checks the resulting PDF/A file.

`ReadPageEvidence` returns the displayed crop rectangle, rotation, image count, and glyphs in painting order with Unicode, baseline endpoints, point size, rendering mode and orientation. Blank pages, image-only pages and per-page errors are distinct. The reader handles simple fonts and Identity-H CID fonts, including ToUnicode mappings and CID width arrays. Vertical composite fonts, inherited ToUnicode CMaps and unavailable standard-font metrics can yield a per-page unsupported-feature diagnostic. Resource limits and cancellation propagate to the caller.

Raitung's read operations use the opt-in empty-user-password reader. It supports the implemented Standard revision 6 AESV3 profile on a classic single revision, verifies extraction permission and authenticates the permissions dictionary. Preflight on an authenticated document reports encryption first and then inspects its contents. The writer rejects encrypted and signed input. `InspectPdfA3Carrier` reports a signed carrier, or one whose signature status cannot be established, as a `DigitallySigned` finding. The adapter maps it by name to `PdfProblemKind.DigitallySigned`, so `HybridPdf.Check` and `HybridPdf.Create` reject it before writing. The installer adds that member to the pinned checkout, as Raitung's own switch to Blattkern does. A linearized carrier gets an ordinary incremental update, as with the reference writer. The result is no longer linearized, which PDF/A-3 does not require.

## Reproduce the comparison

Use .NET SDK 10.0.403, Python 3.10+, Git and the prerequisites in Raitung's contributing guide. Run the following in a Blattkern checkout. Give the candidate and reference their own clean directories.

```sh
work="$PWD/artifacts/raitung"
mkdir -p "$work/feed"
git clone https://github.com/dariuszparys/raitung.git "$work/reference"
git -C "$work/reference" checkout --detach 57fa70272d86f19f01b3017396a59ae2e59af3d8
git clone "$work/reference" "$work/candidate"
dotnet pack src/Blattkern -c Release -o "$work/feed"
python3 integration/install.py "$work/candidate" "$work/feed/Blattkern.0.2.0-alpha.2.nupkg"
(cd "$work/candidate" && just fetch-test-inputs && just build && just test && just pack && just publish-sample && just conformance)
cp integration/CarrierExportTests.cs "$work/reference/tests/Raitung.Pdf.Tests/"
CARRIER_EXPORT="$work/generated" RAITUNG_PDF_EXPORT_DIR="$work/reference-hybrids" \
  dotnet run --project "$work/reference/tests/Raitung.Pdf.Tests" -c Release -- \
  -class Raitung.Pdf.Tests.CarrierExportTests -class Raitung.Pdf.Tests.ConformanceExportTests
python3 integration/compare.py "$work/reference" "$work/candidate" "$work/parity" \
  --include "$work/generated" --include "$work/reference-hybrids"
python3 integration/benchmark.py "$work/parity"
python3 integration/check-writer.py "$work/candidate/eng/out/pdf/files"
bash integration/profiles/validate.sh "$work/parity/candidate-build/bin/Probe/release" \
  "$work/candidate" "$work/generated/questpdf-simple.pdf" "$work/profiles"
bash pilot/run.sh "$work/reference"
bash benchmarks/run-corpus.sh "$work/reference"
```

To test an existing package, place that archive alone in the feed and skip `dotnet pack`. The comparison verifies its SHA-512 against the NuGet restore graph. Full mode removes the former production reader and writer. The conformance export's unchecked writer for negative probes goes through the same candidate writer. The AOT sample takes its default carrier from a bundled synthetic blank-page fixture. Explicit carriers still pass through the sample's normal argument. The stream adapters cap PDF input at 512 MiB and new attachments at 64 MiB while retaining Raitung's cursor and ownership behavior.

The comparison writes per-file input SHA-256, operation, backend names, expected and actual public results, and difference details to `comparison.tsv`. Successful creates must retain the original prefix, reproduce their own bytes at the fixed timestamp and preserve the input XML on independent reopen. Reference and candidate PDFs may encode equivalent revisions differently. The comparison exits nonzero for an unexpected mismatch. The report retains the deliberate refusals on nine malformed or over-limit fixtures, identified by input, operation and required diagnostic. These rows remain marked as differences. The local reports and downloaded PDFs belong under `artifacts/`.

The frozen benchmark measures the original nine-file reader workload. The separate public-path benchmark measures `HybridPdf.Extract(byte[])` on all 104 public hybrids after extraction parity passes, including routing, opening and decoded-byte allocation. Both use warm Release JIT runs. The integration benchmark reports the geometric mean of per-file median ratios across 15 timed samples per implementation.
