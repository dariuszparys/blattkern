"""Reproduce the synthetic PDFs from factur-x.xml using Python's standard library.

The checked-in reader/forward-prev.pdf is a linearized copy of classic-invoice.pdf.
Regenerate it by passing --linearize with pikepdf 9.11.0 (qpdf 12.2.0) installed.
"""

import argparse
from pathlib import Path

from reader_cases import reader_cases


def classic_pdf(objects):
    pdf = bytearray(b"%PDF-1.7\n%\xe2\xe3\xcf\xd3\n")
    offsets = []
    for number, body in enumerate(objects, start=1):
        offsets.append(len(pdf))
        pdf.extend(f"{number} 0 obj\n".encode("ascii") + body + b"\nendobj\n")

    startxref = len(pdf)
    size = len(objects) + 1
    pdf.extend(f"xref\n0 {size}\n".encode("ascii") + b"0000000000 65535 f \n")
    for offset in offsets:
        pdf.extend(f"{offset:010d} 00000 n \n".encode("ascii"))
    pdf.extend(f"trailer\n<< /Size {size} /Root 1 0 R >>\nstartxref\n{startxref}\n%%EOF\n".encode("ascii"))
    return pdf


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--linearize", action="store_true", help="also regenerate the qpdf fixture")
    options = parser.parse_args()
    directory = Path(__file__).resolve().parent
    xml = (directory / "factur-x.xml").read_bytes()
    pages = [
        b"<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> >>",
    ]
    invoice = classic_pdf([
        b"<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles 4 0 R >> >>",
        *pages,
        b"<< /Names [(factur-x.xml) 5 0 R] >>",
        b"<< /Type /Filespec /F (factur-x.xml) /EF << /F 6 0 R >> >>",
        f"<< /Type /EmbeddedFile /Subtype /text#2Fxml /Length {len(xml)} >>\nstream\n".encode("ascii")
        + xml + b"\nendstream",
    ])
    empty = classic_pdf([b"<< /Type /Catalog /Pages 2 0 R >>", *pages])
    (directory / "classic-invoice.pdf").write_bytes(invoice)
    (directory / "no-attachment.pdf").write_bytes(empty)
    (directory / "truncated.pdf").write_bytes(invoice[:invoice.rindex(b"startxref")])
    reader_directory = directory / "reader"
    reader_directory.mkdir(exist_ok=True)
    for name, pdf in reader_cases(xml, classic_pdf).items():
        (reader_directory / name).write_bytes(pdf)
    if options.linearize:
        import pikepdf

        linearized = reader_directory / "forward-prev.pdf"
        with pikepdf.open(directory / "classic-invoice.pdf") as document:
            document.save(linearized, linearize=True, compress_streams=False, deterministic_id=True)
        with pikepdf.open(linearized) as document:
            if not document.is_linearized or not document.check_linearization():
                raise ValueError("qpdf linearization check failed")
