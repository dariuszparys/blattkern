"""Verify the extraction CLI using only Python's standard library."""

import hashlib
import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory


FIXTURES = Path(__file__).resolve().parents[1] / "fixtures"


def extract(executable, pdf, name="factur-x.xml"):
    return subprocess.run([executable, "extract", pdf, name], capture_output=True, timeout=15)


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

    reader = FIXTURES / "reader"
    invoice_files = [f"xref-png-{p}.pdf" for p in range(10, 16)] + [
        "object-stream.pdf", "hybrid-companion.pdf", "hybrid-empty-table.pdf", "mixed-revisions.pdf",
        "tree-associated.pdf", "catalog-only.pdf", "tree-depth-64.pdf", "forward-prev.pdf",
    ]
    for file in invoice_files:
        result = extract(executable, reader / file)
        if result.returncode or result.stderr or result.stdout != xml:
            raise RuntimeError(f"{file} did not produce the golden XML: {result!r}")

    binary = extract(executable, reader / "tree-associated.pdf", "annexe-é(1).xml")
    if binary.returncode or binary.stderr or binary.stdout != b"\x00endstream\n\xff":
        raise RuntimeError(f"AF-only binary extraction failed: {binary!r}")
    expect_failure(extract(executable, reader / "tree-associated.pdf", "duplicate.xml"),
                   3, b"AmbiguousAttachment:")
    expect_failure(extract(executable, reader / "unsupported-payload.pdf", "absent.xml"),
                   3, b"AttachmentNotFound:")

    failures = {
        "free-shadow.pdf": (4, b"MalformedPdf:"),
        "bad-object-slot.pdf": (4, b"MalformedPdf:"),
        "short-xref-record.pdf": (4, b"MalformedPdf:"),
        "name-tree-cycle.pdf": (4, b"MalformedPdf:"),
        "wrong-name-limits.pdf": (4, b"MalformedPdf:"),
        "tree-depth-65.pdf": (5, b"LimitExceeded:"),
        "revision-cycle.pdf": (4, b"MalformedPdf:"),
        "hybrid-conflict.pdf": (5, b"UnsupportedFeature:"),
        "unsupported-payload.pdf": (5, b"UnsupportedFeature:"),
        "revision-limit.pdf": (5, b"LimitExceeded:"),
    }
    for file, (code, diagnostic) in failures.items():
        expect_failure(extract(executable, reader / file), code, diagnostic)
    print(f"Verified {len(invoice_files) + 1} invoice extractions (SHA-256 {expected_hash}), "
          f"one binary extraction and {len(failures) + 6} expected diagnostics.")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("Usage: python3 tests/smoke.py <published CLI executable>")
    verify(Path(sys.argv[1]).resolve())
