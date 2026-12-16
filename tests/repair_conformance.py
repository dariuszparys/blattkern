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
    size = max(25, max(offsets) + 1)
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
    return {
        "font": ("6.2.11.4.1", {7: page.replace(b"/Contents 6 0 R", b"/Contents [6 0 R 26 0 R]"),
                                20: with_entry(dictionary(20), b"/Test 25 0 R"),
                                25: b"<< /Type /Font /Subtype /TrueType /BaseFont /Lato-Regular /FirstChar 65 "
                                    b"/LastChar 65 /Widths [677] /Encoding /WinAnsiEncoding >>",
                                26: stream(b"<< >>", b"q BT /Test 24 Tf 100 100 Td (AAA) Tj ET Q\n")}),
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


def compare_font_rasters(original, fixed, font):
    # Only the independent renderer resolves a local font for the unembedded baseline.
    config = original.parent / "fonts.conf"
    cache = original.parent / "font-cache"
    config.write_text(f"<fontconfig><dir>{escape(str(font.parent))}</dir><cachedir>{escape(str(cache))}</cachedir>"
                      "<alias><family>Lato-Regular</family><prefer><family>Lato</family></prefer></alias></fontconfig>")
    env = {**os.environ, "FONTCONFIG_FILE": str(config)}
    assert Path(subprocess.check_output(["fc-match", "-f", "%{file}", "Lato-Regular"], env=env, text=True)) == font
    assert str(font) in subprocess.check_output(["pdffonts", "-subst", original], env=env, text=True)
    assert "Lato-Regular" not in subprocess.check_output(["pdffonts", "-subst", fixed], env=env, text=True)
    for pdf in original, fixed:
        subprocess.run(["pdftoppm", "-gray", "-r", "144", "-singlefile", pdf, pdf.with_suffix("")], env=env, check=True)
    assert original.with_suffix(".pgm").read_bytes() == fixed.with_suffix(".pgm").read_bytes()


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
                "6.1.2": "UnsupportedHeader", "6.1.9": "UnsupportedFeature"}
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

    actual = subprocess.check_output(["dotnet", "run", "--project", ROOT / "tests/ReaderChecks", "-c", "Release",
                                      "--no-build", "--", "--inspect-carriers", *(output / name for name in expected)],
                                     text=True).splitlines()
    assert len(actual) == len(expected), actual
    for (name, clauses), result in zip(expected.items(), actual):
        assert result == findings[next(iter(clauses), None)], (name, result)
    return expected


def main(output):
    output.mkdir(parents=True, exist_ok=True)
    carrier = CARRIER.read_bytes()
    expected = check_inspection(output, carrier)
    for name, (rule, changes) in cases().items():
        original, fixed = (output / f"{name}-{suffix}.pdf" for suffix in ("original", "fixed"))
        original.write_bytes(append_fixture_objects(carrier, changes))
        font = ROOT / "fixtures/fonts/Lato-Regular.ttf"
        subprocess.run(["dotnet", "run", "--project", ROOT / "tests/ReaderChecks", "-c", "Release", "--no-build",
                        "--", "--repair-carrier", original, fixed, *([font] if name == "font" else [])], check=True)
        assert fixed.read_bytes().startswith(original.read_bytes())
        subprocess.run(["qpdf", "--check", fixed], check=True)
        for args in (["pdftotext", "-layout"], ["qpdf", "--show-object=6", "--raw-stream-data"],
                     *([["qpdf", "--show-object=26", "--raw-stream-data"]] if name in ("font", "image") else [])):
            suffix = ["-"] if args[0] == "pdftotext" else []
            assert subprocess.check_output([*args, original, *suffix]) == subprocess.check_output([*args, fixed, *suffix])
        if name == "font":
            compare_font_rasters(original, fixed, font)
        if name == "image":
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
    assert not expected, expected


if __name__ == "__main__":
    main(Path(sys.argv[1]).resolve())
