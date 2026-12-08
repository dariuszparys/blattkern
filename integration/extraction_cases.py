"""Small redistributable fixtures for file specification selection and decoding."""
import base64
from pathlib import Path
import sys
import zlib

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "fixtures"))
from generate import classic_pdf
from reader_cases import CATALOG, PAGE, PAGES, TREE, stream


def generate(directory):
    directory.mkdir(parents=True, exist_ok=True)
    spec = b"<< /F (  FaCtUr-X.XML ) /AFRelationship /Supplement /EF << /F 6 0 R /UF 7 0 R >> >>"
    first, second = stream(b"standard"), stream(b"unicode")
    cases = {
        "trim-control-whitespace": [CATALOG, PAGES, PAGE, b"<< /Names [(key) 5 0 R] >>",
            spec.replace(b"  FaCtUr-X.XML ", b"\\tFaCtUr-X.XML\\r"), first, second],
        "different-payloads": [CATALOG, PAGES, PAGE, TREE, spec, first, second],
        "direct-in-tree": [CATALOG, PAGES, PAGE, b"<< /Names [(key) " + spec + b"] >>", b"null", first, second],
        "direct-in-af": [b"<< /Type /Catalog /Pages 2 0 R /AF [" + spec + b"] >>", PAGES, PAGE, b"null", b"null", first, second],
        "missing-content": [CATALOG, PAGES, PAGE, TREE, b"<< /F (factur-x.xml) >>"],
        "ascii85-flate": [CATALOG, PAGES, PAGE, TREE, spec, first,
            stream(base64.a85encode(zlib.compress(b"xml bytes")) + b"~>", b"/Filter [/ASCII85Decode /FlateDecode]")],
        "asciihex-flate": [CATALOG, PAGES, PAGE, TREE, spec, first,
            stream(zlib.compress(b"xml bytes").hex().encode() + b">", b"/Filter [/ASCIIHexDecode /FlateDecode]")],
        "unsorted-tree": [CATALOG, PAGES, PAGE, b"<< /Names [(z) 5 0 R (a) 5 0 R] >>", spec, first, second],
        "associated-tie": [CATALOG.replace(b"/Pages", b"/AF [8 0 R] /Pages"), PAGES, PAGE,
            b"<< /Names [(a) 5 0 R (b) 8 0 R] >>", spec, first, second,
            b"<< /F (FACTUR-X.XML) /AFRelationship /Data /EF << /F 6 0 R >> >>"],
        "pdf-1.3": [CATALOG, PAGES, PAGE, TREE, spec, first, second],
    }
    for name, objects in cases.items():
        pdf = classic_pdf(objects)
        if name == "pdf-1.3":
            pdf[:8] = b"%PDF-1.3"
        (directory / (name + ".pdf")).write_bytes(pdf)
