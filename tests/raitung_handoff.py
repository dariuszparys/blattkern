"""Pass a freshly written two-page PDF to the released Raitung consumer and validate the invoice."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import xml.etree.ElementTree as ET
import zipfile

from handoff_conformance import validate_hybrid


ROOT = Path(__file__).resolve().parents[1]


def build(project, work, *options):
    subprocess.run(["dotnet", "build", ROOT / "tests" / project, "-c", "Release",
                    "--artifacts-path", work, "--disable-build-servers", "-m:1", *options], check=True)
    return work / "bin" / project / "release" / (project + ".dll")


def build_producer(work, feed):
    if feed is None:
        return build("HandoffCarrier", work), {"source": "project"}

    packages = list(feed.glob("*.nupkg"))
    if len(packages) != 1:
        raise ValueError(f"Expected one candidate .nupkg in {feed}, found {len(packages)}")
    [package] = packages
    with zipfile.ZipFile(package) as archive:
        [spec] = [name for name in archive.namelist() if name.endswith(".nuspec")]
        metadata = ET.fromstring(archive.read(spec)).find("{*}metadata")
        if metadata is None or metadata.findtext("{*}id") != "Blattkern":
            raise ValueError(f"Expected a Blattkern package in {feed}")
        version = metadata.findtext("{*}version")
        expected_dll = archive.read("lib/net10.0/Blattkern.dll")
    # Even when the candidate shares the released 0.3.0 version, restore only this archive.
    producer = build("HandoffCarrier", work, "--source", feed.resolve(),
                     f"-p:CandidateVersion={version}", f"-p:RestorePackagesPath={work / 'packages'}")
    if producer.with_name("Blattkern.dll").read_bytes() != expected_dll:
        raise ValueError("Producer's Blattkern.dll differs from the supplied package")
    return producer, {"source": "package", "package": package.name,
                      "packageSha256": hashlib.sha256(package.read_bytes()).hexdigest()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="directory for the carrier, invoice and reports")
    parser.add_argument("--package", type=Path, help="feed containing the release candidate .nupkg")
    args = parser.parse_args()
    if not os.environ.get("MUSTANG_JAR"):
        parser.error("Set MUSTANG_JAR to the Mustang CLI 2.26.0 release jar")
    jar = Path(os.environ["MUSTANG_JAR"]).resolve(strict=True)
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    carrier = output / "carrier.pdf"
    with TemporaryDirectory() as temporary:
        work = Path(temporary).resolve()
        producer, provenance = build_producer(work / "producer", args.package)
        subprocess.run(["dotnet", producer, ROOT / "fixtures/fonts/Lato-Regular.ttf", carrier], check=True)
        (output / "producer.json").write_text(json.dumps(provenance, indent=2) + "\n", encoding="utf-8")
        # Raitung has its own output directory, locked package graph and nuget.org source.
        consumer = build("RaitungHandoff", work / "consumer", "-p:RestoreLockedMode=true",
                         "--source", "https://api.nuget.org/v3/index.json")
        subprocess.run(["dotnet", consumer, carrier, ROOT / "pilot/fixtures/factur-x.xml", output], check=True)
    validate_hybrid(output / "invoice.pdf", output, jar)


if __name__ == "__main__":
    main()
