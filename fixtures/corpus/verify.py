"""Check the reader corpus against its sources and against independent PDF readers.

    python3 fixtures/corpus/verify.py                 local bytes and SHA-256 (standard library)
    python3 fixtures/corpus/verify.py sources         download every pinned upstream file and compare
    python3 fixtures/corpus/verify.py expectations    recompute the expected results with pikepdf and pypdf
    python3 fixtures/corpus/verify.py describe a.pdf  print the independent facts for a new manifest entry

Blattkern is not involved here. `expectations` needs the pikepdf and pypdf versions named in the manifest.
"""

import hashlib
import json
import sys
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent
TEXT_FIELDS = ("Title", "Author", "Subject", "Keywords", "Creator", "Producer")


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def squeeze(text):
    return "".join(text.split())


def describe(path, password=None):
    """Facts a complete reader reports for this file, from qpdf (through pikepdf) and pypdf."""
    import pikepdf
    import pypdf

    try:
        pdf = pikepdf.open(path, password=password or "")
    except pikepdf.PasswordError:
        return {"open": "password required"}
    with pdf:
        facts = {"open": "ok", "pages": len(pdf.pages)}
        if pdf.is_encrypted:
            facts["encryption"] = {"revision": pdf.encryption.R, "version": pdf.encryption.V,
                                   "streams": str(pdf.encryption.stream_method).split(".")[-1]}
        info = pdf.trailer.get("/Info")
        facts["information"] = {name.lower(): str(info["/" + name]) if info is not None and "/" + name in info else None
                                for name in TEXT_FIELDS}
        metadata = pdf.Root.get("/Metadata")
        packet = metadata.read_bytes() if metadata is not None else None
        facts["xmp"] = None if packet is None else {"bytes": len(packet), "sha256": sha256(packet)}
        facts["attachments"] = []
        for spec in pdf.attachments.values():
            stream = spec.get_file()
            payload = stream.read_bytes()
            relationship = spec.obj.get("/AFRelationship")
            parameters = stream.obj.get("/Params")
            size = parameters.get("/Size") if parameters is not None else None
            facts["attachments"].append({
                "displayName": spec.filename,
                "mediaType": stream.mime_type or None,
                "relationship": str(relationship)[1:] if relationship is not None else None,
                "declaredSize": int(size) if size is not None else None,
                "bytes": len(payload),
                "sha256": sha256(payload),
            })
    reader = pypdf.PdfReader(path, password=password)
    facts["pypdfText"] = [squeeze(page.extract_text()) for page in reader.pages]
    return facts


def check_local(manifest):
    failures = []
    for fixture in manifest["fixtures"]:
        data = (ROOT / fixture["file"]).read_bytes()
        if len(data) != fixture["bytes"] or sha256(data) != fixture["sha256"]:
            failures.append(f"{fixture['id']}: the checked-in bytes differ from the manifest")
    return failures


def check_sources(manifest):
    failures = []
    for fixture in manifest["fixtures"]:
        source = manifest["sources"][fixture["source"]]
        repository = source["repository"].removeprefix("https://github.com/")
        url = (f"https://raw.githubusercontent.com/{repository}/{source['commit']}/"
               + urllib.parse.quote(fixture["upstreamPath"]))
        with urllib.request.urlopen(url, timeout=60) as response:
            upstream = response.read()
        if sha256(upstream) != fixture["sha256"]:
            failures.append(f"{fixture['id']}: {url} no longer matches the manifest")
    return failures


def check_expectations(manifest):
    import pikepdf
    import pypdf

    tools = {"pikepdf": pikepdf.__version__, "qpdf": pikepdf.__libqpdf_version__, "pypdf": pypdf.__version__}
    if tools != manifest["expectationTools"]:
        print(f"Note: the manifest was derived with {manifest['expectationTools']}, this run uses {tools}.")
    failures = []
    for fixture in manifest["fixtures"]:
        expected = fixture["expected"]
        facts = describe(ROOT / fixture["file"], fixture.get("userPassword"))
        text = facts.pop("pypdfText", [])
        if "userPassword" in fixture and describe(ROOT / fixture["file"])["open"] != "password required":
            failures.append(f"{fixture['id']}: opens without the recorded password")
        for key, value in facts.items():
            if expected.get(key) != value:
                failures.append(f"{fixture['id']}: {key} is {json.dumps(value, ensure_ascii=False)}")
        for number, snippet in expected.get("text", {}).items():
            if squeeze(snippet) not in text[int(number) - 1]:
                failures.append(f"{fixture['id']}: pypdf does not find {snippet!r} on page {number}")
    return failures


def main(arguments):
    if arguments[:1] == ["describe"]:
        for path in arguments[1:]:
            print(json.dumps(describe(path), ensure_ascii=False, indent=2))
        return 0
    manifest = json.loads((ROOT / "manifest.json").read_text(encoding="utf-8"))
    failures = check_local(manifest)
    if arguments == ["sources"]:
        failures += check_sources(manifest)
    elif arguments == ["expectations"]:
        failures += check_expectations(manifest)
    elif arguments:
        print(__doc__)
        return 2
    for failure in failures:
        print(failure)
    if not failures:
        print(f"Verified {len(manifest['fixtures'])} corpus fixtures.")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
