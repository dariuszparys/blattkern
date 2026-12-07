"""Reproduce the three synthetic PDFs from the adjacent golden XML file."""

from pathlib import Path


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
