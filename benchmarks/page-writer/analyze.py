"""Verify the page-writing benchmark evidence and report median batch averages, output sizes and checks."""

import argparse
import csv
import hashlib
import json
import re
import sys
import xml.etree.ElementTree as ET
from fractions import Fraction
from pathlib import Path
from statistics import median

from run import control_source


STEPS = ("pages", "attach", "end-to-end")
REQUIRED_WORKLOADS = {"one-page", "two-page", "sixteen-page"}
HEADER = "workload,step,sample,operations,stopwatch_frequency_hz,elapsed_ticks,managed_bytes,status,error".split(",")
FIELD_COUNT = 8
MAX_LONG = 2**63 - 1


def integer(row, name, minimum):
    value = row[name]
    if value is None or not value.isascii() or not value.isdigit() or len(value) > 19:
        raise ValueError(f"invalid {name} {value!r}")
    result = int(value)
    if not minimum <= result <= MAX_LONG:
        raise ValueError(f"{name} outside its range: {value}")
    return result


def read_samples(path, batch_sizes, count):
    """Return per-operation (microseconds, bytes) pairs by workload and step, and every problem found."""
    groups = {(workload, step): {} for workload in batch_sizes for step in STEPS}
    issues = []
    frequencies = set()
    rows = 0
    with path.open(encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream, strict=True)
        if reader.fieldnames != HEADER:
            raise ValueError(f"Unexpected CSV header. Expected {','.join(HEADER)}")
        for row in reader:
            rows += 1
            key = row["workload"], row["step"]
            label = f"CSV line {reader.line_num} ({'/'.join(part or '?' for part in key)})"
            try:
                if key not in groups:
                    raise ValueError("unexpected workload or step")
                if None in row or any(value is None for value in row.values()):
                    raise ValueError("wrong number of CSV fields")
                sample = integer(row, "sample", 1)
                if sample > count or sample in groups[key]:
                    raise ValueError(f"unexpected or duplicate sample {sample}")
                groups[key][sample] = None
                if row["status"] != "ok" or row["error"]:
                    raise ValueError(f"sample {sample} status {row['status']!r}, diagnostic {row['error']!r}")
                operations = integer(row, "operations", 1)
                if operations != batch_sizes[key[0]]:
                    raise ValueError(f"expected {batch_sizes[key[0]]} operations, got {operations}")
                frequency = integer(row, "stopwatch_frequency_hz", 1)
                frequencies.add(frequency)
                groups[key][sample] = (Fraction(integer(row, "elapsed_ticks", 1) * 1_000_000, frequency * operations),
                                       Fraction(integer(row, "managed_bytes", 0), operations))
            except ValueError as error:
                issues.append(f"{label}: {error}")
    for key, samples in groups.items():
        missing = sorted(set(range(1, count + 1)) - samples.keys())
        if missing:
            issues.append(f"{'/'.join(key)}: missing samples {', '.join(map(str, missing))}")
        if None in samples.values():
            issues.append(f"{'/'.join(key)}: at least one sample is invalid")
    if len(frequencies) > 1:
        issues.append("The recorded stopwatch frequency changed within the run.")
    return groups, issues, rows


def check_writer(outputs, environment):
    """Validate the writer identity before using its mode to interpret stream sizes."""
    if not {"subset", "compression", "pageWriter"}.intersection(outputs):
        return  # The original full-embedding results predate these fields.
    subset, writer = outputs["subset"], outputs["pageWriter"]
    if not isinstance(subset, bool) or not isinstance(writer, str) or not writer:
        raise ValueError("Expected a boolean subset flag and a pageWriter version in outputs.json.")
    compression = outputs.get("compression", False)
    if type(compression) is not bool:
        raise ValueError("Expected a boolean compression flag.")
    if "compression" in outputs or "controlSource" in environment:
        if environment["controlSource"] != control_source(subset, compression) or "compression" not in outputs:
            raise ValueError("Control source does not match the embedding and compression modes.")
    if subset or compression:
        if not writer.endswith("+" + environment["harnessCommit"]):
            raise ValueError("The candidate writer revision differs from the committed harness.")
    elif writer != outputs["blattkern"]:
        raise ValueError("The full-embedding page writer differs from the released backend.")


