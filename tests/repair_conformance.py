"""Validate carrier inspection and incremental repairs against the pinned veraPDF PDF/A-3b profile."""
import os
from pathlib import Path
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from xml.sax.saxutils import escape

from handoff_conformance import VERAPDF_IMAGE

ROOT = Path(__file__).resolve().parents[1]
CARRIER = ROOT / "pilot/fixtures/carrier.pdf"
FONT_CASES = {
    # Original BaseFont, program PostScript name, advance of A in thousandths of an em
    "font": ("Lato-Regular", "Lato-Regular", "677"),
    "font-regular-alias": ("Lato", "Lato-Regular", "677"),
    "font-bold-alias": ("Lato,Bold", "Lato-Bold", "694.5"),
}
# The carrier declares A 16 units too wide and C 17.875 too narrow. B agrees with the program.
# The Bold run and the second line follow without a new position.
WIDTH_TEXT = (b"q BT /Regular 24 Tf 100 100 Td (AABA) Tj [(A) 120 (BA) -30.5 (C)] TJ /Bold 24 Tf (AB) Tj "
              b"/Regular 24 Tf (CA) Tj 0 -32 Td (ACB) Tj ET Q\n")
WIDTH_CORRECTED = (b"q BT /Regular 24 Tf 100 100 Td [(A) -16 (A) -16 (BA) -16] TJ [(A) -16 120 (BA) -16 -30.5 (C) 17.875] TJ "
                   b"/Bold 24 Tf (AB) Tj /Regular 24 Tf [(C) 17.875 (A) -16] TJ 0 -32 Td [(A) -16 (C) 17.875 (B)] TJ ET Q\n")
WIDTHS = (b"/Widths [ 693 646.5 650.125 ]", b"/Widths [ 677 646.5 668 ]")


def append_fixture_objects(data, objects, prefix=b""):
    """Append to the pinned pilot carrier. Preserve its catalog, information and document ID."""
    previous = int(re.findall(rb"startxref\s+(\d+)", data)[-1])
    output = bytearray(data + b"\n")
    offsets = {}
    for number, body in sorted(objects.items()):
        offsets[number] = len(output)
        output.extend(prefix + f"{number} 0 obj\n".encode() + body + b"\nendobj\n")
    xref = len(output)
    output.extend(b"xref\n")
    for number, offset in offsets.items():
        output.extend(f"{number} 1\n{offset:010} 00000 n \n".encode())
    size = max(25, max(offsets) + 1, *(int(size) for size in re.findall(rb"/Size (\d+)", data)))
    output.extend(f"trailer\n<< /Size {size} /Root 2 0 R /Info 22 0 R /Prev {previous} ".encode())
    output.extend(b"/ID [(7ecb16bb557e27a19cc2ae5766c3aac9)(7ecb16bb557e27a19cc2ae5766c3aac9)] >>\n")
    output.extend(f"startxref\n{xref}\n%%EOF\n".encode())
    return bytes(output)


def dictionary(number):
    return subprocess.check_output(["qpdf", f"--show-object={number}", CARRIER]).strip()


def with_entry(original, entry):
    assert original.endswith(b">>")
    return original[:-2] + b" " + entry + b" >>"


def stream(header, content):
    return with_entry(header, f"/Length {len(content)}".encode()) + b"\nstream\n" + content + b"\nendstream"


