"""Generate synthetic reader controls and examples from Poppler and LibTIFF."""
import argparse
from pathlib import Path
import subprocess
import sys
import zlib

FIXTURES = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(FIXTURES))
from reader_cases import HEADER, PAGES, PAGE, direct, eof, stream, table, xref_stream

CATALOG = b"<< /Type /Catalog /Pages 2 0 R >>"
FREE = (0, 0, 65535)


def controls():
    # Spire layout. The first object begins two bytes after /First.
    pdf = bytearray(HEADER)
    pairs, body = bytearray(), bytearray(b"\r\n")
    rows = {0: FREE}
    for number, member in enumerate([CATALOG, PAGES, PAGE], 1):
        pairs.extend(f"{number} {len(body)} ".encode())
        body.extend(member + b"\r\n")
        rows[number] = (2, 4, number - 1)
    fields = f"/Type /ObjStm /N 3 /First {len(pairs)}".encode()
    rows[4] = direct(pdf, 4, stream(pairs + body, fields))
    rows[5] = (1, len(pdf), 0)
    eof(pdf, xref_stream(pdf, 5, rows, 6))
    yield "control-object-stream-gap", pdf

    # Microsoft printer layout in a classic table. Isolate the same tolerance
    # for the xref stream's own type 1 row in a separate control.
    for classic in (True, False):
        pdf = bytearray(HEADER)
        rows = {0: FREE}
        for number, value in enumerate([CATALOG, PAGES, PAGE], 1):
            offset = direct(pdf, number, value)[1]
            rows[number] = (1, offset - 1 if classic else offset, 0)
        if classic:
            table(pdf, rows, 4)
            yield "control-table-lf", pdf
        else:
            rows[4] = (1, len(pdf) - 1, 0)
            eof(pdf, xref_stream(pdf, 4, rows, 5))
            yield "control-xref-self-lf", pdf

    pdf = bytearray(HEADER)
    page = PAGE.replace(b"/Resources << >>", b"/Contents [4 0 R 5 0 R] /Resources << /Font << /F 6 0 R >> >>")
    image = b"q BI /W 1 /H 1 /CS /G /BPC 8 /F /Fl ID\n" + zlib.compress(b"B", 0) + b"\nEI Q"
    text = b"BT /F 10 Tf 10 20 Td (left EI right) Tj ET"
    values = [CATALOG, PAGES, page, stream(image), stream(text), b"<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>"]
    table(pdf, {0: FREE, **{i: direct(pdf, i, v) for i, v in enumerate(values, 1)}}, 7)
    yield "control-flate-contents", pdf


def generate(output):
    from PIL import Image

    output.mkdir(parents=True, exist_ok=True)
    for name, data in controls():
        (output / (name + ".pdf")).write_bytes(data)

    original = FIXTURES / "no-attachment.pdf"
    subprocess.run(["pdfseparate", original, output / "poppler-split-%d.pdf"], check=True)
    subprocess.run(["pdfunite", original, original, output / "poppler-unite-size.pdf"], check=True)

    pixels = bytes(range(256))
    tiff = output / "ramp.tiff"
    Image.frombytes("L", (16, 16), pixels).save(tiff, dpi=(72, 72))
    for flag, name in [("-d", "plain"), ("-z", "flate")]:
        subprocess.run(["tiff2pdf", "-n", flag, "-c", "Blattkern corpus", "-e", "20261217000000",
                        "-o", output / f"libtiff-{name}.pdf", tiff], check=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    generate(parser.parse_args().output)
