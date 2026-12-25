"""Run one consumer built against the published API with both packed libraries."""
import argparse
import difflib
import hashlib
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import zipfile


ROOT = Path(__file__).resolve().parents[1]
BASELINE_SHA256 = "b8d0cecd32bf5c05051614ddf458206c840293c2326e9eb24a30ecec11186888"


def published_package():
    # Use the same archive the SDK restored for package validation during pack.
    properties = json.loads(subprocess.check_output([
        "dotnet", "msbuild", ROOT / "src/Blattkern/Blattkern.csproj",
        "-getProperty:NuGetPackageRoot,PackageValidationBaselineVersion"
    ]))["Properties"]
    version = properties["PackageValidationBaselineVersion"]
    package = Path(properties["NuGetPackageRoot"]) / "blattkern" / version / f"blattkern.{version}.nupkg"
    if sha256(package) != BASELINE_SHA256:
        raise ValueError(f"{package} differs from the pinned NuGet release.")
    return version, package


def library(package):
    with zipfile.ZipFile(package) as archive:
        return archive.read("lib/net10.0/Blattkern.dll")


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def verify(candidate, output):
    version, baseline = published_package()
    output.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory() as temporary:
        work = Path(temporary)
        app = work / "app"
        # A fresh restore, restricted to the baseline. Both archives can have the same version.
        subprocess.run(["dotnet", "build", ROOT / "tests/Compatibility", "-c", "Release", "--disable-build-servers",
                        "--artifacts-path", work / "build", "-o", app, "--source", baseline.parent,
                        f"-p:RestorePackagesPath={work / 'packages'}", f"-p:BaselineVersion={version}"], check=True)
        consumer = app / "Compatibility.dll"
        digest = sha256(consumer)
        print(f"Consumer compiled against Blattkern {version}, SHA-256 {digest}", flush=True)
        dll = app / "Blattkern.dll"
        fixture = work / "earlier.pdf"
        reports = []
        for role, package in (("baseline", baseline), ("candidate", candidate)):
            assembly = library(package)
            if role == "baseline" and dll.read_bytes() != assembly:
                raise ValueError("The consumer build did not use the published library.")
            if role == "candidate":
                dll.write_bytes(assembly)
            if sha256(consumer) != digest:
                raise ValueError("Consumer changed between runs.")
            expected = hashlib.sha256(assembly).hexdigest()
            print(f"{role} {package.name} DLL SHA-256 {expected}", flush=True)
            results = json.loads(subprocess.check_output(["dotnet", consumer, role, expected, fixture], cwd=ROOT))
            report = dict(package=package.name, packageSha256=sha256(package), librarySha256=expected,
                          consumerSha256=digest, earlierPdfSha256=sha256(fixture), results=results)
            (output / f"{role}.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
            reports.append(json.dumps(results, indent=2, sort_keys=True).splitlines())

    changes = list(difflib.unified_diff(*reports, fromfile=f"baseline/{baseline.name}",
                                        tofile=f"candidate/{candidate.name}", lineterm=""))
    if changes:
        raise ValueError("Compatibility results changed. Review the differences and release notes.\n"
                         + "\n".join(changes))
    print("The unchanged consumer returned matching PDF evidence, update results, errors and limits.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("package", type=Path, help="directory with the candidate .nupkg")
    parser.add_argument("output", type=Path, help="directory for the two JSON reports")
    args = parser.parse_args()
    packages = list(args.package.glob("*.nupkg"))
    if len(packages) != 1:
        parser.error(f"Expected one .nupkg in {args.package}, found {len(packages)}.")
    verify(packages[0].resolve(), args.output.resolve())