def cases():
    catalog, resources, page = map(dictionary, [2, 5, 7])
    image = b"<< /Type /XObject /Subtype /Image /ColorSpace /DeviceRGB /Width 1 /Height 1 /BitsPerComponent 8 /Interpolate true >>"
    result = {
        # A searchable scan needs only its image repaired. The OCR layer must survive without an embedded font.
        "image": ("6.2.8", {5: resources.replace(b"/XObject << >>", b"/XObject << /Pic 25 0 R >>"),
                            7: page.replace(b"/Contents 6 0 R", b"/Contents [6 0 R 26 0 R]"),
                            20: with_entry(dictionary(20), b"/Scan 27 0 R"),
                            25: stream(image, bytes(3)),
                            26: stream(b"<< >>", b"q 10 0 0 10 0 0 cm /Pic Do Q\nq BT 3 Tr /Scan 12 Tf 72 72 Td (AAA) Tj ET Q\n"),
                            27: b"<< /Type /Font /Subtype /TrueType /BaseFont /Scan /FirstChar 65 /LastChar 65 "
                                b"/Widths [677] /Encoding /WinAnsiEncoding /FontDescriptor 28 0 R >>",
                            28: b"<< /Type /FontDescriptor /FontName /Scan /Flags 32 /Ascent 957 /Descent -239 "
                                b"/ItalicAngle 0 /FontBBox [-500 -239 1400 957] /CapHeight 710 /StemV 90 >>"}),
        "annotation": ("6.3.2", {7: with_entry(page, b"/Annots [25 0 R]"),
                                 25: b"<< /Type /Annot /Subtype /Link /Rect [0 0 0 0] /F 0 >>"}),
        "javascript": ("6.5.1", {2: with_entry(catalog, b"/OpenAction 25 0 R"),
                                 25: b"<< /Type /Action /S /JavaScript /JS () >>"}),
        "launch": ("6.5.1", {2: with_entry(catalog, b"/OpenAction 25 0 R"),
                             25: b"<< /Type /Action /S /Launch /F (sample.txt) >>"}),
    }
    for name, (base, postscript, width) in FONT_CASES.items():
        objects = {
            7: page.replace(b"/Contents 6 0 R", b"/Contents [6 0 R 26 0 R]"),
            20: with_entry(dictionary(20), b"/Test 25 0 R"),
            25: (f"<< /Type /Font /Subtype /TrueType /BaseFont /{base} /FirstChar 65 /LastChar 65 "
                 f"/Widths [{width}] /Encoding /WinAnsiEncoding >>").encode(),
            26: stream(b"<< >>", b"q BT /Test 24 Tf 100 100 Td (AAA) Tj ET Q\n"),
        }
        if base != postscript:
            objects[25] = with_entry(objects[25], b"/FontDescriptor 27 0 R")
            flags, weight = (262176, 700) if base.endswith(",Bold") else (32, 400)
            objects[27] = (f"<< /Type /FontDescriptor /FontName /{base} /Flags {flags} /FontWeight {weight} "
                           "/FontFamily (Lato) /FontStretch /Normal /XHeight 460 /AvgWidth 570 /MaxWidth 1400 "
                           "/MissingWidth 321 /Ascent 987 /Descent -213 "
                           "/ItalicAngle 0 /FontBBox [-547 -269 1343 1079] /CapHeight 717 /StemV 90 >>").encode()
        result[name] = ("6.2.11.4.1", objects)
    # 65 means A in Regular and B in Bold. Both runs also use unmodified base codes.
    result["differences"] = ("6.2.11.4.1", {
        7: page.replace(b"/Contents 6 0 R", b"/Contents [6 0 R 26 0 R]"),
        20: with_entry(dictionary(20), b"/Regular 25 0 R /Bold 27 0 R"),
        25: b"<< /Type /Font /Subtype /TrueType /BaseFont /Lato-Regular /FirstChar 65 /LastChar 67 "
            b"/Widths [677 646.5 528] /Encoding << /BaseEncoding /WinAnsiEncoding /Differences [65 /A 67 /eacute] >> >>",
        26: stream(b"<< >>", b"q BT /Regular 24 Tf 100 100 Td (ABC) Tj /Bold 24 Tf 0 -32 Td (@AC) Tj ET Q\n"),
        27: b"<< /Type /Font /Subtype /TrueType /BaseFont /Lato-Bold /FirstChar 64 /LastChar 67 "
            b"/Widths [694.5 658.5 0 661.5] /Encoding << /BaseEncoding /WinAnsiEncoding /Differences [64 /A /B] >> >>",
    })
    result["width"] = ("6.2.11.4.1", {
        7: page.replace(b"/Contents 6 0 R", b"/Contents [6 0 R 26 0 R]"),
        20: with_entry(dictionary(20), b"/Regular 25 0 R /Bold 27 0 R"),
        25: b"<< /Type /Font /Subtype /TrueType /BaseFont /Lato-Regular /FirstChar 65 /LastChar 67 "
            b"/Widths [693 646.5 650.125] /Encoding /WinAnsiEncoding >>",
        26: stream(b"<< >>", WIDTH_TEXT),
        27: b"<< /Type /Font /Subtype /TrueType /BaseFont /Lato-Bold /FirstChar 65 /LastChar 66 "
            b"/Widths [694.5 658.5] /Encoding /WinAnsiEncoding >>",
    })
    return result


