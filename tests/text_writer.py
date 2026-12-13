"""Verify the searchable two-page fixture using qpdf and Poppler."""

import argparse
from hashlib import sha256
from itertools import islice
from pathlib import Path
import re
import struct
import zlib
from xml.etree import ElementTree

from text_raster import verify_raster
from writer import FIXTURES, file_bytes, inspect, obj_value, qpdf, run


TITLE = r"Rechnung für Müller, Bäcker & Söhne (ß) \ #1"
SPACING = "Wi  \u00a0iW"
AMOUNT = "1.234,56\u00a0€"
PAGES = [
    [(TITLE, 16, 42, 790), (SPACING, 11, 42, 750)],
    [("Tax", 11, 42, 775), ("9,00\u00a0€", 11, None, 775),
     ("Total", 11, 42, 735), (AMOUNT, 11, None, 735), ("Wi" * 512, 0.75, None, 650.25)],
]
PAGE_WIDTH, PAGE_HEIGHT = 595.28, 841.89
RIGHT_EDGE = 540
# Nominal glyph IDs and hmtx advances from the original Lato, in 2,000 units/em.
# Reproduce a character's pair with hb-shape --shapers=fallback --no-glyph-names.
LATO = {
    " ": (2, 512), "\u00a0": (2, 512), "#": (370, 1160), "&": (351, 1424),
    "(": (336, 534), ")": (337, 534), ",": (311, 454), ".": (314, 472),
    "0": (399, 1160), "1": (400, 1160), "2": (401, 1160), "3": (402, 1160),
    "4": (403, 1160), "5": (404, 1160), "6": (1141, 1160), "9": (406, 1160),
    "B": (6, 1293), "M": (24, 1857), "R": (33, 1253), "S": (34, 1085),
    "T": (36, 1181), "W": (41, 2071), "\\": (329, 904), "a": (45, 994),
    "c": (49, 955), "e": (59, 1056), "f": (61, 701), "g": (93, 1040),
    "h": (95, 1116), "i": (98, 480), "k": (104, 1016), "l": (1140, 472),
    "n": (109, 1116), "o": (111, 1134), "r": (117, 728), "t": (124, 717),
    "u": (134, 1115), "x": (138, 996), "ß": (122, 1160), "ä": (2204, 994),
    "ö": (2392, 1134), "ü": (2497, 1115), "€": (360, 1160),
}


def advance(text, size):
    return sum(LATO[char][1] for char in text) * size / 2000


def check_points(actual, expected, label):
    assert abs(actual - expected) <= 0.01, f"{label}: expected {expected:g} pt, got {actual:g} pt"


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


def check_subset(original, subset, unicode_map, glyphs):
    """Compare every retained outline and metric with Lato, following remapped component IDs."""
    def tables(data):
        count = struct.unpack_from(">H", data, 4)[0]
        return {tag: data[start:start + size] for tag, _, start, size
                in struct.iter_unpack(">4sIII", data[12:12 + 16 * count])}

    def outline(font, gid):
        assert struct.unpack_from(">H", font[b"head"], 50)[0] == 1
        start, end = struct.unpack_from(">II", font[b"loca"], 4 * gid)
        return font[b"glyf"][start:end]

    source, embedded = tables(original), tables(subset)
    assert 0 < len(subset) < len(original) // 10
    assert set(unicode_map.values()) == set(LATO)
    assert len(glyphs) == 2 * (1 + len(unicode_map)) and glyphs[:2] == bytes(2)
    pending = [(0, 0)] + [(LATO[char][0], struct.unpack_from(">H", glyphs, 2 * code)[0])
                          for code, char in unicode_map.items()]
    mapped = {}
    while pending:
        old, new = pending.pop()
        if old in mapped:
            assert mapped[old] == new, (old, new)
            continue
        mapped[old] = new
        assert source[b"hmtx"][4 * old:4 * old + 4] == embedded[b"hmtx"][4 * new:4 * new + 4]
        expected = bytearray(outline(source, old))
        actual = outline(embedded, new)
        if expected and struct.unpack_from(">h", expected)[0] < 0:
            pos = 10
            while True:
                flags, child = struct.unpack_from(">HH", expected, pos)
                replacement = struct.unpack_from(">H", actual, pos + 2)[0]
                pending.append((child, replacement))
                struct.pack_into(">H", expected, pos + 2, replacement)
                if not flags & 0x20:
                    break
                pos += (8 if flags & 1 else 6) + {0: 0, 8: 2, 64: 4, 128: 8}[flags & 0xc8]
        assert actual == expected, (old, new)
    count = struct.unpack_from(">H", embedded[b"maxp"], 4)[0]
    assert sorted(mapped.values()) == list(range(count))


