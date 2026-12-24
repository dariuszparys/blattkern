"""Verify the extraction CLI using only Python's standard library."""

import hashlib
import json
import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory


FIXTURES = Path(__file__).resolve().parents[1] / "fixtures"


def run(executable, *args):
    return subprocess.run([executable, *args], capture_output=True, timeout=15)


def extract(executable, pdf, name="factur-x.xml"):
    return run(executable, "extract", pdf, name)


def expect_failure(result, exit_code, diagnostic):
    if result.returncode != exit_code or not result.stderr.startswith(diagnostic) or result.stdout:
        raise RuntimeError(f"Expected {diagnostic!r} and exit {exit_code}, got {result!r}")


def listing(executable, *args):
    result = run(executable, "list", *args)
    if result.returncode or result.stderr:
        raise RuntimeError(f"JSON listing failed: {result!r}")
    return json.loads(result.stdout)


def verify_selection(executable, xml):
    source = FIXTURES / "reader" / "tree-associated.pdf"
    expected = [
        {"index": 0, "displayName": "factur-x.xml", "mediaType": "text/xml",
         "declaredSize": len(xml), "relationship": "Alternative", "pages": []},
        {"index": 1, "displayName": "duplicate.xml", "mediaType": None,
         "declaredSize": None, "relationship": None, "pages": []},
        {"index": 2, "displayName": "duplicate.xml", "mediaType": "text/plain",
         "declaredSize": None, "relationship": "Data", "pages": []},
        {"index": 3, "displayName": "annexe-é(1).xml", "mediaType": "application/octet-stream",
         "declaredSize": None, "relationship": "Supplement", "pages": []},
    ]
    for args in [("--json", source), (source, "--json")]:
        if listing(executable, *args) != expected:
            raise RuntimeError("JSON listing did not preserve the attachment order and metadata")
    if listing(executable, "--json", FIXTURES / "no-attachment.pdf") != []:
        raise RuntimeError("Expected an empty attachment list")
    unsupported = listing(executable, "--json", FIXTURES / "reader" / "unsupported-payload.pdf")
    if [row["displayName"] for row in unsupported] != ["factur-x.xml"]:
        raise RuntimeError("An unsupported payload must remain discoverable")

    for args, payload in [(("--index", "1", source), b"tree duplicate\n"),
                          ((source, "--index", "2"), b"associated duplicate\n")]:
        result = run(executable, "extract", *args)
        if result.returncode or result.stderr or result.stdout != payload:
            raise RuntimeError(f"Indexed extraction selected the wrong attachment: {result!r}")
    expect_failure(run(executable, "extract", "--index", "4", source), 3, b"AttachmentNotFound:")
    for value in ["-1", "1.5", "invalid", "2147483648"]:
        expect_failure(run(executable, "extract", source, "--index", value), 2, b"InvalidIndex:")
    expect_failure(run(executable, "extract", "--index", "0"), 2, b"Usage:")
    expect_failure(extract(executable, source, "--index"), 3, b"AttachmentNotFound:")
    expect_failure(extract(executable, source, "FACTUR-X.XML"), 3, b"AttachmentNotFound:")


def verify_pages(executable):
    source = FIXTURES / "corpus" / "files" / "pdfbox-page-files.pdf"
    payloads = {"method.txt": b"Synthetic method.\n", "flow.csv": b"time,flow\n0,1.000\n",
                "pressure.csv": b"time,pressure\n0,2.500\n"}
    # The document-level file keeps index 0. Files found only on pages follow it.
    rows = [(row["index"], row["displayName"], row["pages"]) for row in listing(executable, "--json", source)]
    if rows != [(0, "method.txt", [1, 3]), (1, "flow.csv", [1]), (2, "pressure.csv", [3])]:
        raise RuntimeError(f"Unexpected pages in the JSON listing: {rows}")
    for index, name, _ in rows:
        for result in [extract(executable, source, name), run(executable, "extract", "--index", str(index), source)]:
            if result.returncode or result.stderr or result.stdout != payloads[name]:
                raise RuntimeError(f"Extraction of a page file failed: {result!r}")
    expect_failure(run(executable, "extract", "--index", "3", source), 3, b"AttachmentNotFound:")

    # A damaged page tree must not hide the document-level attachments.
    with TemporaryDirectory() as temp_dir:
        damaged = Path(temp_dir) / "damaged-pages.pdf"
        data = (FIXTURES / "classic-invoice.pdf").read_bytes()
        if data.count(b"/Kids [3 0 R]") != 1:
            raise RuntimeError("Expected page tree was not found")
        damaged.write_bytes(data.replace(b"/Kids [3 0 R]", b"/Kids [2 0 R]"))
        result = run(executable, "list", "--json", damaged)
        if result.returncode or not result.stderr.startswith(b"PagesUnavailable: MalformedPdf:") or \
                [(row["displayName"], row["pages"]) for row in json.loads(result.stdout)] != [("factur-x.xml", None)]:
            raise RuntimeError(f"Listing with a damaged page tree failed: {result!r}")
        result = extract(executable, damaged)
        if result.returncode or result.stderr:
            raise RuntimeError("Extraction of a document-level file must not visit pages")


def verify(executable):
    xml = (FIXTURES / "factur-x.xml").read_bytes()
    expected_hash = (FIXTURES / "factur-x.xml.sha256").read_text().split()[0]
    source = FIXTURES / "classic-invoice.pdf"
    result = extract(executable, source)
    if result.returncode or result.stderr or result.stdout != xml:
        raise RuntimeError(f"Extraction did not produce the golden XML: {result!r}")
    if hashlib.sha256(result.stdout).hexdigest() != expected_hash:
        raise RuntimeError("Extracted SHA-256 differs from the recorded hash")
    verify_selection(executable, xml)
    verify_pages(executable)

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
        output = Path(temp_dir) / "missing.pdf"
        expect_failure(run(executable, "list", "--json", output), 1, b"InputOutputError:")
        expect_failure(run(executable, "append", source, "factur-x.xml", "text/xml", FIXTURES / "factur-x.xml",
                           output), 3, b"DuplicateAttachment:")
        if output.exists():
            raise RuntimeError("A refused append published a file.")
        invalid = Path(temp_dir) / "stale-reference.pdf"
        invalid.write_bytes(data.replace(reference, b"/EF << /F 6 1 R"))
        expect_failure(extract(executable, invalid), 4, b"MalformedPdf:")

    reader = FIXTURES / "reader"
    invoice_files = [f"xref-png-{p}.pdf" for p in range(10, 16)] + [
        "object-stream.pdf", "hybrid-companion.pdf", "hybrid-empty-table.pdf", "mixed-revisions.pdf",
        "tree-associated.pdf", "catalog-only.pdf", "tree-depth-64.pdf", "forward-prev.pdf", "chained-payload.pdf",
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
          "JSON listings, page files, name and index selection, binary extraction and expected diagnostics.")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("Usage: python3 tests/smoke.py <published CLI executable>")
    verify(Path(sys.argv[1]).resolve())