def check_font(original, fixed, font, base, number, widths=None):
    # Follow the effective references. The original alias and descriptor remain in the byte prefix.
    body = subprocess.check_output(["qpdf", f"--show-object={number}", fixed])
    assert b"/BaseFont /" + font.stem.encode() + b" " in body, body
    descriptor = re.search(rb"/FontDescriptor (\d+) 0 R", body)[1].decode()
    fields = subprocess.check_output(["qpdf", f"--show-object={descriptor}", fixed])
    assert b"/FontName /" + font.stem.encode() + b" " in fields, fields
    if base == font.stem:
        # The exact-name fixtures start without descriptors. In qpdf's canonical
        # dictionary form the new reference should be the only change.
        before = subprocess.check_output(["qpdf", f"--show-object={number}", original])
        if widths:
            assert before.count(widths[0]) == 1, before
            before = before.replace(*widths)
        assert re.sub(rb"/FontDescriptor \d+ 0 R ", b"", body) == before, body
    else:
        assert b"/FontWeight " + (b"700 " if base.endswith(",Bold") else b"400 ") in fields, fields
        flags = int(re.search(rb"/Flags (\d+)", fields)[1])
        assert bool(flags & (1 << 18)) == base.endswith(",Bold"), fields
        assert not re.search(rb"/(FontFamily|FontStretch|XHeight|AvgWidth|MaxWidth|MissingWidth)\b", fields), fields
    program = re.search(rb"/FontFile2 (\d+) 0 R", fields)[1].decode()
    assert subprocess.check_output(["qpdf", f"--show-object={program}", "--filtered-stream-data", fixed]) == font.read_bytes()


def check_rendering(original, fixed, fonts):
    # Only the independent renderer resolves a local font for the unembedded baseline.
    config = original.parent / "fonts.conf"
    cache = original.parent / "font-cache"
    config.write_text(f"<fontconfig><dir>{escape(str(ROOT / 'fixtures/fonts'))}</dir><cachedir>{escape(str(cache))}</cachedir>"
                      "<alias><family>Lato-Regular</family><prefer><family>Lato</family></prefer></alias></fontconfig>")
    env = {**os.environ, "FONTCONFIG_FILE": str(config)}
    substitutions = subprocess.check_output(["pdffonts", "-subst", original], env=env, text=True)
    for font in fonts:
        pattern = "Lato:style=Bold" if font.stem == "Lato-Bold" else "Lato-Regular"
        assert Path(subprocess.check_output(["fc-match", "-f", "%{file}", pattern], env=env, text=True)) == font
        assert str(font) in substitutions, substitutions
    assert "Lato" not in subprocess.check_output(["pdffonts", "-subst", fixed], env=env, text=True)
    for pdf in original, fixed:
        subprocess.run(["pdftoppm", "-gray", "-r", "144", "-singlefile", pdf, pdf.with_suffix("")], env=env, check=True)
    assert original.with_suffix(".pgm").read_bytes() == fixed.with_suffix(".pgm").read_bytes()


