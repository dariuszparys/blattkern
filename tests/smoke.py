"""Verify the extraction CLI using only Python's standard library."""

import hashlib
import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory


FIXTURES = Path(__file__).resolve().parents[1] / "fixtures"


def extract(executable, pdf, name="factur-x.xml"):
    return subprocess.run([executable, "extract", pdf, name], capture_output=True)


def expect_failure(result, exit_code, diagnostic):
    if result.returncode != exit_code or not result.stderr.startswith(diagnostic) or result.stdout:
        raise RuntimeError(f"Expected {diagnostic!r} and exit {exit_code}, got {result!r}")


def verify(executable):
    xml = (FIXTURES / "factur-x.xml").read_bytes()
    expected_hash = (FIXTURES / "factur-x.xml.sha256").read_text().split()[0]
    source = FIXTURES / "classic-invoice.pdf"
    result = extract(executable, source)
    if result.returncode or result.stderr or result.stdout != xml:
        raise RuntimeError(f"Extraction did not produce the golden XML: {result!r}")
    if hashlib.sha256(result.stdout).hexdigest() != expected_hash:
        raise RuntimeError("Extracted SHA-256 differs from the recorded hash")

    expect_failure(extract(executable, FIXTURES / "no-attachment.pdf"), 3, b"AttachmentNotFound:")
    expect_failure(extract(executable, source, "absent.xml"), 3, b"AttachmentNotFound:")
    expect_failure(extract(executable, FIXTURES / "truncated.pdf"), 4, b"MalformedPdf:")

    # Keep offsets intact and change which generation the Filespec asks for.
    # The reader must resolve through the xref, including checking the generation.
    data = source.read_bytes()
    reference = b"/EF << /F 6 0 R"
    if data.count(reference) != 1:
        raise RuntimeError("Expected fixture Filespec was not found")
    with TemporaryDirectory() as temp_dir:
        invalid = Path(temp_dir) / "stale-reference.pdf"
        invalid.write_bytes(data.replace(reference, b"/EF << /F 6 1 R"))
        expect_failure(extract(executable, invalid), 4, b"MalformedPdf:")

    print(f"Verified {len(xml)} bytes, SHA-256 {expected_hash}, and four failure cases.")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("Usage: python3 tests/smoke.py <published CLI executable>")
    verify(Path(sys.argv[1]).resolve())
