"""Install the selected backend into a disposable checkout of the pinned Raitung source."""
import argparse
import base64
import hashlib
from pathlib import Path
import shutil
import subprocess
import xml.etree.ElementTree as ET
import zipfile

PIN = "57fa70272d86f19f01b3017396a59ae2e59af3d8"
HERE = Path(__file__).resolve().parent


def install(checkout, package, stage):
    def git(*args):
        return subprocess.check_output(["git", "-C", checkout, *args])
    if git("rev-parse", "HEAD").decode().strip() != PIN:
        raise ValueError(f"Consumer checkout must be at {PIN}")

    def original(path):
        return git("show", f"HEAD:{path}").decode()

    def replace_once(source, before, after):
        if source.count(before) != 1:
            raise ValueError(f"Expected one occurrence of {before!r}")
        return source.replace(before, after)

    pdf = checkout / "src/Raitung.Pdf"
    with zipfile.ZipFile(package) as archive:
        version = ET.fromstring(archive.read("Blattkern.nuspec")).findtext(".//{*}version")
    package_props = "Directory.Packages.props"
    (checkout / package_props).write_text(replace_once(original(package_props), '    <PackageVersion Include="PdfPig"',
        f'    <PackageVersion Include="Blattkern" Version="[{version}]" />\n    <PackageVersion Include="PdfPig"'))
    project = "src/Raitung.Pdf/Raitung.Pdf.csproj"
    (checkout / project).write_text(replace_once(original(project), '<PackageReference Include="PdfPig" />',
        '<PackageReference Include="Blattkern" />\n    <PackageReference Include="PdfPig" />'))
    hybrid = original("src/Raitung.Pdf/HybridPdf.cs")
    hybrid = replace_once(hybrid, "using var opened = Carrier.Open(pdf);\n        return Extract(opened);",
                          "return ExtractionAdapter.Extract(pdf);")
    (pdf / "HybridPdf.cs").write_text(hybrid)
    shutil.copyfile(HERE / "raitung/ExtractionAdapter.cs", pdf / "Internal/ExtractionAdapter.cs")

    # A unique cache per archive prevents a stale package with the same local build version being restored.
    digest = hashlib.sha256(package.read_bytes()).hexdigest()
    config = ET.Element("configuration")
    sources = ET.SubElement(config, "packageSources")
    ET.SubElement(sources, "clear")
    cache = Path.home() / ".nuget/packages"
    for key, path in [("candidate", str(package.parent)), ("cache", str(cache)), ("nuget.org", "https://api.nuget.org/v3/index.json")]:
        ET.SubElement(sources, "add", key=key, value=path)
    mapping = ET.SubElement(config, "packageSourceMapping")
    for key, pattern in [("candidate", "Blattkern"), ("cache", "*"), ("nuget.org", "*")]:
        ET.SubElement(ET.SubElement(mapping, "packageSource", key=key), "package", pattern=pattern)
    ET.SubElement(ET.SubElement(config, "config"), "add", key="globalPackagesFolder",
                  value=str(checkout / ".packages" / digest))
    ET.ElementTree(config).write(checkout / "NuGet.Config", encoding="utf-8", xml_declaration=True)
    (checkout / ".candidate-archive.sha512").write_text(base64.b64encode(hashlib.sha512(package.read_bytes()).digest()).decode())
    print(f"{stage} {version} sha256={digest}")


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("checkout", type=Path)
    p.add_argument("package", type=Path)
    p.add_argument("--stage", choices=["extract"], default="extract")
    args = p.parse_args()
    install(args.checkout.resolve(), args.package.resolve(), args.stage)