def check_width_correction(fixed):
    """Returns a control that embeds the program but keeps the carrier's widths and content."""
    assert subprocess.check_output(["qpdf", "--show-object=26", "--filtered-stream-data", fixed]) == WIDTH_CORRECTED
    font = subprocess.check_output(["qpdf", "--show-object=25", fixed]).strip()
    assert font.count(WIDTHS[1]) == 1, font
    conflicting = fixed.with_name("width-conflicting.pdf")
    conflicting.write_bytes(append_fixture_objects(fixed.read_bytes(), {
        25: font.replace(WIDTHS[1], WIDTHS[0]), 26: stream(b"<< >>", WIDTH_TEXT)}))
    subprocess.run(["qpdf", "--check", conflicting], check=True)
    # New widths under the carrier's content move every glyph that follows a corrected one.
    shifted = fixed.with_name("width-shifted.pdf")
    shifted.write_bytes(append_fixture_objects(fixed.read_bytes(), {26: stream(b"<< >>", WIDTH_TEXT)}))
    for pdf in conflicting, shifted:
        subprocess.run(["pdftoppm", "-gray", "-r", "144", "-singlefile", pdf, pdf.with_suffix("")], check=True)
    # All three files draw the embedded glyphs. Equal pixels show that every glyph kept its origin.
    raster = fixed.with_suffix(".pgm").read_bytes()
    assert conflicting.with_suffix(".pgm").read_bytes() == raster
    assert shifted.with_suffix(".pgm").read_bytes() != raster
    return conflicting


def check_inspection(output, carrier):
    catalog = dictionary(2)
    # Literal nulls match omission. An indirect null still triggers the corresponding veraPDF rule.
    cases = {
        "base": (None, None),
        "control": (b"", None),
        "aa-null": (b"/AA null", None),
        "aa-indirect-null": (b"/AA 25 0 R", "6.5.2"),
        "aa-dict": (b"/AA << >>", "6.5.2"),
        "form-control": (b"/AcroForm << /Fields [] >>", None),
        "xfa-null": (b"/AcroForm << /Fields [] /XFA null >>", None),
        "xfa-indirect-null": (b"/AcroForm << /Fields [] /XFA 25 0 R >>", "6.4.2"),
        "xfa-array": (b"/AcroForm << /Fields [] /XFA [] >>", "6.4.2"),
    }
    findings = {None: "", "6.5.2": "ForbiddenAction", "6.4.2": "DigitallySigned,ForbiddenFormSetting",
                "6.1.2": "UnsupportedHeader", "6.1.9": "UnsupportedFeature", "6.1.7.1": "UnsupportedFeature"}
    expected = {}
    for name, (entry, clause) in cases.items():
        path = output / f"{name}.pdf"
        data = carrier
        if entry is not None:
            changes = {2: with_entry(catalog, entry)}
            if b"25 0 R" in entry:
                changes[25] = b"null"
            data = append_fixture_objects(carrier, changes)
        path.write_bytes(data)
        expected[path.name] = {clause} if clause else set()

    # QDF puts a comment and a blank line after the binary marker. Use one byte of that
    # blank line for CRLF so every object offset stays fixed across all three headers.
    qdf = subprocess.check_output(["qpdf", "--qdf", "--object-streams=disable", "--stream-data=preserve", CARRIER, "-"])
    assert qdf.startswith(b"%PDF-1.7\n%") and b"\n%QDF-1.0\n\n" in qdf[:32]
    tail = qdf[9:].replace(b"\n%QDF-1.0\n\n", b"\n%QDF-1.0\n", 1)
    for label, ending in (("crlf", b"\r\n"), ("space", b" \n"), ("tab", b"\t\n")):
        path = output / f"header-{label}.pdf"
        path.write_bytes(qdf[:8] + ending + tail)
        expected[path.name] = set() if label == "crlf" else {"6.1.2"}

    # Keep offsets fixed. The row can point to the LF before an object. Its number must
    # start a line, and the token separators and both delimiters have their own rules.
    control = append_fixture_objects(carrier, {25: stream(b"<< >>", b"q Q"), 26: b"<< >>"}, b"\n")
    for label, original, replacement, valid in (
        ("lf", b"\n25 0 obj\n", b"\n25 0 obj\n", True),
        ("tabs", b"\n25 0 obj\n", b"\n25\t0\tobj\n", True),
        ("space", b"\n25 0 obj\n", b" 25 0 obj\n", False),
        ("number", b"\n25 0 obj\n", b"25  0 obj\n", False),
        ("generation", b"\n25 0 obj\n", b"25 0  obj\n", False),
        ("after-obj", b"\n25 0 obj\n", b"\n25 0 obj ", False),
        ("before-endobj", b"endstream\nendobj\n\n26", b"endstream endobj\n\n26", False),
        ("after-endobj", b"endstream\nendobj\n\n26", b"endstream\nendobj \n26", False),
    ):
        assert control.count(original) == 1 and len(original) == len(replacement)
        path = output / f"object-{label}.pdf"
        path.write_bytes(control.replace(original, replacement))
        expected[path.name] = set() if valid else {"6.1.9"}

    # Change only the bytes at the declared boundary of a live, unused stream.
    for label, ending, length, valid in (
        ("lf", b"\n", 3, True), ("cr", b"\r", 3, True), ("crlf", b"\r\n", 3, True),
        ("payload-cr", b"\r\n", 4, True), ("payload-lf", b"\n\n", 4, True),
        ("included-lf", b"\n", 4, False), ("included-cr", b"\r", 4, False),
        ("included-crlf", b"\r\n", 5, False), ("missing", b"", 3, False),
    ):
        body = b"<< /Length %d >>\nstream\nq Q" % length + ending + b"endstream"
        path = output / f"stream-{label}.pdf"
        path.write_bytes(append_fixture_objects(carrier, {25: body}))
        expected[path.name] = set() if valid else {"6.1.7.1"}

    actual = subprocess.check_output(["dotnet", "run", "--project", ROOT / "tests/ReaderChecks", "-c", "Release",
                                      "--no-build", "--", "--inspect-carriers", *(output / name for name in expected)],
                                     text=True).splitlines()
    assert len(actual) == len(expected), actual
    for (name, clauses), result in zip(expected.items(), actual):
        assert result == findings[next(iter(clauses), None)], (name, result)
    return expected


