"""Validate a released Raitung hybrid invoice with veraPDF and Mustang in Docker."""

import argparse
import hashlib
from pathlib import Path
import subprocess
import sys
import xml.etree.ElementTree as ET


VERAPDF_IMAGE = "verapdf/cli@sha256:d5ee329657cf9bc4b2400392dd54c7d0a0ce9980ff6fa2da5590eebeec007cdb"
TEMURIN_IMAGE = "eclipse-temurin@sha256:deee19a121792ea973a52def16ed7c845f981a594df0d6a2720023b0d1ea256b"
MUSTANG_SHA256 = "42d7868cb68264874a7b8cab4c3587b03b23ccc7cd72373da917f66758bb9736"


def run_validator(command, report):
    log = report.with_suffix(".stderr")
    with report.open("wb") as output, log.open("wb") as errors:
        result = subprocess.run(command, stdin=subprocess.DEVNULL, stdout=output, stderr=errors)
    if result.returncode:
        raise ValueError(f"{report.stem} exited with code {result.returncode}. See {report} and {log}")
    return ET.parse(report).getroot()


def validate_hybrid(pdf, reports, jar):
    """Write the validators' reports and require both the PDF and the embedded invoice to pass."""
    pdf = Path(pdf).resolve(strict=True)
    jar = Path(jar).resolve(strict=True)
    if hashlib.sha256(jar.read_bytes()).hexdigest() != MUSTANG_SHA256:
        raise ValueError(f"{jar} must be the Mustang CLI 2.26.0 release jar (SHA-256 {MUSTANG_SHA256})")
    reports = Path(reports)
    reports.mkdir(parents=True, exist_ok=True)
    # Mount only the files being checked. Both reports identify this input as invoice.pdf.
    docker = ["docker", "run", "--rm", "--network", "none",
              "--mount", f"type=bind,source={pdf},target=/data/invoice.pdf,readonly"]
    vera_path = reports / "verapdf.xml"
    vera = run_validator([*docker, "--platform", "linux/amd64", VERAPDF_IMAGE,
                          "--flavour", "3b", "--format", "xml", "/data/invoice.pdf"], vera_path)
    jobs = vera.findall("jobs/job")
    if (len(jobs) != 1 or jobs[0].findtext("item/name") != "/data/invoice.pdf"
            or jobs[0].find("validationReport[@jobEndStatus='normal'][@isCompliant='true']"
                            "[@profileName='PDF/A-3b validation profile']") is None
            or vera.find("batchSummary/validationReports[@compliant='1'][@failedJobs='0']") is None):
        raise ValueError(f"veraPDF did not complete a compliant PDF/A-3b validation. See {vera_path}")

    mustang_path = reports / "mustang.xml"
    mustang = run_validator([*docker, "--mount", f"type=bind,source={jar},target=/tools/Mustang.jar,readonly",
                             TEMURIN_IMAGE, "java", "-jar", "/tools/Mustang.jar", "--no-notices",
                             "--action", "validate", "--source", "/data/invoice.pdf"], mustang_path)
    summaries = ("pdf/summary", "xml/summary", "summary")
    if (mustang.tag != "validation" or mustang.get("filename") != "invoice.pdf"
            or any(mustang.find(f"{path}[@status='valid']") is None for path in summaries)
            or mustang.find(".//warning") is not None or mustang.find(".//error") is not None):
        raise ValueError(f"Mustang did not pass PDF and invoice validation without warnings. See {mustang_path}")
    print(f"{pdf.name} passed veraPDF PDF/A-3b and Mustang invoice validation. Reports in {reports}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("hybrid", type=Path)
    parser.add_argument("reports", type=Path)
    parser.add_argument("mustang_jar", type=Path)
    args = parser.parse_args()
    try:
        validate_hybrid(args.hybrid, args.reports, args.mustang_jar)
    except (OSError, ValueError, ET.ParseError) as error:
        sys.exit(str(error))
