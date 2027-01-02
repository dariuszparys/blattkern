# Build, test and publish Blattkern

Run these commands from the repository root with the .NET 10 SDK.
The [package verification workflow](../.github/workflows/ci.yml) lists the checks for each platform.
Pull requests and pushes to `main` run these checks only when code or project files change. Markdown, agent files,
images and repository settings don't count, except for files under `fixtures/`, which the checks read, and the package
icon. An unknown file runs everything, and so does every release tag.

The packages target `net10.0`. CI also runs the reader, writer, corpus and CLI checks on .NET 11, from the same builds.
To do that locally, install the .NET 11 runtime next to the .NET 10 SDK, build and start a check directly. The first
command must list a runtime, or the check runs on .NET 10:

```sh
dotnet --list-runtimes | grep -F "Microsoft.NETCore.App 11."
DOTNET_ROLL_FORWARD=LatestMajor dotnet tests/WriterChecks/bin/Release/net10.0/WriterChecks.dll fixtures
```

## Prepare a clean worker

Use the SDK version in [package verification](../.github/workflows/ci.yml) and confirm it with
`dotnet --version` in this root. Restore with `dotnet restore Blattkern.slnx`.
On Ubuntu 24.04 x64 use Git, Bash, Python 3, clang, zlib1g-dev, qpdf, poppler-utils, fontconfig
and Docker for the independent checks, and Node.js 22 for the WebAssembly check. The [repair checks](../tests/repair_conformance.py) use
`fc-match` from fontconfig to confirm which fonts render the original PDF.
The validator image is pinned in [handoff_conformance.py](../tests/handoff_conformance.py).
Check that the worker permits the offline isolation used by the package consumer. If unavailable,
record that gap and retain the CI gate. No invoice checkout is required to build or test the library.

## Review a change

Record the base, head and any uncommitted changes. Review the diff and repeat affected checks after
fixes. For a PR inspect the current head, any tested merge revision, Actions runs and effective rules
on the target branch. Check both branch protection and rulesets. Report inaccessible settings as
unknown. A skipped job supplies no test evidence. Automated Codex review adds a separate opinion.
Keep required human approvals and CI gates in place. Recheck the head before a merge decision.

## Check the library

```sh
dotnet build Blattkern.slnx -c Release
dotnet run --project tests/ReaderChecks -c Release --no-build -- fixtures
dotnet run --project tests/WriterChecks -c Release --no-build -- fixtures
dotnet run --project tests/CorpusChecks -c Release --no-build -- fixtures/corpus
dotnet run --project tests/ReaderFuzz -c Release --no-build -- fixtures
```

The [reader corpus](../fixtures/corpus/README.md) checks PDF files from independent
producers and synthetic controls through the path, memory and stream APIs. Compare
the results with the [documented outcomes](../fixtures/corpus/RESULTS.md), including
expected refusals. The [fuzz checks](../fixtures/fuzz/README.md) replay regression
cases and generate inputs from a fixed seed under time and allocation limits.

.NET has no MD5 or AES in the browser. The WebAssembly check creates a PDF/A-3 report in Node.js, which has the same
limits, and compares it with the native one. It is not part of the solution, because it downloads the WebAssembly runtime:

```sh
rm -rf artifacts/wasm artifacts/wasm.pdf artifacts/native-report
dotnet publish tests/WebAssemblyChecks -c Release -o artifacts/wasm
node artifacts/wasm/wwwroot/main.mjs artifacts/wasm.pdf
dotnet run --project examples/FlowReport -c Release -- complete artifacts/native-report
cmp artifacts/wasm.pdf artifacts/native-report/complete.pdf
```

To regenerate the synthetic fixtures, run `python3 fixtures/generate.py`. To include
the linearized PDF, install pikepdf 9.11.0 with qpdf 12.2.0 and pass `--linearize`.

## Check the CLI and writer

Install the [Native AOT build prerequisites](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites)
for the host platform. The layout checks also require Python 3, qpdf and Poppler’s `pdfdetach`.

