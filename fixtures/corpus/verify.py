"""Check the reader corpus against its sources and against independent PDF readers.

    python3 fixtures/corpus/verify.py                 local bytes and SHA-256 (standard library)
    python3 fixtures/corpus/verify.py sources         download every pinned upstream file and compare
    python3 fixtures/corpus/verify.py expectations    recompute the expected results with pikepdf and pypdf
    python3 fixtures/corpus/verify.py tools           check qpdf warnings and Poppler image counts
    python3 fixtures/corpus/verify.py updates CLI     check the CLI's successful revisions with qpdf and pikepdf
    python3 fixtures/corpus/verify.py describe a.pdf  print the independent facts for a new manifest entry

Only `updates` runs Blattkern. `expectations` needs the pikepdf and pypdf versions named in the manifest.
"""

import hashlib
import json
import subprocess
import sys
import urllib.parse
import urllib.request
from pathlib import Path
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parent
TEXT_FIELDS = ("Title", "Author", "Subject", "Keywords", "Creator", "Producer")


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def squeeze(text):
    return "".join(text.split())


def catalog_file_specs(catalog):
    """Yield (name-tree key, Filespec) in stored tree order, then catalog /AF order."""
    tree = catalog.get("/Names", {}).get("/EmbeddedFiles")
    pending = [tree] if tree is not None else []
    visited = set()
    while pending:
        node = pending.pop()
        if node.is_indirect:
            if node.objgen in visited:
                raise ValueError(f"Repeated EmbeddedFiles tree node {node.objgen}")
            visited.add(node.objgen)
        if "/Kids" in node:
            pending.extend(reversed(list(node["/Kids"])))
        else:
            names = iter(node["/Names"])
            yield from zip(names, names, strict=True)
    for spec in catalog.get("/AF", []):
        yield None, spec


def describe_files(catalog):
    attachments, specifications = [], []
    seen = set()
    for key, spec in catalog_file_specs(catalog):
        # Two keys or an /AF entry can refer to the same indirect Filespec.
        # Direct dictionaries and distinct objects with the same filename are separate entries.
        if spec.is_indirect:
            if spec.objgen in seen:
                continue
            seen.add(spec.objgen)
        name = spec.get("/UF", spec.get("/F", key))
        relationship = spec.get("/AFRelationship")
        entry = {"displayName": str(name) if name is not None else "",
                 "relationship": str(relationship)[1:] if relationship is not None else None,
                 "sha256": None}
        specifications.append(entry)
        embedded = spec.get("/EF", {})
        stream = embedded.get("/UF", embedded.get("/F"))
        if stream is None:
            continue
        payload = stream.read_bytes()
        entry["sha256"] = sha256(payload)
        media_type = stream.get("/Subtype")
        size = stream.get("/Params", {}).get("/Size")
        attachments.append({**entry, "mediaType": str(media_type)[1:] if media_type is not None else None,
                            "declaredSize": int(size) if size is not None else None, "bytes": len(payload)})
    facts = {"attachments": attachments}
    if len(specifications) != len(attachments):
        facts["fileSpecifications"] = specifications
    return facts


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
        facts.update(describe_files(pdf.Root))
        page_files = {str(number): [str(spec.get("/UF", spec.get("/F"))) for spec in page.obj.AF]
                      for number, page in enumerate(pdf.pages, 1) if "/AF" in page.obj}
        if page_files:
            facts["pageAttachments"] = page_files
    reader = pypdf.PdfReader(path, password=password)
    facts["pypdfText"] = [squeeze(page.extract_text()) for page in reader.pages]
    return facts


def check_local(manifest):
    from producers import controls

    failures = []
    generated = dict(controls())
    for fixture in manifest["fixtures"]:
        data = (ROOT / fixture["file"]).read_bytes()
        if len(data) != fixture["bytes"] or sha256(data) != fixture["sha256"]:
            failures.append(f"{fixture['id']}: the checked-in bytes differ from the manifest")
        if fixture["source"] == "control" and data != generated.pop(fixture["id"], None):
            failures.append(f"{fixture['id']}: the generated control differs from the checked-in bytes")
    if generated:
        failures.append(f"Unregistered controls: {sorted(generated)}")
    return failures


def check_sources(manifest):
    failures = []
    for fixture in manifest["fixtures"]:
        source = manifest["sources"][fixture["source"]]
        if "generator" in source:
            continue
        repository = source["repository"].removeprefix("https://github.com/")
        url = (f"https://raw.githubusercontent.com/{repository}/{source['commit']}/"
               + urllib.parse.quote(fixture["upstreamPath"]))
        with urllib.request.urlopen(url, timeout=60) as response:
            upstream = response.read()
        if sha256(upstream) != fixture["sha256"]:
            failures.append(f"{fixture['id']}: {url} no longer matches the manifest")
    return failures


def check_tools(manifest):
    failures = []
    for fixture in manifest["fixtures"]:
        path = ROOT / fixture["file"]
        password = ["--password=" + fixture["userPassword"]] if "userPassword" in fixture else []
        result = subprocess.run(["qpdf", "--suppress-recovery", "--check", *password, path], capture_output=True)
        warning = fixture.get("qpdfWarning")
        if result.returncode != (3 if warning else 0) or (warning and warning.encode() not in result.stderr):
            failures.append(f"{fixture['id']}: unexpected qpdf status {result.returncode} or warning")
        if "images" in fixture["expected"]:
            rows = subprocess.check_output(["pdfimages", "-list", path]).splitlines()[2:]
            if len(rows) != fixture["expected"]["images"]:
                failures.append(f"{fixture['id']}: Poppler counted {len(rows)} images")
    return failures


def check_updates(manifest, cli):
    """Reopen the same updates as CorpusChecks without relying on Blattkern to read its own output."""
    import pikepdf

    failures = []
    checked = 0
    with TemporaryDirectory() as work:
        payload = Path(work) / "0-test.txt"
        payload.write_bytes(b"test")
        added = dict(displayName=payload.name, relationship=None, sha256=sha256(payload.read_bytes()),
                     mediaType="text/plain", declaredSize=4, bytes=4)
        for fixture in manifest["fixtures"]:
            if {"open", "append"}.intersection(fixture.get("refusals", {})):
                continue
            source = ROOT / fixture["file"]
            result = Path(work) / source.name
            subprocess.run([cli, "append", source, payload.name, "text/plain", payload, result], check=True)
            subprocess.run(["qpdf", "--suppress-recovery", "--check", result], check=True, stdout=subprocess.DEVNULL)
            expected = fixture["expected"]
            with pikepdf.open(result, attempt_recovery=False) as pdf:
                if len(pdf.pages) != expected["pages"]:
                    failures.append(f"{fixture['id']}: page count changed after append")
                if describe_files(pdf.Root)["attachments"] != [added, *expected["attachments"]]:
                    failures.append(f"{fixture['id']}: appended attachment metadata or payloads differ")
            checked += 1
    print(f"Checked {checked} incremental updates with recovery disabled.")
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
        for key in sorted((set(expected) - {"text", "images"}) | set(facts)):
            if key not in facts:
                failures.append(f"{fixture['id']}: {key} is absent")
            elif key not in expected or expected[key] != facts[key]:
                failures.append(f"{fixture['id']}: {key} is {json.dumps(facts[key], ensure_ascii=False)}")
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
    elif arguments == ["tools"]:
        failures += check_tools(manifest)
    elif len(arguments) == 2 and arguments[0] == "updates":
        failures += check_updates(manifest, arguments[1])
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
