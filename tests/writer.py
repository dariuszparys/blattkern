"""Append twice on each supported layout and inspect the resulting PDF with qpdf and Poppler."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[1]
FIXTURES = ROOT / "fixtures"
sys.path.insert(0, str(FIXTURES))
from generate import classic_pdf
from reader_cases import PAGE, PAGES, direct, stream, table


def run(*args):
    return subprocess.run(args, check=True, stdout=subprocess.PIPE).stdout


def qpdf(pdf, *args):
    return run("qpdf", "--suppress-recovery", *args, pdf)


def inspect(pdf):
    return json.loads(qpdf(pdf, "--json", "--json-key=attachments", "--json-key=pages", "--json-key=qpdf"))


def xref(data):
    return int(data.rsplit(b"startxref", 1)[1].split()[0])


def sha(data):
    return hashlib.sha256(data).hexdigest()


def obj_value(objects, value):
    if isinstance(value, str) and value.endswith(" R"):
        return objects["obj:" + value]["value"]
    return value


def file_bytes(pdf, ref):
    args = ",".join(ref.split()[:2])
    return qpdf(pdf, "--show-object=" + args, "--filtered-stream-data")


def associations(pdf, objects, catalog):
    result = []
    for ref in obj_value(objects, catalog.get("/AF", [])):
        filespec = obj_value(objects, ref)
        ef = obj_value(objects, filespec.get("/EF", {}))
        payload = ef.get("/UF", ef.get("/F"))
        result.append((ref, filespec, None if payload is None else sha(file_bytes(pdf, payload))))
    return result


def metadata(pdf, catalog):
    ref = catalog.get("/Metadata")
    return None if ref is None else (ref, file_bytes(pdf, ref))


def check_layout(cli, carrier, temp, counter):
    state = inspect(carrier)
    expected = {key: sha(qpdf(carrier, "--show-attachment=" + key)) for key in state["attachments"]}
    original = state["qpdf"][1]
    trailer = original["trailer"]["value"]
    catalog = obj_value(original, trailer["/Root"])
    original_names = obj_value(original, catalog.get("/Names", {}))
    sibling_trees = {k: v for k, v in original_names.items() if k != "/EmbeddedFiles"}
    old_associations = associations(carrier, original, catalog)
    old_xmp = metadata(carrier, catalog)
    names = ("added-note.bin", "second-note.xml")
    pdf = carrier
    for i, key in enumerate(names):
        data = (b"\x00endstream\r\n\xff" if i == 0 else b"<test/>\n")
        attachment = temp / "input.bin"
        attachment.write_bytes(data)
        output = temp / f"{counter}-{i}.pdf"
        repeat = temp / f"{counter}-{i}-repeat.pdf"
        for target in (output, repeat):
            run(cli, "append", pdf, key, "application/octet-stream", attachment, target)
        current, previous = output.read_bytes(), pdf.read_bytes()
        assert current == repeat.read_bytes() and current.startswith(previous), (pdf, "prefix or determinism")
        primary = xref(current)
        assert current[primary:].startswith(b"xref") == previous[xref(previous):].startswith(b"xref"), (pdf, "xref style")
        qpdf(output, "--check")
        after = inspect(output)
        assert state["pages"] == after["pages"], (pdf, "page references")
        objects = after["qpdf"][1]
        updated = objects["trailer"]["value"]
        assert updated["/Root"] == trailer["/Root"] and updated.get("/Info") == trailer.get("/Info")
        assert updated["/Prev"] == xref(previous) and updated["/Size"] == after["qpdf"][0]["maxobjectid"] + 1
        # The second identifier hashes precisely the prefix ending just before the new xref section.
        ids = re.search(rb"/ID\s*\[\s*<([a-fA-F0-9]+)>\s*<([a-fA-F0-9]+)>", current[primary:])
        assert ids and ids[2].decode().lower() == sha(current[:primary])[:32], (pdf, "updated file identifier")
        if "/ID" in trailer:
            assert updated["/ID"][0] == trailer["/ID"][0], (pdf, "original file identifier")
        else:
            assert ids[1].decode().lower() == sha(previous)[:32], (pdf, "derived file identifier")
        for page in state["pages"]:
            for ref in (page["object"], *page["contents"]):
                assert objects["obj:" + ref] == original["obj:" + ref]
        if "/Info" in trailer:
            assert obj_value(objects, updated["/Info"]) == obj_value(original, trailer["/Info"])
        updated_catalog = obj_value(objects, updated["/Root"])
        for k, v in catalog.items():
            if k not in ("/Names", "/AF"):
                assert updated_catalog[k] == v
        assert metadata(output, updated_catalog) == old_xmp
        assert associations(output, objects, updated_catalog) == old_associations
        updated_names = obj_value(objects, updated_catalog["/Names"])
        assert {k: v for k, v in updated_names.items() if k != "/EmbeddedFiles"} == sibling_trees
        expected[key] = sha(data)
        listing = qpdf(output, "--list-attachments").decode().splitlines()
        assert {line.split(" -> ")[0] for line in listing} == set(expected)
        assert set(after["attachments"]) == set(expected)
        for name, digest in expected.items():
            assert sha(qpdf(output, "--show-attachment=" + name)) == digest, (pdf, name)
        detached = temp / "detached.bin"
        # Poppler's name-based lookup varies by version for BOM-prefixed /UF values.
        listed = run("pdfdetach", "-enc", "UTF-8", "-list", output).decode().splitlines()[1:]
        [ordinal] = [line.split(": ", 1)[0] for line in listed if line.split(": ", 1)[1] == key]
        run("pdfdetach", "-save", ordinal, "-o", detached, output)
        assert detached.read_bytes() == data
        assert run(cli, "extract", output, key) == data
        pdf, trailer = output, updated
    return len(expected)


def fixture(name, data, directory):
    path = directory / (name + ".pdf")
    path.write_bytes(data)
    return path


def reject(cli, pdf, directory, code, name="new.bin"):
    out = directory / "must-not-exist.pdf"
    process = subprocess.run([cli, "append", pdf, name, "text/plain", FIXTURES / "factur-x.xml", out],
                             capture_output=True)
    assert process.returncode != 0 and process.stderr.startswith(code.encode() + b":"), (pdf, process.stderr)
    assert not out.exists() and not list(directory.glob(".blattkern-*.tmp"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("cli", type=Path)
    args = parser.parse_args()
    cli = args.cli.resolve()
    with TemporaryDirectory() as work:
        temp = Path(work)
        layouts = [FIXTURES / "no-attachment.pdf", FIXTURES / "classic-invoice.pdf"]
        reader = FIXTURES / "reader"
        layouts.extend(reader / name for name in (
            "object-stream.pdf", "hybrid-companion.pdf", "hybrid-empty-table.pdf", "mixed-revisions.pdf",
            "tree-associated.pdf", "catalog-only.pdf", "tree-depth-64.pdf", "unsupported-payload.pdf", "forward-prev.pdf"))
        layouts.extend(sorted(reader.glob("xref-png-*.pdf")))
        corpus = FIXTURES / "corpus" / "files"
        layouts.append(corpus / "poppler-split-1.pdf")
        reject(cli, corpus / "poppler-unite-size.pdf", temp, "MalformedPdf")
        # Linearized carriers get an ordinary update chained to the first-page section, with and without xref streams.
        for name, source, extra in [("linearized-empty", "no-attachment.pdf", []),
                                    ("linearized-xref-stream", "classic-invoice.pdf", ["--object-streams=generate"])]:
            layouts.append(temp / (name + ".pdf"))
            run("qpdf", "--linearize", "--deterministic-id", *extra, FIXTURES / source, layouts[-1])
            qpdf(layouts[-1], "--check-linearization")
        rich = classic_pdf([
            b"<< /Type /Catalog /Pages 2 0 R /Names 4 0 R /Metadata 5 0 R /Lang (de-DE) /Nested << /Keep 1.234567890123456789 >> >>",
            PAGES, PAGE.replace(b"/Resources", b"/Contents 7 0 R /Resources"),
            b"<< /Dests << /Names [(original) [3 0 R /Fit]] >> >>",
            stream(b"<metadata/>", b"/Type /Metadata /Subtype /XML"),
            b"<< /Title (fixture) >>", stream(b"q Q"),
        ]).replace(b"/Root 1 0 R >>", b"/Root 1 0 R /Info 6 0 R /ID [<00ff> <ab00>] >>")
        layouts.append(fixture("metadata-info-other-tree", rich, temp))
        # Move the catalog into a compressed object and make name tree and AF entries indirect.
        packed = temp / "compressed-catalog.pdf"
        run("qpdf", "--object-streams=generate", layouts[-1], packed)
        layouts.append(packed)
        for v in range(4, 7):
            layouts.append(fixture(f"pdf-1.{v}", rich.replace(b"%PDF-1.7", f"%PDF-1.{v}".encode()), temp))
        # Reuse a freed object at generation one as the current catalog.
        recycled = classic_pdf([b"<< /Type /Catalog /Pages 2 0 R >>", PAGES, PAGE, b"(retired)"])
        first = xref(recycled)
        prev = table(recycled, {0: (0, 4, 65535), 4: (0, 0, 1)}, 5, f"/Prev {first}".encode())
        location = len(recycled)
        recycled.extend(b"4 1 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n")
        start = table(recycled, {0: (0, 0, 65535), 4: (1, location, 1)}, 5, f"/Prev {prev}".encode())
        recycled[start:] = recycled[start:].replace(b"/Root 1 0 R", b"/Root 4 1 R")
        layouts.append(fixture("reused-catalog", recycled, temp))
        for i, carrier in enumerate(layouts):
            try:
                check_layout(cli, carrier, temp, i)
            except Exception:
                print(f"Writer verification failed for {carrier}", file=sys.stderr)
                raise

        base = classic_pdf([b"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] >> >>", PAGES, PAGE,
                            b"<< /FT /Sig /Kids [5 0 R] >>", b"<< /Parent 4 0 R /V 6 0 R >>",
                            b"<< /Type /DocTimeStamp /SubFilter /ETSI.RFC3161 /Contents <abcd> >>"])
        signed = fixture("inherited-timestamp", base, temp)
        reject(cli, signed, temp, "ProtectedDocument")
        previous = xref(base)
        root = direct(base, 1, b"<< /Type /Catalog /Pages 2 0 R >>")
        table(base, {1: root}, 7, f"/Prev {previous}".encode())
        reject(cli, fixture("historical-signature", base, temp), temp, "ProtectedDocument")
        simple = (FIXTURES / "no-attachment.pdf").read_bytes()
        cert = classic_pdf([b"<< /Type /Catalog /Pages 2 0 R /Perms << /DocMDP 4 0 R >> >>", PAGES, PAGE,
                            b"<< /Type /Sig /ByteRange [0 0 0 0] /Contents <ab> >>"])
        reject(cli, fixture("certified", cert, temp), temp, "ProtectedDocument")
        reject(cli, fixture("malformed-id", simple.replace(b"/Root 1 0 R >>", b"/Root 1 0 R /ID [42 43] >>"), temp), temp, "MalformedPdf")
        reject(cli, layouts[1], temp, "DuplicateAttachment", "factur-x.xml")
        reject(cli, reader / "tree-associated.pdf", temp, "DuplicateAttachment", "f-key")
        empty = classic_pdf([b"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] >> >>",
                             PAGES, PAGE, b"<< /FT /Sig /T (unsigned) >>"])
        run(cli, "append", fixture("empty-signature", empty, temp), "file", "text/plain", FIXTURES / "factur-x.xml", temp / "unsigned-out.pdf")
        winner = temp / "winner.pdf"
        publishers = [subprocess.Popen([cli, "append", layouts[0], f"entry-{i}", "text/xml", FIXTURES / "factur-x.xml", winner],
                                       stdout=subprocess.PIPE, stderr=subprocess.PIPE) for i in range(8)]
        for process in publishers:
            process.communicate(timeout=60)
        assert sorted(p.returncode for p in publishers) == [0] + [1] * 7
        qpdf(winner, "--check")
        assert len(inspect(winner)["attachments"]) == 1 and not list(temp.glob(".blattkern-*.tmp"))
        print(f"{len(layouts)} layouts passed two successive and two repeat writes each, qpdf checks, all tree hashes and Poppler extraction.")


if __name__ == "__main__":
    main()
