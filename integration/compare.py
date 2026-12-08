"""Compare public Raitung operations in independent reference and package-consuming processes."""
import argparse
from collections import Counter
import csv
import hashlib
import json
from pathlib import Path
import subprocess

from extraction_cases import generate
from install import HERE, PIN

ROOT = HERE.parent
PILOT = {"3dd90cadbcb9e3f14d119eef3537fa733954e512e2158daf1fbdae7b8bc1f0dc",
         "02bd9878bbe980d357c7f676a483dcc2dbb20cbc8aa28c185861c376fbe4427e"}


# Fixed structural rejection oracles. These describe deliberate parser/limit differences and apply
# only to the named test input, the applicable operation and the expected emitted diagnostic.
REJECTIONS = {
    "reader/bad-object-slot.pdf": "Cross-reference index does not match the compressed object number",
    "reader/free-shadow.pdf": "Unavailable object 6 0",
    "reader/hybrid-conflict.pdf": "Conflicting hybrid cross-reference entries",
    "reader/name-tree-cycle.pdf": "Repeated or cyclic EmbeddedFiles tree node",
    "reader/revision-cycle.pdf": "Cycle in cross-reference sections",
    "reader/revision-limit.pdf": "Too many PDF revisions",
    "reader/short-xref-record.pdf": "Cross-reference stream length disagrees with its record count",
    "reader/tree-depth-65.pdf": "EmbeddedFiles tree exceeds 64 levels",
    "truncated.pdf": "Missing final PDF EOF marker",
}


def rejection(name, operation, result):
    if not name.startswith("structural/"):
        return None
    fixture = name.removeprefix("structural/")
    expected = REJECTIONS.get(fixture)
    if expected is None:
        return None
    if fixture == "reader/free-shadow.pdf" and operation in ("check", "create"):
        return None
    if fixture == "reader/short-xref-record.pdf" and operation in ("check", "create"):
        expected = "The cross-reference section the file's last startxref points to could not be read"
    if operation == "validate":
        problems = result.get("Findings", []) if result.get("Status") == "Invalid" else []
    elif operation == "check":
        problems = result
    else:
        problems = result.get("problems", []) if result.get("error") == "HybridPdfException" else []
    return expected if any(expected in problem["Message"] for problem in problems) else None