def check_outputs(workload, outputs):
    """Yield the problems in the harness's record of one checked carrier and invoice."""
    name = workload["id"]
    fields = workload["fields"]
    font_bytes, xml = outputs["font"]["bytes"], outputs["invoiceXml"]
    subset = outputs.get("subset", False)
    if workload["preflightProblems"] != 0:
        yield f"{name}: Raitung's preflight reported problems for the carrier"
    if workload["extractedBytes"] != xml["bytes"] or workload["extractedSha256"] != xml["sha256"]:
        yield f"{name}: the extracted XML differs from the invoice fixture"
    if (workload["consistency"] != "Consistent" or len(fields) != FIELD_COUNT
            or any(field["outcome"] != "Found" for field in fields)):
        yield f"{name}: Raitung did not find all {FIELD_COUNT} invoice fields in the visible text"
    size = workload["fontStreamBytes"]
    if type(size) is not int or type(workload["fontStreams"]) is not int or type(font_bytes) is not int:
        raise ValueError(f"{name}: expected integer font counts and sizes")
    program = size
    if "compression" in outputs:
        program, digest = workload["fontProgramBytes"], workload["fontProgramSha256"]
        if type(program) is not int or not re.fullmatch("[0-9a-f]{64}", digest):
            raise ValueError(f"{name}: invalid decoded font length or digest")
        if not subset and digest != outputs["font"]["sha256"]:
            yield f"{name}: the full font program differs from the pinned input"
        if not (0 < size < program if outputs["compression"] else size == program):
            yield f"{name}: stored font size does not match the compression mode"
    if workload["fontStreams"] != 1 or not (0 < program < font_bytes if subset else program == font_bytes):
        yield f"{name}: expected one {'subset' if subset else 'full'} embedded font program"
    if not workload["fontStreamBytes"] < workload["carrierBytes"] < workload["hybridBytes"]:
        yield f"{name}: implausible font, carrier and hybrid sizes"


def check_validation(directory, workload, validated):
    """Yield the problems in the validator reports for one hybrid invoice."""
    name = workload["id"]
    if validated is None or validated.get("invoiceSha256") != workload["hybridSha256"]:
        yield f"{name}: validation.json does not cover the measured hybrid invoice"
        return
    try:
        vera = ET.parse(directory / validated["verapdf"]).getroot()
        mustang = ET.parse(directory / validated["mustang"]).getroot()
    except (OSError, ET.ParseError) as error:
        yield f"{name}: unreadable validator report: {error}"
        return
    if vera.find("jobs/job/validationReport[@isCompliant='true'][@profileName='PDF/A-3b validation profile']") is None:
        yield f"{name}: veraPDF did not report PDF/A-3b compliance"
    if (any(mustang.find(f"{path}[@status='valid']") is None for path in ("pdf/summary", "xml/summary", "summary"))
            or mustang.find(".//warning") is not None or mustang.find(".//error") is not None):
        yield f"{name}: Mustang did not pass the PDF and invoice without warnings"


def number(value, digits=0):
    return f"{float(value):,.{digits}f}"


def percent(part, whole):
    return f"{100 * part / whole:.2f}%"


def table(header, alignment, rows):
    lines = ["| " + " | ".join(header) + " |", "| " + " | ".join(alignment) + " |"]
    lines += ["| " + " | ".join(str(cell) for cell in row) + " |" for row in rows]
    return "\n".join(lines)