# Decoded stream SHA-256 values from the uncompressed fixture at 19462b4.
# The small CIDToGIDMap costs less to store directly than with a filter.
def check_streams(pdf, objects):
    expected = {
        "4 0 R": ("c3c79ebe69ad402aabfa93be4a3b2e4a3b7d437d9db5111fd21b10389faa2280", True),
        "6 0 R": ("2e3d898b600772271d423e228b09ec69d76c0e149fa72759ebb0d69b5843d2d3", True),
        "10 0 R": ("fa199ac8f2257d50909a00b2625f9f71622d556893b598e17e3a5d47b5aae4ad", True),
        "11 0 R": ("67b3d701bbe38fc417cdeb04ceb969190aead35a3408e0e664801dad5de72093", False),
        "12 0 R": ("802d74e56f3707eb866cd56d5aa566380e720d2916cbeb843aad579729b29786", True),
    }
    data = pdf.read_bytes()
    for ref, (digest, compressed) in expected.items():
        entries = objects["obj:" + ref]["stream"]["dict"]
        raw = qpdf(pdf, "--show-object=" + ref.split()[0], "--raw-stream-data")
        assert entries["/Length"] == len(raw) and b"\nstream\n" + raw + b"\nendstream\n" in data, ref
        decoded = file_bytes(pdf, ref)
        assert sha256(decoded).hexdigest() == digest, ref
        if compressed:
            assert entries["/Filter"] == "/FlateDecode" and len(raw) + len(b" /Filter /FlateDecode") < len(decoded)
            inflater = zlib.decompressobj()
            assert inflater.decompress(raw) == decoded and inflater.eof and not inflater.unused_data, ref
        else:
            assert "/Filter" not in entries and raw == decoded, ref


def font_maps(pdf, objects, ref):
    font = obj_value(objects, ref)
    assert font["/Subtype"] == "/Type0" and font["/Encoding"] == "/Identity-H", font
    [descendant] = obj_value(objects, font["/DescendantFonts"])
    cid = obj_value(objects, descendant)
    assert cid["/Subtype"] == "/CIDFontType2", cid
    descriptor = obj_value(objects, cid["/FontDescriptor"])
    original = (FIXTURES / "fonts/Lato-Regular.ttf").read_bytes()
    assert sha256(original).hexdigest() == "d636e4683231f931eda222d588e944d082bfd3bdba02f928bee461c0f185b251"
    subset = file_bytes(pdf, descriptor["/FontFile2"])
    assert re.fullmatch(r"/[A-Z]{6}\+Lato-Regular", descriptor["/FontName"])
    assert descriptor["/FontName"] == font["/BaseFont"] == cid["/BaseFont"]
    # Include any unreferenced font, descriptor or font-program stream.
    dictionaries = [o["value"] for o in objects.values() if isinstance(o.get("value"), dict)]
    assert sum(o.get("/Subtype") == "/Type0" for o in dictionaries) == 1
    assert sum("/FontFile2" in o for o in dictionaries) == 1
    assert [o["stream"]["dict"]["/Length1"] for o in objects.values()
            if "/Length1" in o.get("stream", {}).get("dict", {})] == [len(subset)]

    unicode_map = {}
    cmap = file_bytes(pdf, font["/ToUnicode"])
    for block in re.findall(rb"\bbeginbfchar\b(.*?)\bendbfchar\b", cmap, re.S):
        for code, destination in re.findall(rb"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>", block):
            unicode_map[int(code, 16)] = bytes.fromhex(destination.decode()).decode("utf-16-be")
    glyphs = file_bytes(pdf, cid["/CIDToGIDMap"])
    check_subset(original, subset, unicode_map, glyphs)
    return unicode_map, cid_widths(obj_value(objects, cid["/W"]))