def check_page_resources(output, carrier):
    parent, resources, page = map(dictionary, [1, 5, 7])
    image = stream(b"<< /Type /XObject /Subtype /Image /ColorSpace /DeviceGray /Width 1 /Height 1 /BitsPerComponent 8 >>", b"\x80")
    resources = resources.replace(b"/XObject << >>", b"/XObject << /I0 25 0 R >>")
    expected = {}
    originals = []
    for kind in ("image", "text"):
        for label, entry in (("local", b"/Resources 5 0 R"), ("missing", b""), ("null", b"/Resources null"),
                             ("indirect-null", b"/Resources 26 0 R")):
            path = output / f"resources-{kind}-{label}.pdf"
            changes = {1: with_entry(parent, b"/Resources 5 0 R"), 5: resources,
                       7: page.replace(b"/Resources 5 0 R", entry), 25: image, 26: b"null"}
            if kind == "image":
                changes[6] = stream(b"<< >>", b"q 20 0 0 20 10 10 cm /I0 Do Q")
            path.write_bytes(append_fixture_objects(carrier, changes))
            originals.append(path)
            # veraPDF can report a pass with undefined resources for an indirect null.
            if label != "indirect-null":
                expected[path.name] = set() if label == "local" else {"6.2.2"}

    subprocess.run(["dotnet", "run", "--project", ROOT / "tests/ReaderChecks", "-c", "Release", "--no-build",
                    "--", "--convert-carriers", *originals], check=True)
    for original in originals:
        converted = original.with_suffix(".converted.pdf")
        assert converted.read_bytes().startswith(original.read_bytes())
        assert b"/Resources 5 0 R" in subprocess.check_output(["qpdf", "--show-object=7", converted])
        raster = ["pdftoppm", "-gray", "-singlefile", "-r", "72"]
        assert subprocess.check_output([*raster, original]) == subprocess.check_output([*raster, converted]), original
        expected[converted.name] = set()
    return expected