def render(directory, outputs, groups, rows, count, issues):
    workloads = outputs["workloads"]
    medians = {key: (median(time for time, _ in samples.values()), median(size for _, size in samples.values()))
               for key, samples in groups.items() if samples and None not in samples.values()}
    time = lambda name, step: medians.get((name, step), (None, None))[0]
    allocated = lambda name, step: medians.get((name, step), (None, None))[1]
    show = lambda value, digits=0: "—" if value is None else number(value, digits)

    expected = len(workloads) * len(STEPS) * count
    out = ["# Page-writing benchmark measurements", ""]
    if issues:
        out += ["**INVALID.** The evidence is incomplete or a check failed.", ""]
        out += [f"- {issue}" for issue in issues] + [""]
    else:
        out += [f"**VALID.** All {rows} measured batches reproduced the checked carrier or hybrid invoice byte for byte. "
                "Every hybrid invoice passed Raitung’s checks, veraPDF and Mustang outside the timed interval.", ""]
    writer = outputs.get("pageWriter", outputs["blattkern"])
    out += [f"The run measured {len(workloads)} workloads with page writer `{writer}` and "
            f"Raitung.Pdf {outputs['raitungPdf'].split('+')[0]} using Blattkern {outputs['blattkern'].split('+')[0]}. "
            f"Expected {count} samples for each of {len(STEPS)} steps "
            f"per workload, {expected} rows in total. Observed {rows} CSV rows. "
            "[raw.csv](<raw.csv>) · [outputs.json](<outputs.json>) · [environment.json](<environment.json>)", "",
            f"Raw CSV SHA-256 `{hashlib.sha256((directory / 'raw.csv').read_bytes()).hexdigest()}`.", ""]

    if "compression" in outputs:
        embedding = "subset" if outputs["subset"] else "full"
        encoding = "with" if outputs["compression"] else "without"
        out += [f"The writer used {embedding} font embedding {encoding} stream compression. "
                "Font shares use stored bytes. See [outputs.json](<outputs.json>) for decoded program sizes and hashes.", ""]

    out += ["## Workloads", "",
            "Every workload registers the pinned Lato Regular font once and draws on A4 pages. "
            "A text run is one `DrawText` call and a line is one `DrawLine` call.", "",
            table(["Workload", "Pages", "Text runs", "Lines", "Glyphs drawn", "Distinct characters", "Operations per batch"],
                  ["---"] + ["---:"] * 6,
                  [[w["id"], w["pages"], number(w["textRuns"]), w["lines"], number(w["glyphs"]), w["distinctCharacters"],
                    w["operationsPerSample"]] for w in workloads]), ""]

    out += ["## Elapsed time", "",
            "Each cell is the median of the per-operation batch averages in microseconds. "
            "End to end creates the pages and attaches the invoice in one timed interval. "
            "The sum adds the two separately measured medians.", "",
            table(["Workload", "Create pages µs", "Attach invoice µs", "Sum µs", "End to end µs", "Pages share of end to end"],
                  ["---"] + ["---:"] * 5,
                  [[w["id"], show(time(w["id"], "pages"), 1), show(time(w["id"], "attach"), 1),
                    show(None if None in (time(w["id"], "pages"), time(w["id"], "attach"))
                         else time(w["id"], "pages") + time(w["id"], "attach"), 1),
                    show(time(w["id"], "end-to-end"), 1),
                    "—" if None in (time(w["id"], "pages"), time(w["id"], "end-to-end"))
                    else percent(time(w["id"], "pages"), time(w["id"], "end-to-end"))]
                   for w in workloads]), "",
            "The lowest and highest batch averages show the spread of each median.", "",
            table(["Workload", "Step", "Lowest µs", "Median µs", "Highest µs"], ["---", "---"] + ["---:"] * 3,
                  [[name, step, number(min(t for t, _ in groups[name, step].values()), 1), number(medians[name, step][0], 1),
                    number(max(t for t, _ in groups[name, step].values()), 1)]
                   for name, step in groups if (name, step) in medians]), ""]

    out += ["## Managed allocations", "",
            "Each cell is the median of the per-operation batch averages in bytes allocated on the calling thread. "
            "The last column divides the page-creation allocation by the size of the finished carrier.", "",
            table(["Workload", "Create pages B", "Attach invoice B", "End to end B", "Create pages ÷ carrier size"],
                  ["---"] + ["---:"] * 4,
                  [[w["id"], show(allocated(w["id"], "pages")), show(allocated(w["id"], "attach")),
                    show(allocated(w["id"], "end-to-end")),
                    "—" if allocated(w["id"], "pages") is None else f"{float(allocated(w['id'], 'pages') / w['carrierBytes']):.2f}×"]
                   for w in workloads]), ""]

    out += ["## Output sizes", "",
            "The font stream is the embedded TrueType program referenced by `/FontFile2`. "
            "The remaining carrier bytes hold the pages, content, font dictionaries, character maps and cross-reference table. "
            "The attachment step appends its update to the unchanged carrier.", "",
            table(["Workload", "Carrier bytes", "Font stream bytes", "Font share of carrier", "Other carrier bytes",
                   "Hybrid bytes", "Appended bytes", "Font share of hybrid"],
                  ["---"] + ["---:"] * 7,
                  [[w["id"], number(w["carrierBytes"]), number(w["fontStreamBytes"]),
                    percent(w["fontStreamBytes"], w["carrierBytes"]), number(w["carrierBytes"] - w["fontStreamBytes"]),
                    number(w["hybridBytes"]), number(w["hybridBytes"] - w["carrierBytes"]),
                    percent(w["fontStreamBytes"], w["hybridBytes"])]
                   for w in workloads]), ""]

    font = outputs["font"]
    large = [entry for entry in font["tables"] if 100 * entry["bytes"] >= font["bytes"]]
    small = [entry for entry in font["tables"] if entry not in large]
    out += ["## Input font program", "",
            f"The pinned {number(font['bytes'])}-byte font holds {number(font['glyphs'])} glyphs in {len(font['tables'])} tables. "
            "The table lengths come from the font’s table directory and exclude its header and padding.", "",
            table(["Table", "Bytes", "Share of font"], ["---", "---:", "---:"],
                  [[f"`{entry['tag']}`", number(entry["bytes"]), percent(entry["bytes"], font["bytes"])] for entry in large]
                  + [[f"{len(small)} tables below 1% each", number(sum(entry["bytes"] for entry in small)),
                      percent(sum(entry["bytes"] for entry in small), font["bytes"])]]), ""]

    out += ["## Checked outputs", "",
            "The harness checked one reference carrier and hybrid invoice per workload before timing, "
            "then compared every timed output with those bytes. The validators ran on the reference invoice.", "",
            table(["Workload", "Carrier SHA-256", "Hybrid SHA-256", "Fields found on pages", "veraPDF", "Mustang"],
                  ["---"] * 6,
                  [[w["id"], f"`{w['carrierSha256']}`", f"`{w['hybridSha256']}`",
                    ", ".join(f"{field['term']} p. {field['page']}" for field in w["fields"]),
                    f"[PDF/A-3b report](<{w['id']}/verapdf.xml>)", f"[Invoice report](<{w['id']}/mustang.xml>)"]
                   for w in workloads])]
    return "\n".join(out)


