"""Build and run independent JIT and Native AOT consumers against one Blattkern package and its companion Blattkern.TrustedLists."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import xml.etree.ElementTree as ET
import zipfile


ROOT = Path(__file__).resolve().parents[1]
BUILD = ["-c", "Release", "--disable-build-servers", "-m:1"]


def host_rid():
    info = subprocess.check_output(["dotnet", "--info"], text=True, cwd=ROOT,
                                   env={**os.environ, "DOTNET_CLI_UI_LANGUAGE": "en-US"})
    match = re.search(r"^\s*RID:\s*(\S+)", info, re.MULTILINE)
    if not match or match[1] not in {"linux-x64", "osx-arm64", "win-x64"}:
        raise ValueError(f"Unsupported test RID: {match[1] if match else 'unknown'}")
    return match[1]


def sole_package(directory):
    packages = list(directory.glob("*.nupkg"))
    if len(packages) != 1:
        raise ValueError(f"Expected exactly one .nupkg in {directory}, found {len(packages)}.")
    return packages[0]


def prepare_package(work, feed, supplied):
    icon = ROOT / "assets/blattkern-icon.png"
    if supplied is None:
        source = ROOT / "src/Blattkern"
        copied = work / "src/Blattkern"
        copied.mkdir(parents=True)
        for path in [*source.glob("*.cs"), source / "glyphlist.txt", source / "Blattkern.csproj", source / "README.md"]:
            shutil.copy2(path, copied)
        for name in ("LICENSE", "NOTICE"):
            shutil.copy2(ROOT / name, work)
        (work / "assets").mkdir()
        shutil.copy2(icon, work / "assets")
        notices = work / "pilot/fixtures"
        notices.mkdir(parents=True)
        for name in ("Raitung-NOTICE.txt", "Apache-2.0.txt"):
            shutil.copy2(ROOT / "pilot/fixtures" / name, notices)
        subprocess.run(["dotnet", "pack", copied, *BUILD, "-o", feed], check=True, cwd=ROOT)
    else:
        shutil.copy2(sole_package(supplied) if supplied.is_dir() else supplied, feed)

    with zipfile.ZipFile(sole_package(feed)) as archive:
        if "lib/net10.0/Blattkern.dll" not in archive.namelist():
            raise ValueError("Missing lib/net10.0/Blattkern.dll in package.")
        [spec] = [name for name in archive.namelist() if name.endswith(".nuspec")]
        metadata = ET.fromstring(archive.read(spec)).find("{*}metadata")
        if metadata is None or metadata.findtext("{*}id") != "Blattkern" or metadata.findall(".//{*}dependency"):
            raise ValueError("Expected the Blattkern package without runtime dependencies.")
        if metadata.findtext("{*}icon") != icon.name or archive.read(icon.name) != icon.read_bytes():
            raise ValueError("The package must reference and embed the Blattkern icon.")
        version = metadata.findtext("{*}version")
        if not version:
            raise ValueError("Package version is missing.")
        return version


def prepare_trusted_lists(work, feed, supplied, version):
    """Provide the package for the EU trusted lists. It has a feed of its own."""
    if supplied is None:
        root = work / "trusted-lists"
        for name in ("Blattkern", "Blattkern.TrustedLists"):
            shutil.copytree(ROOT / "src" / name, root / "src" / name, ignore=shutil.ignore_patterns("bin", "obj"))
        for name in ("LICENSE", "NOTICE"):
            shutil.copy2(ROOT / name, root)
        shutil.copytree(ROOT / "assets", root / "assets")
        shutil.copytree(ROOT / "pilot/fixtures", root / "pilot/fixtures")
        subprocess.run(["dotnet", "pack", root / "src/Blattkern.TrustedLists", *BUILD, "-o", feed], check=True, cwd=ROOT)
    else:
        shutil.copy2(sole_package(supplied) if supplied.is_dir() else supplied, feed)

    with zipfile.ZipFile(sole_package(feed)) as archive:
        [spec] = [name for name in archive.namelist() if name.endswith(".nuspec")]
        metadata = ET.fromstring(archive.read(spec)).find("{*}metadata")
        dependencies = [(entry.get("id"), entry.get("version")) for entry in metadata.findall(".//{*}dependency")]
        if metadata.findtext("{*}id") != "Blattkern.TrustedLists" or dependencies != [("Blattkern", version)]:
            raise ValueError(f"Expected Blattkern.TrustedLists with Blattkern {version} as its only dependency, found {dependencies}.")
        return metadata.findtext("{*}version")


def write_restore_config(work, feed, trusted_lists_feed):
    # Keep SDK packs available from the active package cache. The specific Blattkern mapping
    # takes precedence over both wildcard sources; builds also get a fresh global packages directory.
    cache = Path(os.environ.get("NUGET_PACKAGES") or Path.home() / ".nuget/packages").resolve()
    if not cache.is_dir():
        cache = work / "empty-cache"
        cache.mkdir()
    config = ET.Element("configuration")
    sources = ET.SubElement(config, "packageSources")
    ET.SubElement(sources, "clear")
    mapping = ET.SubElement(config, "packageSourceMapping")
    for key, value, pattern in [("built", feed, "Blattkern"), ("built-lists", trusted_lists_feed, "Blattkern.TrustedLists"), ("cached", cache, "*"),
                                ("nuget.org", "https://api.nuget.org/v3/index.json", "*")]:
        ET.SubElement(sources, "add", key=key, value=str(value))
        source = ET.SubElement(mapping, "packageSource", key=key)
        ET.SubElement(source, "package", pattern=pattern)
    path = work / "NuGet.Config"
    ET.ElementTree(config).write(path, encoding="utf-8", xml_declaration=True)
    return path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--offline", action="store_true", help="Deny network access during page and report generation")
    parser.add_argument("--framework", choices=("net10.0", "net11.0"), default="net10.0",
                        help="target framework of the consumers; the installed SDK must support it")
    parser.add_argument("report_directory", nargs="?", type=Path)
    parser.add_argument("package", nargs="?", type=Path, help=".nupkg file or directory containing one package")
    parser.add_argument("trusted_lists_package", nargs="?", type=Path,
                        help="the same for Blattkern.TrustedLists; packed from source by default")
    args = parser.parse_args()
    rid = host_rid()
    output = (args.report_directory or ROOT / "artifacts/package-checks" / (rid if args.framework == "net10.0" else f"{rid}-{args.framework}")).resolve()
    output.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory() as temporary:
        work = Path(temporary).resolve()
        feed = work / "feed"
        feed.mkdir()
        version = prepare_package(work, feed, args.package)
        trusted_lists_feed = work / "trusted-lists-feed"
        trusted_lists_feed.mkdir()
        trusted_lists_version = prepare_trusted_lists(work, trusted_lists_feed, args.trusted_lists_package, version)
        consumer = work / "consumer"
        consumer.mkdir()
        program = (ROOT / "src/Blattkern.Cli/Program.cs").read_text()
        dispatch = "if (PackageBackendChecks.TryRun(args)) return 0;"
        (consumer / "Program.cs").write_text(program.replace("using Blattkern;", "using Blattkern;\n\n" + dispatch))
        shutil.copy2(ROOT / "tests/PackageBackendChecks.cs", consumer)
        for check in ("CarrierRepairChecks", "CarrierFontChecks", "ParserLimitChecks", "TestPdfFile",
                      "OffsetChecks", "HeaderChecks", "IndirectNameChecks", "PageEvidenceChecks",
                      "CrossReferenceChecks", "DirectAttachmentChecks", "PageAttachmentChecks", "InlineImageChecks",
                      "PageResourceChecks", "PreflightChecks", "SignatureChecks", "SignatureReadingChecks",
                      "SignatureTrustChecks", "TrustedListChecks"):
            shutil.copy2(ROOT / f"tests/ReaderChecks/{check}.cs", consumer)
        shutil.copy2(ROOT / "tests/WriterChecks/TestFontFile.cs", consumer)
        shutil.copy2(ROOT / "tests/WriterChecks/TestStreams.cs", consumer)
        shutil.copy2(ROOT / "tests/WriterChecks/BatchAttachmentChecks.cs", consumer)
        shutil.copy2(ROOT / "tests/WriterChecks/PageLinkChecks.cs", consumer)
        shutil.copy2(ROOT / "tests/WriterChecks/PageLinkChecks.Figures.cs", consumer)
        shutil.copy2(ROOT / "tests/WriterChecks/TextDrawingFixture.cs", consumer)
        shutil.copy2(ROOT / "examples/FlowReport/FlowReport.cs", consumer)
        shutil.copy2(ROOT / "examples/PumpReport/PumpReport.cs", consumer)
        project = ET.fromstring(f"""<Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType><TargetFramework>{args.framework}</TargetFramework>
            <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
            <ILLinkTreatWarningsAsErrors>true</ILLinkTreatWarningsAsErrors>
            <IlcTreatWarningsAsErrors>true</IlcTreatWarningsAsErrors>
          </PropertyGroup>
        </Project>""")
        references = ET.SubElement(project, "ItemGroup")
        ET.SubElement(references, "PackageReference", Include="Blattkern", Version=f"[{version}]")
        ET.SubElement(references, "PackageReference", Include="Blattkern.TrustedLists", Version=f"[{trusted_lists_version}]")
        ET.ElementTree(project).write(consumer / "Consumer.csproj", encoding="utf-8", xml_declaration=True)
        env = {**os.environ, "NUGET_PACKAGES": str(work / "packages")}
        restore_config = f"-p:RestoreConfigFile={write_restore_config(work, feed, trusted_lists_feed)}"
        jit, native = work / "jit", work / "native"
        subprocess.run(["dotnet", "build", consumer, *BUILD, restore_config, "-o", jit], check=True, cwd=ROOT, env=env)
        subprocess.run(["dotnet", "publish", consumer, *BUILD, restore_config, "-r", rid,
                        "-p:PublishAot=true", "-p:PublishTrimmed=true", "-o", native], check=True, cwd=ROOT, env=env)
        executable = "Consumer.exe" if rid == "win-x64" else "Consumer"
        subprocess.run([sys.executable, ROOT / "tests/package_roundtrip.py", jit / executable,
                        native / executable, feed, rid, output / "report.json",
                        *(["--offline"] if args.offline else [])], check=True, cwd=ROOT)
        report = json.loads((output / "report.json").read_text(encoding="utf-8"))
        trusted_lists_package = sole_package(trusted_lists_feed)
        report["trustedListsPackage"] = trusted_lists_package.name
        report["trustedListsPackageSha256"] = hashlib.sha256(trusted_lists_package.read_bytes()).hexdigest()
        (output / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        if os.environ.get("CHECK_WRITER_LAYOUTS") == "1":
            subprocess.run([sys.executable, ROOT / "tests/writer.py", native / executable], check=True, cwd=ROOT)


if __name__ == "__main__":
    main()