def verify_structure(pdf):
    qpdf(pdf, "--check")  # Suppress recovery so broken files cannot silently pass.
    state = inspect(pdf)
    _, objects = state["qpdf"]
    check_streams(pdf, objects)
    assert len(state["pages"]) == len(PAGES)
    shared_font = None
    for index, (page, expected) in enumerate(zip(state["pages"], PAGES)):
        entry = obj_value(objects, page["object"])
        assert entry["/MediaBox"] == [0, 0, PAGE_WIDTH, PAGE_HEIGHT]
        resources = obj_value(objects, entry["/Resources"])
        [(name, ref)] = obj_value(objects, resources["/Font"]).items()
        if shared_font is None:
            assert isinstance(ref, str) and ref.endswith(" R"), ref
            shared_font = ref
            unicode_map, widths = font_maps(pdf, objects, ref)
        assert ref == shared_font, "Pages reference different fonts"

        content = b"\n".join(file_bytes(pdf, stream) for stream in page["contents"])
        paint = re.findall(rb"\b(Tj|S)\b", content)
        assert paint == ([b"Tj", b"S", b"Tj"] if index == 0 else [b"Tj"] * len(expected)), paint
        runs = re.findall(rb"(/\S+)\s+([\d.]+)\s+Tf\s+1\s+0\s+0\s+1\s+([-\d.]+)\s+([-\d.]+)\s+Tm"
                          rb"\s*<([\da-fA-F\s]+)>\s*Tj", content)
        assert len(runs) == len(expected), content
        for (resource, size, x, y, encoded), (text, point_size, left, baseline) in zip(runs, expected):
            assert resource.decode() == name and float(size) == point_size
            check_points(float(y), baseline, "Text matrix baseline")
            codes = [code for (code,) in struct.iter_unpack(">H", bytes.fromhex(encoded.decode()))]
            assert [unicode_map[code] for code in codes] == list(text), f"ToUnicode for {text[:50]!r}"
            if text == SPACING:
                # Positions 2 and 4 share an outline but encode different scalars.
                assert codes[2] != codes[4], "Space and NBSP must have distinct PDF codes"
            for char, code in zip(text, codes):
                _, font_units = LATO[char]
                assert widths[code] == font_units / 2, (char, widths[code])
            start = left if left is not None else RIGHT_EDGE - advance(text, point_size)
            check_points(float(x), start, "Text matrix X")


def verify_poppler(pdf):
    # Poppler segments whitespace into words. verify_structure checks exact scalars.
    xml = ElementTree.fromstring(run("pdftotext", "-enc", "UTF-8", "-bbox", pdf, "-"))
    pages = xml.findall(".//{*}page")
    assert len(pages) == len(PAGES), f"Expected two pages, got {len(pages)}"
    for number, (page, runs) in enumerate(zip(pages, PAGES), 1):
        check_points(float(page.attrib["width"]), PAGE_WIDTH, f"Page {number} width")
        height = float(page.attrib["height"])
        check_points(height, PAGE_HEIGHT, f"Page {number} height")
        words = iter(page.findall("{*}word"))
        for text, size, left, baseline in runs:
            start = left if left is not None else RIGHT_EDGE - advance(text, size)
            matches = list(re.finditer(r"\S+", text))
            run_words = list(islice(words, len(matches)))
            assert [w.text for w in run_words] == [m.group() for m in matches], (
                f"Unexpected Poppler text on page {number} for {text[:50]!r}")
            for word, match in zip(run_words, matches):
                label = f"Page {number}, {match.group()[:30]!r}"
                x_min, x_max = float(word.attrib["xMin"]), float(word.attrib["xMax"])
                check_points(x_min, start + advance(text[:match.start()], size), label + " start")
                check_points(x_max, start + advance(text[:match.end()], size), label + " end")
                # yMin is measured from the top of the page to the top of the font box.
                actual_baseline = height - float(word.attrib["yMin"]) - size * 1974 / 2000
                check_points(actual_baseline, baseline, label + " baseline")
            observed_advance = float(run_words[-1].attrib["xMax"]) - float(run_words[0].attrib["xMin"])
            check_points(observed_advance, advance(text, size), f"Page {number}, {text[:30]!r} advance")
        assert next(words, None) is None, f"Page {number} contains unexpected extra words"


def verify(pdf):
    verify_structure(pdf)
    verify_poppler(pdf)
    verify_raster(pdf)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pdf", type=Path)
    verify(parser.parse_args().pdf)
    print("Verified both A4 pages, shared Lato font, exact Unicode, text placement and rendered output.")