def run(reference, candidate, out, operations, extra):
    out.mkdir(parents=True, exist_ok=True)
    if subprocess.check_output(["git", "-C", reference, "rev-parse", "HEAD"], text=True).strip() != PIN:
        raise ValueError(f"Expected reference {PIN}")
    stage = (candidate / ".blattkern-integration").read_text()
    supported = {"extract", "validate"} if stage == "extract" else {"extract", "validate", "check", "create", "consistency"}
    if not set(operations.split(",")) <= supported:
        raise ValueError(f"Operations exceed the installed {stage} route")
    probes = []
    for label, checkout in [("reference", reference), ("candidate", candidate)]:
        build = out / (label + "-build")
        args = ["dotnet", "build", HERE / "probe", "-c", "Release", "--artifacts-path", build,
                "-m:1", f"-p:RaitungSource={checkout}"]
        if label == "candidate":
            args.append(f"-p:RestoreConfigFile={checkout / 'NuGet.Config'}")
        subprocess.run(args, check=True)
        deps = build / "bin/Probe/release/Probe.deps.json"
        libs = json.loads(deps.read_text())["libraries"]
        candidate_refs = [k for k in libs if k.startswith("Blattkern/")]
        if bool(candidate_refs) != (label == "candidate"):
            raise ValueError(f"{label} has incorrect dependency graph")
        if label == "candidate":
            assets = json.loads((build / "obj/Raitung.Pdf/project.assets.json").read_text())
            if assets["libraries"][candidate_refs[0]]["sha512"] != (checkout / ".candidate-archive.sha512").read_text():
                raise ValueError("Restored package does not match the specified archive")
            if stage == "full" and any(k.startswith("PdfPig/") for k in libs):
                raise ValueError("Candidate production graph still includes PdfPig")
        probes.append(["dotnet", deps.with_name("Probe.dll")])
    fresh = out / "fresh.pdf"
    xml = ROOT / "pilot/fixtures/factur-x.xml"
    subprocess.run([*probes[0], "generate", ROOT / "pilot/fixtures/carrier.pdf", xml, fresh], check=True)
    if hashlib.sha256(fresh.read_bytes()).hexdigest() in PILOT:
        raise ValueError("Expected an unseen invoice")
    for probe in probes:
        subprocess.run([*probe, "verify-fresh", fresh, xml], check=True)
    generate(out / "cases")
    samples = candidate / ".tools/corpora/hybrid-samples"
    if len(list(samples.rglob("*.pdf"))) != 104:
        raise ValueError("Run just fetch-test-inputs in the candidate checkout")
    files = {"fresh.pdf": fresh, "pilot-carrier.pdf": ROOT / "pilot/fixtures/carrier.pdf",
             "pilot-invoice.pdf": ROOT / "pilot/reports/invoice.pdf"}
    for label, folder in [("structural", ROOT / "fixtures"), ("selection", out / "cases"), ("corpus", samples),
                          *((directory.name, directory) for directory in extra)]:
        if not folder.is_dir():
            raise ValueError(f"Input directory missing: {folder}")
        for path in sorted(folder.rglob("*.pdf")):
            files[f"{label}/{path.relative_to(folder)}"] = path
    paths = out / "inputs.txt"
    paths.write_text("".join(f"{p}\n" for p in files.values()))
    expected = []
    for label, probe in zip(["reference", "candidate"], probes):
        path = out / (label + ".jsonl")
        created = out / (label + "-created")
        with path.open("w") as log:
            subprocess.run([*probe, operations, paths, xml, created], stdout=log, check=True)
        rows = [json.loads(s) for s in path.read_text().splitlines()]
        # Reopen outputs of BOTH writers with the same independent reader. Compare semantics across
        # writers; each implementation also has to reproduce its own bytes at the fixed timestamp.
        written = {row["digest"]: row for row in rows if row["operation"] == "create" and "repeatable" in row["result"]}
        if written:
            index = out / (label + "-created.txt")
            index.write_text("".join(f"{created / (digest + '.pdf')}\n" for digest in written))
            oracle = subprocess.check_output([*probes[0], "extract,validate,consistency", index], text=True)
            for line in oracle.splitlines():
                decoded = json.loads(line)
                owner = written[Path(decoded["path"]).stem]["result"]
                owner[decoded["operation"]] = decoded["result"]
                if not owner["repeatable"] or not owner["originalPrefix"]:
                    raise ValueError("Writer broke prefix preservation or repeatability")
                if decoded["operation"] == "extract" and decoded["result"]["xmlSha256"] != hashlib.sha256(xml.read_bytes()).hexdigest():
                    raise ValueError("Writer changed the XML bytes")
        expected.append(rows)
    names = {str(p): name for name, p in files.items()}
    counts = Counter()
    mismatches = []
    with (out / "comparison.tsv").open("w") as report:
        w = csv.writer(report, delimiter="\t", lineterminator="\n")
        w.writerow(["input", "sha256", "operation", "reference PDF backend", "candidate PDF backend", "match", "difference", "expected", "actual"])
        for a, b in zip(*expected, strict=True):
            keys = ("path", "digest", "operation")
            if any(a[k] != b[k] for k in keys):
                raise ValueError("Comparison inputs or operation order changed")
            match = a["result"] == b["result"]
            name, op = names[a["path"]], a["operation"]
            counts[op, match] += 1
            actual = b["result"]
            accepted = rejection(name, op, actual) if not match else None
            if not match and not accepted:
                mismatches.append((name, op))
            reason = "" if match else (actual.get("detail", "") if isinstance(actual, dict) else "")
            w.writerow([name, a["digest"], op, "PdfPig", "Blattkern", match, accepted or reason or ("" if match else "public results differ"),
                        json.dumps(a["result"], ensure_ascii=False), json.dumps(actual, ensure_ascii=False)])
    print(counts)
    print(f"{len(mismatches)} unexpected differences; full public results in {out / 'comparison.tsv'}")
    return mismatches


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    for name in ("reference", "candidate", "out"):
        p.add_argument(name, type=Path)
    p.add_argument("--operations", default="extract,validate,check,create,consistency")
    p.add_argument("--include", type=Path, action="append", default=[])
    args = p.parse_args()
    raise SystemExit(bool(run(args.reference.resolve(), args.candidate.resolve(), args.out.resolve(), args.operations,
                              [d.resolve() for d in args.include])))
