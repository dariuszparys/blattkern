"""Generate individual carrier violations and validate the managed incremental repairs with veraPDF."""
from pathlib import Path
import re
import subprocess
import sys
import xml.etree.ElementTree as ET

from handoff_conformance import VERAPDF_IMAGE

ROOT = Path(__file__).resolve().parents[1]
CARRIER = ROOT / "pilot/fixtures/carrier.pdf"


def append_fixture_objects(data, objects):
    """Append to the pinned pilot carrier. Preserve its catalog, information and document ID."""
    previous = int(re.findall(rb"startxref\s+(\d+)", data)[-1])
    output = bytearray(data + b"\n")
    offsets = {}
    for number, body in sorted(objects.items()):
        offsets[number] = len(output)
        output.extend(f"{number} 0 obj\n".encode() + body + b"\nendobj\n")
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
        "image": ("6.2.8", {5: resources.replace(b"/XObject << >>", b"/XObject << /Pic 25 0 R >>"),
                            7: page.replace(b"/Contents 6 0 R", b"/Contents [6 0 R 26 0 R]"),
                            25: stream(image, bytes(3)), 26: stream(b"<< >>", b"q 10 0 0 10 0 0 cm /Pic Do Q\n")}),
        "annotation": ("6.3.2", {7: with_entry(page, b"/Annots [25 0 R]"),
                                 25: b"<< /Type /Annot /Subtype /Link /Rect [0 0 0 0] /F 0 >>"}),
        "javascript": ("6.5.1", {2: with_entry(catalog, b"/OpenAction 25 0 R"),
                                 25: b"<< /Type /Action /S /JavaScript /JS () >>"}),
        "launch": ("6.5.1", {2: with_entry(catalog, b"/OpenAction 25 0 R"),
                             25: b"<< /Type /Action /S /Launch /F (sample.txt) >>"}),
    }


def main(output):
    output.mkdir(parents=True, exist_ok=True)
    expected = {}
    carrier = CARRIER.read_bytes()
    for name, (rule, changes) in cases().items():
        original, fixed = (output / f"{name}-{suffix}.pdf" for suffix in ("original", "fixed"))
        original.write_bytes(append_fixture_objects(carrier, changes))
        subprocess.run(["dotnet", "run", "--project", ROOT / "tests/ReaderChecks", "-c", "Release", "--no-build",
                        "--", "--repair-carrier", original, fixed], check=True)
        assert fixed.read_bytes().startswith(original.read_bytes())
        subprocess.run(["qpdf", "--check", fixed], check=True)
        for args in (["pdftotext", "-layout"], ["qpdf", "--show-object=6", "--raw-stream-data"],
                     *([["qpdf", "--show-object=26", "--raw-stream-data"]] if name == "image" else [])):
            suffix = ["-"] if args[0] == "pdftotext" else []
            assert subprocess.check_output([*args, original, *suffix]) == subprocess.check_output([*args, fixed, *suffix])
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
        assert {rule.get("clause") for rule in validation.findall(".//rule")} == clauses, name
    assert not expected, expected


if __name__ == "__main__":
    main(Path(sys.argv[1]).resolve())
