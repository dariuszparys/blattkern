"""Verify that the packed page writer generated identical PDFs on all six consumers."""
import argparse
import json
from pathlib import Path
import re
import sys


RIDS = ("linux-x64", "osx-arm64", "win-x64")
CULTURES = {"jit": "en-US", "native-aot": "de-DE"}
FONT_SHA256 = "d636e4683231f931eda222d588e944d082bfd3bdba02f928bee461c0f185b251"


def sha256(value, field):
    if not isinstance(value, str) or not re.fullmatch(r"[a-fA-F0-9]{64}", value):
        raise ValueError(f"{field} must contain a SHA-256 digest, got {value!r}")
    return value.lower()


def compare_reports(root):
    expected = {f"consumer-{rid}" for rid in RIDS}
    actual = {path.name for path in root.glob("consumer-*")}
    if actual != expected:
        raise ValueError(f"Consumer artifacts in {root}: missing {sorted(expected - actual)}, "
                         f"unexpected {sorted(actual - expected)}")

    packages = {}
    outputs = set()
    for rid in RIDS:
        path = root / f"consumer-{rid}" / "report.json"
        try:
            report = json.loads(path.read_text(encoding="utf-8"))
        except ValueError as error:
            raise ValueError(f"Invalid report at {path}: {error}") from error
        if not isinstance(report, dict) or report.get("rid") != rid:
            raise ValueError(f"{path} must report RID {rid}")
        package = report.get("package")
        if not isinstance(package, str) or not package.endswith(".nupkg"):
            raise ValueError(f"{rid} has an invalid package name: {package!r}")
        packages[rid] = (package, sha256(report.get("packageSha256"), f"{rid} packageSha256"))
        font = sha256(report.get("fontSha256"), f"{rid} fontSha256")
        if font != FONT_SHA256:
            raise ValueError(f"{rid} fontSha256 {font} differs from pinned Lato {FONT_SHA256}")
        if report.get("offlineGeneration") is not True:
            raise ValueError(f"{rid} must report offlineGeneration as true")
        modes = report.get("freshPdf")
        if not isinstance(modes, dict) or modes.keys() != CULTURES.keys():
            raise ValueError(f"{rid} freshPdf must contain exactly {', '.join(CULTURES)}")
        for mode, culture in CULTURES.items():
            result = modes[mode]
            if not isinstance(result, dict):
                raise ValueError(f"{rid} {mode} must contain a result object")
            if result.get("culture") != culture or result.get("uiCulture") != culture:
                raise ValueError(f"{rid} {mode} requires culture and uiCulture {culture}, "
                                 f"got {result.get('culture')!r} and {result.get('uiCulture')!r}")
            digest = sha256(result.get("sha256"), f"{rid} {mode} fresh PDF")
            print(f"{rid} {mode} {culture} {digest}", flush=True)
            outputs.add(digest)
    if len(set(packages.values())) != 1:
        raise ValueError(f"Consumer packages differ: {packages}")
    if len(outputs) != 1:
        raise ValueError("Fresh PDF digests differ across consumers. See the six digests above.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("reports", type=Path, help="directory containing the consumer-<rid> artifacts")
    try:
        compare_reports(parser.parse_args().reports)
    except (OSError, ValueError) as error:
        sys.exit(str(error))
