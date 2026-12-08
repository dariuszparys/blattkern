"""Independently reopen Raitung's valid conformance exports and their original prefixes using qpdf."""
import argparse
import base64
import hashlib
import json
from pathlib import Path
import re
import subprocess
import tempfile


def graph(path):
    subprocess.run(["qpdf", "--suppress-recovery", "--check", path], check=True, stdout=subprocess.DEVNULL)
    return json.loads(subprocess.check_output([
        "qpdf", "--suppress-recovery", "--json", "--json-stream-data=inline", path]))


def object_value(objects, value):
    if isinstance(value, str) and re.fullmatch(r"\d+ \d+ R", value):
        return objects["obj:" + value]["value"]
    return value


def catalog(objects):
    return object_value(objects, objects["trailer"]["value"]["/Root"])


def stream(objects, ref):
    data = objects["obj:" + ref]["stream"]
    return data["dict"], base64.b64decode(data["data"], validate=True)


def intents(objects):
    entries = object_value(objects, catalog(objects).get("/OutputIntents", []))
    return [object_value(objects, ref) for ref in entries]


def inspect(pdf, prefix):
    after = graph(pdf)
    objects = after["qpdf"][1]
    raw = pdf.read_bytes()
    trailer = objects["trailer"]["value"]
    prev = trailer["/Prev"]
    newest = re.search(rb"startxref\s+(\d+)\s+%%EOF\s*$", raw)
    assert newest and prev < int(newest[1]), "revision chain"
    assert raw[prev:].startswith(b"xref") == raw[int(newest[1]):].startswith(b"xref"), "primary xref style changed"
    # Identify the preceding revision by its actual xref offset, also when the first revision
    # already contains incremental updates. qpdf must independently open that revision.
    tail = re.search(rb"startxref\s+" + str(prev).encode() + rb"\s+%%EOF(?:\r\n|\n|\r)?", raw[prev:])
    assert tail, "missing previous revision footer"
    prefix.write_bytes(raw[:prev + tail.end()])
    before = graph(prefix)
    original = before["qpdf"][1]
    assert before["pages"] == after["pages"], "pages or page references changed"
    for page in before["pages"]:
        for content in page["contents"]:
            assert stream(original, content) == stream(objects, content), "page content changed"

    old_id = original["trailer"]["value"].get("/ID")
    first, second = trailer["/ID"]
    if old_id:
        assert first == old_id[0] and second != old_id[1], "revised trailer IDs"
    else:
        assert first == second, "Raitung initializes both trailer IDs from the new revision"
    total = after["attachments"]
    output_catalog = catalog(objects)
    associated = object_value(objects, output_catalog["/AF"])
    old_files = before["attachments"]
    for name in old_files:
        source = old_files[name]["preferredcontents"]
        assert stream(original, source)[1] == stream(objects, total[name]["preferredcontents"])[1], "prior attachment changed"
        prior_header = stream(original, source)[0]
        assert stream(objects, total[name]["preferredcontents"])[0]["/Subtype"] == prior_header.get(
            "/Subtype", "/application/octet-stream"), "prior attachment MIME type"
    new_name, = total.keys() - old_files.keys()
    new = total[new_name]
    spec = object_value(objects, new["filespec"])
    assert new["filespec"] in associated, "new Filespec not shared with catalog /AF"
    assert spec["/F"] == spec["/UF"] == "u:" + new_name, "new Filespec filename mismatch"
    assert spec["/EF"]["/F"] == spec["/EF"]["/UF"], "new Filespec has distinct streams"
    header, data = stream(objects, spec["/EF"]["/F"])
    params = header["/Params"]
    assert header["/Subtype"] == "/text/xml" and params["/Size"] == len(data), "embedded XML parameters"
    # qpdf's attachment listing normalizes either a binary or a text form of the checksum.
    assert new["streams"]["/F"]["checksum"] == hashlib.md5(data, usedforsecurity=False).hexdigest(), "embedded XML checksum"
    assert params["/ModDate"].startswith("u:D:"), "missing PDF modification date"
    assert all(f["filespec"] in associated and "/AFRelationship" in object_value(objects, f["filespec"])
               for f in total.values()), "original attachment registration"
    original_intents, new_intents = intents(original), intents(objects)
    assert new_intents[:len(original_intents)] == original_intents, "original output intents changed"
    archival = next(i for i in new_intents if i["/S"] == "/GTS_PDFA1")
    donor = next((i for i in original_intents if i.get("/S") == "/GTS_PDFA1"), None)
    if donor is None:
        donor = next((i for i in original_intents if "/DestOutputProfile" in i), None)
    if donor is not None:
        ref = donor["/DestOutputProfile"]
        assert archival["/DestOutputProfile"] == ref and stream(objects, ref) == stream(original, ref), "ICC reuse"
    else:
        profile_header, profile = stream(objects, archival["/DestOutputProfile"])
        assert profile_header["/N"] == 3 and profile[16:20] == b"RGB " and profile[36:40] == b"acsp", "fallback sRGB profile"
    num, gen, _ = output_catalog["/Metadata"].split()
    metadata_header = subprocess.check_output(["qpdf", "--suppress-recovery", f"--show-object={num},{gen}", pdf])
    assert b"/Filter" not in metadata_header, "XMP must be unfiltered"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exports", type=Path, help="directory containing the conformance manifest.tsv and PDFs")
    folder = parser.parse_args().exports
    with tempfile.TemporaryDirectory() as work:
        for line in (folder / "manifest.tsv").read_text().splitlines():
            name, expected, _ = line.split("\t")
            if expected == "valid":
                inspect(folder / name, Path(work) / "prefix.pdf")
                print(name, "passed")


if __name__ == "__main__":
    main()