def main(output):
    output.mkdir(parents=True, exist_ok=True)
    carrier = CARRIER.read_bytes()
    expected = check_inspection(output, carrier)
    expected.update(check_page_resources(output, carrier))
    for name, (rule, changes) in cases().items():
        original, fixed = (output / f"{name}-{suffix}.pdf" for suffix in ("original", "fixed"))
        original.write_bytes(append_fixture_objects(carrier, changes))
        fonts = []
        if name in FONT_CASES:
            fonts = [ROOT / "fixtures/fonts" / (FONT_CASES[name][1] + ".ttf")]
        elif name in ("differences", "width"):
            fonts = [ROOT / "fixtures/fonts" / f"Lato-{style}.ttf" for style in ("Regular", "Bold")]
        # Width correction needs its own permission. The other font cases must pass without it.
        permission = ["--correct-widths"] if name == "width" else []
        subprocess.run(["dotnet", "run", "--project", ROOT / "tests/ReaderChecks", "-c", "Release", "--no-build",
                        "--", "--repair-carrier", original, fixed, *permission, *fonts], check=True)
        assert fixed.read_bytes().startswith(original.read_bytes())
        subprocess.run(["qpdf", "--check", fixed], check=True)
        for args in (["pdftotext", "-layout"], ["qpdf", "--show-object=6", "--raw-stream-data"],
                     *([["qpdf", "--show-object=26", "--raw-stream-data"]] if (fonts or name == "image") and not permission else [])):
            suffix = ["-"] if args[0] == "pdftotext" else []
            assert subprocess.check_output([*args, original, *suffix]) == subprocess.check_output([*args, fixed, *suffix])
        if fonts:
            check_rendering(original, fixed, fonts)
            for number, font in zip((25, 27), fonts):
                base = FONT_CASES[name][0] if name in FONT_CASES else font.stem
                check_font(original, fixed, font, base, number, WIDTHS if permission and number == 25 else None)
        if name == "differences":
            lines = subprocess.check_output(["pdftotext", fixed, "-"], encoding="utf-8").splitlines()
            assert "ABé" in lines and "ABC" in lines, lines
        elif name == "width":
            lines = subprocess.check_output(["pdftotext", fixed, "-"], encoding="utf-8").splitlines()
            assert "AABAABACABCA" in lines and "ACB" in lines, lines
            expected[check_width_correction(fixed).name] = {"6.2.11.5"}
        elif fonts or name == "image":
            assert b"AAA" in subprocess.check_output(["pdftotext", fixed, "-"])
        expected[original.name] = {rule}
        expected[fixed.name] = set()

    result = subprocess.run(["docker", "run", "--rm", "--network", "none", "--platform", "linux/amd64",
                             "--mount", f"type=bind,source={output},target=/data,readonly", VERAPDF_IMAGE,
                             "--flavour", "3b", "--format", "xml", *(f"/data/{name}" for name in expected)], capture_output=True)
    (output / "verapdf.xml").write_bytes(result.stdout)
    if result.returncode not in (0, 1):
        raise RuntimeError(result.stderr.decode(errors="replace"))
    jobs = ET.fromstring(result.stdout).findall("jobs/job")
    for job in jobs:
        name = Path(job.findtext("item/name")).name
        clauses = expected.pop(name)
        validation = job.find("validationReport")
        assert validation is not None and validation.get("isCompliant") == ("false" if clauses else "true"), name
        assert validation.get("jobEndStatus") == "normal" and validation.get("profileName") == "PDF/A-3b validation profile", name
        assert {rule.get("clause") for rule in validation.findall(".//rule")} == clauses, name
        if clauses & {"6.1.2", "6.1.9"}:
            assert {rule.get("testNumber") for rule in validation.findall(".//rule")} == {"1"}, name
        if "6.1.7.1" in clauses:
            test = "2" if name == "stream-missing.pdf" else "1"
            assert {rule.get("testNumber") for rule in validation.findall(".//rule")} == {test}, name
        if "6.2.2" in clauses:
            assert {rule.get("testNumber") for rule in validation.findall(".//rule")} == {"2"}, name
    assert not expected, expected


if __name__ == "__main__":
    main(Path(sys.argv[1]).resolve())
