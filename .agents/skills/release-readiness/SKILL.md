---
name: release-readiness
description: Audit Blattkern release evidence, API compatibility and packed consumers for a specified revision without publishing.
---

Read docs/DEVELOPMENT.md and both CI and release workflows. Record HEAD, dirty state, proposed tag,
Version, PackageReleaseNotes and PackageValidationBaselineVersion in src/Blattkern/Blattkern.csproj. The Version in src/Blattkern.TrustedLists/Blattkern.TrustedLists.csproj must be the same, and that file has its own PackageReleaseNotes.
Check the baseline against the previous stable release and tests/compatibility.py. In a clean checkout
run the source checks from .agents/skills/verify/SKILL.md once. Use that same tested Release build
for the package steps below with fresh output paths. Skip any step already evidenced for this build.

```sh
dotnet pack src/Blattkern -c Release --no-build -o artifacts/package
dotnet pack src/Blattkern.TrustedLists -c Release --no-build -o artifacts/trusted-lists-package
python3 tests/compatibility.py artifacts/package artifacts/compatibility
python3 tests/package-consumer.py --offline artifacts/consumer artifacts/package artifacts/trusted-lists-package
# With the .NET 11 SDK:
python3 tests/package-consumer.py --offline --framework net11.0 artifacts/consumer-net11.0 artifacts/package artifacts/trusted-lists-package
```

Inspect the nupkg, symbols, repository commit, license, NOTICE, third-party notices, icon, README,
net10.0 assembly and zero runtime dependencies. Blattkern.TrustedLists has Blattkern as its only dependency. Compare archive hashes with CI only for the same
artifact. Require the exact tag SHA, successful independent Linux render and PDF/A checks, Windows
package and checksum evidence, the consumer reports of all three hosts on that package for .NET 10 and .NET 11, and the
comparison job.
Check live rules and approvals. Mark skipped or inaccessible evidence explicitly. Distinguish local
candidate, CI package and NuGet download. Do not tag, dispatch, merge, approve, push or publish.
