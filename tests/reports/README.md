# Package-consumer verification

Both runners used .NET SDK 10.0.403 and the same locally packed `net10.0` NuGet archive. Each runner built the CLI source in a fresh project referencing only the package, first as a JIT executable and then with `PublishAot=true`. The checks inspected the archive for runtime dependencies, extracted the golden invoice, appended a binary payload and verified both attachments after reopening. The reports record SHA-256 for the package, input, payloads and resulting PDFs. [macOS arm64](osx-arm64.json) · [Linux x64](linux-x64.json)

The macOS build ran on Apple silicon. The Linux build and execution ran inside an amd64 Ubuntu 24.04 container on Docker Desktop with x64 emulation. The writer layout suite used qpdf 11.9 and Poppler with recovery disabled in qpdf.

To reproduce from the repository root, pack once and use that archive on each target. Each package directory must contain one `.nupkg`.

```sh
dotnet pack src/Blattkern -c Release -o artifacts/packages
dotnet pack src/Blattkern.TrustedLists -c Release -o artifacts/trusted-lists-packages
bash tests/package-consumer.sh artifacts/package-checks/osx-arm64 artifacts/packages artifacts/trusted-lists-packages
```

On an x64 Linux host with the SDK, Native AOT prerequisites, Python, qpdf, Poppler and `file` installed, run the following command. The environment variable also runs the writer layout checks against the published native executable.

```sh
CHECK_WRITER_LAYOUTS=1 bash tests/package-consumer.sh artifacts/package-checks/linux-x64 artifacts/packages artifacts/trusted-lists-packages
```

For Windows x64, use the .NET 10 SDK, Python 3 and Visual Studio with Desktop development with C++. From a PowerShell prompt in the repository root, verify an extracted CI artifact with the following command. Each of the two package directories must contain one `.nupkg`.

```powershell
python tests/package-consumer.py artifacts/package-checks/win-x64 artifacts/packages artifacts/trusted-lists-packages
```

CI also runs the two-page text fixture in fresh processes using the pinned Lato font. The JIT process runs under `en-US` and the trimmed Native AOT process under `de-DE`. Each report records the font hash in `fontSha256` and each process's effective cultures and PDF digest in `freshPdf`. The attachment round trip has its own digests in `outputSha256`. [Two-page fixture](../WriterChecks/TextDrawingFixture.cs) · [Font provenance](../../fixtures/fonts/README.md)

The same processes now run the [flow report example](../../examples/FlowReport/README.md) from the packed API. The example verifies the generated XMP, file registrations, roles, media types and recovered bytes. Python independently reads the extracted XMP. `reportInputSha256` records the ICC profile and the source file hashes. `flowReport` records each mode's .NET runtime, cultures, final PDF digest, extracted packet digest and `completeSha256` for the report that attaches both files in one update. `pumpSha256` is the digest of the [pump report example](../../examples/PumpReport/README.md), which links a CSV file to each result page and chart and recovers it. The independent Linux [conformance check](../report_conformance.py) validates the example separately, including the intermediate revision.

Add `--offline` to the package-consumer command to reproduce CI's network isolation during PDF generation. Linux uses `unshare --net` with root or noninteractive sudo. macOS uses `sandbox-exec`. Windows needs PowerShell 7 (`pwsh`), an elevated shell and enabled firewall profiles for the temporary per-executable outbound rules.

The workflow uploads one `consumer-<rid>/report.json` artifact per platform, and a `consumer-<rid>-net11.0` one from consumers built for .NET 11. Download all six artifacts into separate directories under a common parent, then run the comparison from the repository root. It requires the same package and pinned inputs in all twelve offline results. The fresh PDF, final report, extracted XMP, one-update report and pump report must each have one common digest across the twelve runs. [Package verification workflow](../../.github/workflows/ci.yml)

```sh
python3 tests/compare_consumer_reports.py artifacts/reports
```
