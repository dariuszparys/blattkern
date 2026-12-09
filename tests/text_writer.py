"""Verify the searchable two-page fixture using qpdf and Poppler."""

import argparse
from math import isclose
from pathlib import Path
import re
import struct
from xml.etree import ElementTree

from writer import FIXTURES, file_bytes, inspect, obj_value, qpdf, run


TITLE = r"Rechnung für Müller (ß) \ #1"
AMOUNT = "1.234,56\u00a0€"
PAGES = [
    [(TITLE, 16, 42, 790), ("Wi  \u00a0iW", 11, 42, 750)],
    [("Total", 11, 42, 735), (AMOUNT, 11, None, 735), ("Wi" * 512, 0.75, None, 650.25)],
]
# Glyph indices and hmtx advances in the pinned 2,000-unit Lato face.
LATO = {" ": (2, 512), "\u00a0": (2, 512), "W": (41, 2071), "i": (98, 480),
        "ü": (2497, 1115), "€": (360, 1160), "ß": (122, 1160), "\\": (329, 904)}


def cid_widths(entries):
    widths = {}
    items = iter(entries)
    for first in items:
        entry = next(items)
        if isinstance(entry, list):
            widths.update(enumerate(entry, first))
        else:
            width = next(items)
            widths.update(dict.fromkeys(range(first, entry + 1), width))
    return widths


def font_maps(pdf, objects, ref):
    font = obj_value(objects, ref)
    assert font["/Subtype"] == "/Type0" and font["/Encoding"] == "/Identity-H", font
    [descendant] = obj_value(objects, font["/DescendantFonts"])
    cid = obj_value(objects, descendant)
    assert cid["/Subtype"] == "/CIDFontType2", cid
    descriptor = obj_value(objects, cid["/FontDescriptor"])
    assert file_bytes(pdf, descriptor["/FontFile2"]) == (FIXTURES / "fonts/Lato-Regular.ttf").read_bytes()
    # Check every registered PDF font and descriptor, including unreferenced objects.
    dictionaries = [o["value"] for o in objects.values() if isinstance(o.get("value"), dict)]
    assert sum(o.get("/Subtype") == "/Type0" for o in dictionaries) == 1
    assert sum("/FontFile2" in o for o in dictionaries) == 1

    unicode_map = {}
    cmap = file_bytes(pdf, font["/ToUnicode"])
    for block in re.findall(rb"\bbeginbfchar\b(.*?)\bendbfchar\b", cmap, re.S):
        for code, destination in re.findall(rb"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>", block):
            unicode_map[int(code, 16)] = bytes.fromhex(destination.decode()).decode("utf-16-be")
    glyphs = file_bytes(pdf, cid["/CIDToGIDMap"])
    return unicode_map, glyphs, cid_widths(obj_value(objects, cid["/W"]))


def verify(pdf):
    qpdf(pdf, "--check")  # Suppress recovery so broken files cannot silently pass.
    state = inspect(pdf)
    _, objects = state["qpdf"]
    assert len(state["pages"]) == len(PAGES)
    shared_font = None
    for index, (page, expected) in enumerate(zip(state["pages"], PAGES)):
        entry = obj_value(objects, page["object"])
        assert entry["/MediaBox"] == [0, 0, 595.28, 841.89]
        resources = obj_value(objects, entry["/Resources"])
        [(name, ref)] = obj_value(objects, resources["/Font"]).items()
        if shared_font is None:
            assert isinstance(ref, str) and ref.endswith(" R"), ref
            shared_font = ref
            unicode_map, glyphs, widths = font_maps(pdf, objects, ref)
        assert ref == shared_font, "Pages reference different fonts"

        content = b"\n".join(file_bytes(pdf, stream) for stream in page["contents"])
        paint = re.findall(rb"\b(Tj|S)\b", content)
        assert paint == ([b"Tj", b"S", b"Tj"] if index == 0 else [b"Tj"] * 3), paint
        runs = re.findall(rb"(/\S+)\s+([\d.]+)\s+Tf\s+1\s+0\s+0\s+1\s+([-\d.]+)\s+([-\d.]+)\s+Tm"
                          rb"\s*<([\da-fA-F\s]+)>\s*Tj", content)
        assert len(runs) == len(expected), content
        for (resource, size, x, y, encoded), (text, point_size, left, baseline) in zip(runs, expected):
            assert resource.decode() == name and float(size) == point_size
            assert isclose(float(y), baseline, abs_tol=0.01), (y, baseline)
            codes = [code for (code,) in struct.iter_unpack(">H", bytes.fromhex(encoded.decode()))]
            assert "".join(unicode_map[code] for code in codes) == text
            for char, code in zip(text, codes):
                if char in LATO:
                    gid, advance = LATO[char]
                    assert struct.unpack_from(">H", glyphs, code * 2)[0] == gid, (char, gid)
                    assert widths[code] == advance / 2, (char, widths[code])
            if left is None:
                # The right edge is the pen endpoint, including the final advance.
                end = float(x) + point_size * sum(widths[code] for code in codes) / 1000
                assert isclose(end, 540, abs_tol=0.01), end
            else:
                assert isclose(float(x), left, abs_tol=0.01), (x, left)

    # Poppler can collapse successive spaces and NBSP in ordinary extraction.
    xml = ElementTree.fromstring(run("pdftotext", "-enc", "UTF-8", "-bbox", pdf, "-"))
    first, second = xml.findall(".//{*}page")
    assert TITLE in " ".join(w.text for w in first.findall("{*}word"))
    words = second.findall("{*}word")
    assert re.search(r"Total\s+1\.234,56\s*€", " ".join(w.text for w in words))
    [long_word] = [w for w in words if w.text == "Wi" * 512]
    assert isclose(float(long_word.get("xMax")), 540, abs_tol=0.01)
    # Poppler gives yMin from the top of the page to the top of the font box.
    ascent = 0.75 * 1974 / 2000
    baseline = float(second.get("height")) - float(long_word.get("yMin")) - ascent
    assert isclose(baseline, 650.25, abs_tol=0.01), baseline


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pdf", type=Path)
    verify(parser.parse_args().pdf)
    print("Verified the shared Lato program, glyphs, Unicode, paint order, baselines and right edges.")
