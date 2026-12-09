"""Verify the ink on the public two-page fixture with Poppler's rasterizer."""

import math
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory


WIDTH, HEIGHT = 595.28, 841.89
SCALE = 4  # 288 dpi, four pixels per PDF point.

# Ink extents in PDF points (left, bottom, right, top). These come from the
# pinned Lato glyf bounds and hmtx advances at the fixture sizes, without kerning.
# In particular, the ink of the euro ends just before the 540 pt pen endpoint.
PAGE_INK = (
    {
        "heading": (43.464, 787.080, 360.752, 802.408),
        "rule": (42, 769.5, 540, 770.5),
        "spacing probe": (42.170, 750, 78.339, 758.024),
    },
    {
        "Tax": (42.165, 774.912, 59.314, 782.881),
        "tax amount": (509.745, 773.510, 539.818, 782.970),
        "Total": (42.165, 734.912, 65.930, 743.101),
        "total amount": (488.333, 733.510, 539.818, 742.970),
        "long run": (50.220, 650.25, 539.958, 650.797),
    },
)


def pixel_box(box):
    left, bottom, right, top = box
    return tuple(round(v * SCALE) for v in (left, HEIGHT - top, right, HEIGHT - bottom))


def crop_rows(ink, width, left, top, right, bottom):
    return [ink[y * width + left:y * width + right] for y in range(top, bottom)]


def check_ink_extents(ink, width, page):
    remaining = bytearray(ink)
    for label, box in PAGE_INK[page - 1].items():
        expected = left, top, right, bottom = pixel_box(box)
        occupied = []
        for y in range(top - 1, bottom + 1):
            crop_left = left - 1
            start = y * width + crop_left
            stop = y * width + right + 1
            row = ink[start:stop]
            first = row.find(1)
            if first >= 0:
                occupied.append((crop_left + first, y, crop_left + row.rfind(1) + 1, y + 1))
            remaining[start:stop] = bytes(stop - start)
        assert occupied, f"Page {page}: no ink for {label}"
        lefts, tops, rights, bottoms = zip(*occupied)
        actual = min(lefts), min(tops), max(rights), max(bottoms)
        assert all(abs(a - e) <= 1 for a, e in zip(actual, expected)), (
            f"Page {page}: {label} ink bounds {actual}, expected {expected} within one pixel")
    extra = remaining.find(1)
    assert extra < 0, f"Page {page}: unexpected ink at pixel ({extra % width}, {extra // width})"


def check_heading_and_rule(ink, width):
    # A horizontal slice through the accents must cross two distinct dots.
    # The pen positions below are the summed Lato advances before each vowel.
    row = math.floor((HEIGHT - 800.5) * SCALE) * width
    for letter, pen in (("ü (für)", 121.840), ("ü (Müller)", 155.536),
                        ("ä (Bäcker)", 204.352), ("ö (Söhne)", 270.608)):
        start = row + math.floor(pen * SCALE)
        dots = re.findall(b"\x01+", ink[start:start + 35])
        assert len(dots) == 2 and all(4 <= len(dot) <= 10 for dot in dots), f"Missing dots on {letter}"

    # All three spaces (including NBSP) leave the middle of the probe blank.
    gap = crop_rows(ink, width, *pixel_box((56, 749, 64, 759)))
    assert not any(1 in row for row in gap), "Visible ink in the three-space gap"

    left, top, right, bottom = pixel_box(PAGE_INK[0]["rule"])
    rows = crop_rows(ink, width, left + 1, top - 1, right - 1, bottom + 1)
    for x, column in enumerate(zip(*rows), start=left + 1):
        assert abs(sum(column) - SCALE) <= 1, f"Broken or wrong-width rule at pixel {x}"


def check_amounts_and_long_run(ink, width):
    # Between 2 and 6 pt above each baseline, a slice through the euro's
    # open side must cross both horizontal bars, with white between them.
    x = math.floor(537.25 * SCALE)
    for baseline in (775, 735):
        top = math.floor((HEIGHT - baseline - 6) * SCALE)
        start = top * width + x
        bars = re.findall(b"\x01+", ink[start:start + 4 * SCALE * width:width])
        assert len(bars) == 2 and all(1 <= len(bar) <= 4 for bar in bars), f"Euro bars at {baseline} pt"

    # Each Wi pair spans less than one point. Even at this tiny size the
    # letters must remain visible through the interior of the whole run.
    left, top, right, bottom = pixel_box(PAGE_INK[1]["long run"])
    rows = crop_rows(ink, width, left, top - 1, right, bottom + 1)
    occupied_columns = bytes(any(column) for column in zip(*rows))
    assert bytes(SCALE + 1) not in occupied_columns, "Gap in the long mixed-width run"


def verify_raster(pdf):
    with TemporaryDirectory() as work:
        prefix = Path(work) / "text"
        subprocess.run(["pdftoppm", "-r", str(72 * SCALE), "-gray", pdf, prefix], check=True)
        for page in (1, 2):
            with Path(f"{prefix}-{page}.pgm").open("rb") as raster:
                assert raster.readline().strip() == b"P5"
                width, height = map(int, raster.readline().split())
                assert (width, height) == (math.ceil(WIDTH * SCALE), math.ceil(HEIGHT * SCALE))
                assert raster.readline().strip() == b"255"
                # Count a pixel with at least 25% black coverage as ink.
                ink = raster.read().translate(bytes(i < 192 for i in range(256)))
            assert len(ink) == width * height, f"Truncated raster on page {page}"
            check_ink_extents(ink, width, page)
            if page == 1:
                check_heading_and_rule(ink, width)
            else:
                check_amounts_and_long_run(ink, width)
