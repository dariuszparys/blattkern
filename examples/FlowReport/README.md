# Archive a flow test and recover the measurements

[FlowReport.cs](FlowReport.cs) computes **1.000 L/min** from three synthetic runs. The total volume is 1,500 mL over 90 seconds. Divide by 90, multiply by 60 and divide by 1,000 to check the result against the table on the page.

Run from the repository root with the .NET 10 SDK. The project references the local library. After restore, creating and reopening the files works offline. The separate validation commands use the [veraPDF CLI](https://docs.verapdf.org/cli/). Choose a fresh output directory for each run.

```sh
dotnet restore examples/FlowReport
dotnet run --project examples/FlowReport -c Release --no-restore -- create artifacts/flow
verapdf --flavour 3b --format text artifacts/flow/data.pdf
```

1. `Finish()` produces **pages.pdf**, an ordinary PDF 1.7 with searchable text and an embedded Lato subset.
2. `create` opens those bytes and prepares **data.pdf**. It sets `Conversion.Metadata` to generate standard XMP from values, supplies an sRGB output profile and associates `flow.csv` as `text/csv` with role `Data`. The conversion inspects the pages. The example reopens the result and checks the XMP and recovered bytes.
3. **Wait for a PASS on data.pdf.** The next command uses `IsPdfA3` to register a file on a PDF/A-3 document you have already validated. That flag skips conversion and assumes the document conforms.

```sh
dotnet run --project examples/FlowReport -c Release --no-build -- append artifacts/flow
verapdf --flavour 3b --format text artifacts/flow/report.pdf
```

The append adds `method.txt` as `text/plain` with role `Supplement` in a new revision. Both files have explicit modification times. **report.pdf** starts with all the bytes of **data.pdf**. The example reopens it, checks the original XMP, finds each attachment by name, verifies both registrations and roles, and compares each extracted payload byte for byte with the corresponding input. Check the second PASS before distributing the report.

## Attach both files at once

When both files are ready before you convert the pages, `complete` attaches them in one update and writes **complete.pdf**. It needs one validation instead of two.

```sh
dotnet run --project examples/FlowReport -c Release --no-build -- complete artifacts/flow
verapdf --flavour 3b --format text artifacts/flow/complete.pdf
```

## Independent checks

After `dotnet build Blattkern.slnx -c Release`, run `python3 tests/report_conformance.py artifacts/report-checks` with Docker, qpdf and Poppler. This runs the example in a fresh directory, checks all three reports against the original text and rendered page, and compares the embedded files and colour profile with the inputs. The pinned veraPDF container checks each report. A copy with only the XMP part number changed to 2 must fail [rule 6.6.4-2](https://github.com/veraPDF/veraPDF-validation-profiles/wiki/PDFA-Parts-2-and-3-rules#rule-664-2). Each XML report records the SHA-256 of the PDF in its input filename.

## Inputs

All paths below are relative to the repository root. No installed fonts or colour profiles are used.

| Input | Source and licence | SHA-256 |
| --- | --- | --- |
| `fixtures/fonts/Lato-Regular.ttf` | [Lato from Google Fonts](../../fixtures/fonts/README.md), [SIL OFL 1.1](../../fixtures/fonts/OFL.txt) | `d636e4683231f931eda222d588e944d082bfd3bdba02f928bee461c0f185b251` |
| `fixtures/report/sRGB-v2-magic.icc` | [Compact ICC Profiles, unmodified](https://github.com/saucecontrol/Compact-ICC-Profiles/blob/abb1b6f48570b4eb0fabd8566e517dca07e617d4/profiles/sRGB-v2-magic.icc), [CC0](https://github.com/saucecontrol/Compact-ICC-Profiles/tree/abb1b6f48570b4eb0fabd8566e517dca07e617d4) | `af4efe28f6d311799865f325ba39184a2e978b113ca74124d60af7de22b105f4` |
| [flow.csv](../../fixtures/report/flow.csv) | Synthetic measurements for this example, [Apache-2.0](../../LICENSE) | `d114598b02c3e2ac2d243681d506212ebde52bc5d2570793e4169c719f127477` |
| [method.txt](../../fixtures/report/method.txt) | Test procedure for this example, [Apache-2.0](../../LICENSE) | `d799402aace349eab12d59d9dc4e97cb01cbdb913426023b1401c1d8a0db1b2b` |