```sh
dotnet publish src/Blattkern.Cli -c Release --use-current-runtime -o artifacts/native
python3 tests/smoke.py artifacts/native/Blattkern.Cli
python3 tests/writer.py artifacts/native/Blattkern.Cli
python3 tests/writer_bounds.py artifacts/native/Blattkern.Cli
```

The smoke check compares extracted bytes against the expected XML across the
[reader fixtures](../fixtures/reader). Older revisions contain different payloads
so the check can detect stale objects. The layout checks append twice, reopen each
PDF with recovery disabled and check the attachments, trailer IDs, catalog, pages
and metadata.

- [Validate a PDF/A-3b report](../examples/FlowReport/README.md#independent-checks) or inspect the [repair checks](../tests/repair_conformance.py).
- Compare [full font embedding](../benchmarks/PAGE-WRITING.md), [font subsetting](../benchmarks/FONT-SUBSETTING.md) and [stream compression](../benchmarks/STREAM-COMPRESSION.md).
- Reproduce the [attachment benchmarks](../benchmarks/README.md), [integration pilot](../pilot/README.md) or [page-writing handoff](PAGE-WRITING.md#verify-the-released-raitung-handoff).

## Test a package

Run `bash tests/package-consumer.sh` to build and test independent JIT and Native AOT
consumers against an isolated NuGet feed. To check the same package on multiple
machines, pass a report directory, the path to the `.nupkg` and the path to the one of Blattkern.TrustedLists.
Without the last argument, the script packs Blattkern.TrustedLists from this checkout.
With the .NET 11 SDK, add `--framework net11.0` to build the consumers for .NET 11.
See the [platform instructions and reports](../tests/reports/README.md).

To test a particular commit, download **Blattkern-package** and **Blattkern.TrustedLists-package** from a successful
[Package verification run](https://github.com/dariuszparys/blattkern/actions/workflows/ci.yml).
The Windows x64 runner creates the packages and symbols once. Windows x64, Linux x64
and macOS arm64 verify the checksums and test these packages, on .NET 10 and .NET 11. Each run uploads a consumer report.
In each extracted directory, run `shasum -a 256 -c SHA256SUMS` on macOS or compare
`Get-FileHash *.nupkg -Algorithm SHA256` with `SHA256SUMS` in PowerShell.

The [compatibility checks](TECHNICAL-SPEC.md#previous-release-compatibility) compare
the public API and run a consumer compiled against the previous stable release with
both libraries.

## Update the EU's certificates

[Blattkern.TrustedLists](../src/Blattkern.TrustedLists/README.md) contains the certificates from the Official
Journal that verify the list of trusted lists. After a new publication, the first address in the list's
`SchemeInformationURI` that does not end in `.xml` changes. The ones before it are pivot lists, which need no
update. Then replace the PEM file and the address in `EuTrustedLists.OfficialJournalLocation`,
compare the digests with the ones in the publication, update them in the
[checks](../tests/ReaderChecks/TrustedListChecks.cs) and publish a release soon.

## Publish a release

A tag publishes Blattkern and Blattkern.TrustedLists with the same version.

1. Update `Version` in both project files, and `PackageReleaseNotes` in
   [Blattkern.csproj](../src/Blattkern/Blattkern.csproj) and
   [Blattkern.TrustedLists.csproj](../src/Blattkern.TrustedLists/Blattkern.TrustedLists.csproj).
   Describe changed results, errors or limits, the affected inputs and what callers should do.
   Keep version summaries in [GitHub Releases](https://github.com/dariuszparys/blattkern/releases).
   Update the [project README](../README.md) when the introduction or examples change.
2. Merge the change and push a matching `v<version>` tag. The [release workflow](../.github/workflows/release.yml)
   checks the version, runs package verification for the tag and publishes the verified
   Windows-built package to nuget.org through Trusted Publishing.
3. Check the GitHub release. After the NuGet push, the workflow publishes the package
   notes, install command, links and generated changelog for the same tag. Prereleases
   leave the latest stable release in place.
4. Keep `PackageValidationBaselineVersion` on the previous stable package until the
   new stable package is available on NuGet. Indexing can take a few minutes.

If GitHub publication fails, rerun the failed job. A full rerun skips an existing
NuGet version and preserves a published GitHub release. If a draft exists for the
tag, the job stops so you can review it.
