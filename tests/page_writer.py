"""Verify the WriterChecks --write-page-fixture PDF using qpdf and Poppler."""

import argparse
import math
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory

from writer import file_bytes, inspect, obj_value, qpdf, xref


# Coordinates are in PDF points, from the bottom left. The coincident line on
# page two has flat ends and therefore contributes no visible marks.
PAGES = [
    ((200.5, 120.25), [(10.5, 20.25, 100.5, 20.25, 2.5), (160, 80, 160, 105, 3)]),
    ((96, 72), [(-10, 60, 20, 60, 4), (32, 16, 64, 48, 2)]),
]
PIXELS_PER_POINT = 4


def verify_structure(pdf):
    qpdf(pdf, "--check")  # Recovery is disabled by the shared qpdf helper.
    data = pdf.read_bytes()
    header_line, marker, _ = data.split(b"\n", 2)
    assert header_line.rstrip(b"\r") == b"%PDF-1.7"
    assert marker.startswith(b"%") and sum(byte >= 128 for byte in marker) >= 4
    assert data[xref(data):].startswith(b"xref")
    state = inspect(pdf)
    header, objects = state["qpdf"]
    assert header["pdfversion"] == "1.7"
    trailer = objects["trailer"]["value"]
    assert "/Prev" not in trailer
    original_id, current_id = trailer["/ID"]
    assert isinstance(original_id, str) and original_id.startswith(("b:", "u:")) and len(original_id) > 2
    assert original_id == current_id
    assert len(state["pages"]) == len(PAGES)
    for page, ((width, height), _) in zip(state["pages"], PAGES):
        entry = obj_value(objects, page["object"])
        assert entry["/MediaBox"] == [0, 0, width, height], entry["/MediaBox"]
        assert isinstance(obj_value(objects, entry["/Resources"]), dict)
        assert page["contents"], page
    # The fixture adds the vertical rule to page one after creating page two.
    # Black strokes commute visually. Inspect their path starts to check order.
    content = b"\n".join(file_bytes(pdf, ref) for ref in state["pages"][0]["contents"])
    starts = re.findall(rb"([-+.\d]+)\s+([-+.\d]+)\s+m\b", content)
    assert [(float(x), float(y)) for x, y in starts] == [(10.5, 20.25), (160, 80)], starts


def stroke_margin(x, y, line):
    """Signed margin from the edges of a centered, flat-ended stroke."""
    x1, y1, x2, y2, width = line
    dx, dy = x2 - x1, y2 - y1
    length = math.hypot(dx, dy)
    along = ((x - x1) * dx + (y - y1) * dy) / length
    across = ((y - y1) * dx - (x - x1) * dy) / length
    return min(along, length - along, width / 2 - abs(across))


def verify_raster(pgm, page_number, size, lines):
    width, height = (round(value * PIXELS_PER_POINT) for value in size)
    with pgm.open("rb") as image:
        assert image.readline().strip() == b"P5"
        assert list(map(int, image.readline().split())) == [width, height]
        assert image.readline().strip() == b"255"
        pixels = image.read()
    assert len(pixels) == width * height

    # Inspect the entire page, allowing one pixel at stroke edges for
    # renderer rounding and antialiasing. Sample at each pixel's center.
    tolerance = 1 / PIXELS_PER_POINT
    for row in range(height):
        y = size[1] - (row + 0.5) / PIXELS_PER_POINT
        for column in range(width):
            x = (column + 0.5) / PIXELS_PER_POINT
            margin = max(stroke_margin(x, y, line) for line in lines)
            shade = pixels[row * width + column]
            if (margin > tolerance and shade != 0) or (margin < -tolerance and shade != 255):
                raise AssertionError(f"Page {page_number} at ({x}, {y}) pt: gray {shade}, stroke margin {margin:g}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pdf", type=Path)
    pdf = parser.parse_args().pdf
    verify_structure(pdf)
    with TemporaryDirectory() as work:
        prefix = Path(work) / "page"
        subprocess.run(["pdftoppm", "-r", str(72 * PIXELS_PER_POINT), "-gray", pdf, prefix], check=True)
        for number, (size, lines) in enumerate(PAGES, start=1):
            verify_raster(Path(f"{prefix}-{number}.pgm"), number, size, lines)
    print("qpdf verified both pages without recovery. Poppler rendered the expected strokes on both page sizes.")


if __name__ == "__main__":
    main()