def check_environment(path, samples):
    environment = json.loads(path.read_bytes())
    if not isinstance(environment, dict):
        raise ValueError("Expected a run record in environment.json.")
    for key in ("harnessCommit", "sdk", "runtime", "architecture", "configuration", "mode"):
        if not isinstance(environment.get(key), str) or not environment[key].strip():
            raise ValueError(f"Expected a nonempty {key} in environment.json.")
    for key in ("machine", "packages", "runtimeSettings"):
        if not isinstance(environment.get(key), dict) or not environment[key]:
            raise ValueError(f"Expected a nonempty {key} record in environment.json.")
    if environment.get("samples") != samples:
        raise ValueError(f"Expected {samples} samples per step in environment.json.")
    return environment


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results", type=Path,
                        help="directory with raw.csv, outputs.json, environment.json, validation.json and the reports")
    parser.add_argument("--samples", type=int, default=31)
    parser.add_argument("--output", type=Path, help="write the Markdown summary here instead of standard output")
    args = parser.parse_args()
    try:
        environment = check_environment(args.results / "environment.json", args.samples)
        outputs = json.loads((args.results / "outputs.json").read_bytes())
        check_writer(outputs, environment)
        validation = json.loads((args.results / "validation.json").read_bytes())
        batch_sizes = {w["id"]: w["operationsPerSample"] for w in outputs["workloads"]}
        if len(batch_sizes) != len(outputs["workloads"]):
            raise ValueError("Expected uniquely named workloads in outputs.json.")
        missing = REQUIRED_WORKLOADS.difference(batch_sizes)
        if missing:
            raise ValueError(f"Missing required workloads in outputs.json: {', '.join(sorted(missing))}")
        groups, issues, rows = read_samples(args.results / "raw.csv", batch_sizes, args.samples)
        validated = {entry["id"]: entry for entry in validation["workloads"]}
        for workload in outputs["workloads"]:
            issues += check_outputs(workload, outputs)
            issues += check_validation(args.results, workload, validated.get(workload["id"]))
        summary = render(args.results, outputs, groups, rows, args.samples, issues)
    except (OSError, ValueError, KeyError, TypeError, csv.Error) as error:
        print(f"Invalid benchmark evidence: {error}", file=sys.stderr)
        return 2
    if args.output:
        args.output.write_text(summary + "\n", encoding="utf-8")
    else:
        print(summary)
    for issue in issues:
        print(issue, file=sys.stderr)
    return 2 if issues else 0


if __name__ == "__main__":
    sys.exit(main())
