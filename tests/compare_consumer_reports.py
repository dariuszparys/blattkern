"""Verify identical fresh pages and archival reports across all packed consumers, on .NET 10 and .NET 11."""
import argparse
import json
from pathlib import Path
import re
import sys


# The RID and the major .NET version that each consumer must report.
CONSUMERS = {
    "linux-x64": ("linux-x64", 10),
    "linux-x64-net11.0": ("linux-x64", 11),
    "osx-arm64": ("osx-arm64", 10),
    "win-x64": ("win-x64", 10),
}
CULTURES = {"jit": "en-US", "native-aot": "de-DE"}
FONT_SHA256 = "d636e4683231f931eda222d588e944d082bfd3bdba02f928bee461c0f185b251"
REPORT_INPUTS = {
    "flow.csv": "d114598b02c3e2ac2d243681d506212ebde52bc5d2570793e4169c719f127477",
    "method.txt": "d799402aace349eab12d59d9dc4e97cb01cbdb913426023b1401c1d8a0db1b2b",
    "pressure.csv": "3d9711e7c04c51cd27389a935029c72cb09ae0f28876a4a8f0e8ffcc64526d50",
    "procedure.txt": "06c59ae5544f3296d3fcec0307b664ecaae8dc919c189a8914e73d72ff164da0",
    "temperature.csv": "51d87bbf17729a3635ec2f82136c28aff2a7c5b5ccb6d18da2274985330afc40",
    "sRGB-v2-magic.icc": "af4efe28f6d311799865f325ba39184a2e978b113ca74124d60af7de22b105f4",
}


def sha256(value, field):
    if not isinstance(value, str) or not re.fullmatch(r"[a-fA-F0-9]{64}", value):
        raise ValueError(f"{field} must contain a SHA-256 digest, got {value!r}")
    return value.lower()


def results(report, field, name, version):
    modes = report.get(field)
    if not isinstance(modes, dict) or modes.keys() != CULTURES.keys():
        raise ValueError(f"{name} {field} must contain exactly {', '.join(CULTURES)}")
    for mode, culture in CULTURES.items():
        result = modes[mode]
        if not isinstance(result, dict):
            raise ValueError(f"{name} {mode} {field} must contain a result object")
        if result.get("culture") != culture or result.get("uiCulture") != culture:
            raise ValueError(f"{name} {mode} {field} requires culture and uiCulture {culture}, "
                             f"got {result.get('culture')!r} and {result.get('uiCulture')!r}")
        if not re.fullmatch(rf"\.NET {version}\.\d+\.\d+.*", str(result.get("runtime"))):
            raise ValueError(f"{name} {mode} {field} requires a .NET {version} runtime version, got {result.get('runtime')!r}")
    return modes


def compare_reports(root):
    expected = {f"consumer-{name}" for name in CONSUMERS}
    actual = {path.name for path in root.glob("consumer-*")}
    if actual != expected:
        raise ValueError(f"Consumer artifacts in {root}: missing {sorted(expected - actual)}, "
                         f"unexpected {sorted(actual - expected)}")

    packages = {}
    outputs = set()
    archives = set()
    packets = set()
    complete_reports = set()
    page_reports = set()
    for name, (rid, version) in CONSUMERS.items():
        path = root / f"consumer-{name}" / "report.json"
        try:
            report = json.loads(path.read_text(encoding="utf-8"))
        except ValueError as error:
            raise ValueError(f"Invalid report at {path}: {error}") from error
        if not isinstance(report, dict) or report.get("rid") != rid:
            raise ValueError(f"{path} must report RID {rid}")
        package, trusted_lists = report.get("package"), report.get("trustedListsPackage")
        for file in (package, trusted_lists):
            if not isinstance(file, str) or not file.endswith(".nupkg"):
                raise ValueError(f"{name} has an invalid package name: {file!r}")
        packages[name] = (package, sha256(report.get("packageSha256"), f"{name} packageSha256"),
                          trusted_lists, sha256(report.get("trustedListsPackageSha256"), f"{name} trustedListsPackageSha256"))
        font = sha256(report.get("fontSha256"), f"{name} fontSha256")
        if font != FONT_SHA256:
            raise ValueError(f"{name} fontSha256 {font} differs from pinned Lato {FONT_SHA256}")
        if report.get("offlineGeneration") is not True:
            raise ValueError(f"{name} must report offlineGeneration as true")
        if report.get("reportInputSha256") != REPORT_INPUTS:
            raise ValueError(f"{name} reportInputSha256 differs from the pinned report inputs")
        modes = results(report, "freshPdf", name, version)
        reports = results(report, "flowReport", name, version)
        for mode, culture in CULTURES.items():
            digest = sha256(modes[mode].get("sha256"), f"{name} {mode} fresh PDF")
            archive = sha256(reports[mode].get("sha256"), f"{name} {mode} flow report")
            packet = sha256(reports[mode].get("xmpSha256"), f"{name} {mode} flow report XMP")
            complete = sha256(reports[mode].get("completeSha256"), f"{name} {mode} complete report")
            pump = sha256(reports[mode].get("pumpSha256"), f"{name} {mode} pump report")
            print(f"{name} {mode} {culture} {digest} report {archive} XMP {packet} complete {complete} pump {pump}", flush=True)
            outputs.add(digest)
            archives.add(archive)
            packets.add(packet)
            complete_reports.add(complete)
            page_reports.add(pump)
    if len(set(packages.values())) != 1:
        raise ValueError(f"Consumer packages differ: {packages}")
    if len(outputs) != 1:
        raise ValueError("Fresh PDF digests differ across consumers. See the digests above.")
    if len(archives) != 1 or len(packets) != 1 or len(complete_reports) != 1 or len(page_reports) != 1:
        raise ValueError("Report PDF or XMP digests differ across consumers. See the results above.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("reports", type=Path, help="directory containing the consumer-<rid> artifacts")
    try:
        compare_reports(parser.parse_args().reports)
    except (OSError, ValueError) as error:
        sys.exit(str(error))
