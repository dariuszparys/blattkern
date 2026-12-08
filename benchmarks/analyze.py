"""Verify the frozen benchmark matrix and report per-fixture median batch averages."""

import argparse
import csv
import hashlib
import json
import math
import os
import sys
from dataclasses import dataclass, field
from fractions import Fraction
from pathlib import Path
from statistics import median


CASES = (("extract", "raitung"), ("extract", "blattkern"), ("list", "blattkern"), ("append", "blattkern"))
HEADER = "fixture,operation,implementation,sample,operations,stopwatch_frequency_hz,elapsed_ticks,managed_bytes,status,error".split(",")
MAX_LONG = 2**63 - 1


@dataclass
class Group:
    samples: dict = field(default_factory=dict)
    invalid: bool = False

    def medians(self):
        if self.invalid:
            return None
        times, allocations = zip(*self.samples.values())
        return median(times), median(allocations)


def plan(path):
    source = json.loads(path.read_bytes())
    if (not isinstance(source, dict) or source.get("schemaVersion") != 1
            or not isinstance(source.get("fixtures"), list) or not source["fixtures"]):
        raise ValueError("Expected a nonempty version 1 corpus manifest.")
    batch_sizes = {}
    for fixture in source["fixtures"]:
        name, size = fixture["id"], fixture["operationsPerSample"]
        if not isinstance(name, str) or not name or name in batch_sizes or type(size) is not int or size <= 0:
            raise ValueError(f"Invalid or duplicate fixture in the frozen manifest: {fixture!r}")
        batch_sizes[name] = size
    return batch_sizes


def integer(row, name, minimum):
    value = row[name]
    if value is None or not value.isascii() or not value.isdigit() or len(value) > 19:
        raise ValueError(f"invalid {name} {value!r}")
    result = int(value)
    if not minimum <= result <= MAX_LONG:
        raise ValueError(f"{name} outside its range: {value}")
    return result


def read_samples(path, batch_sizes, count):
    groups = {(name, op, impl): Group() for name in batch_sizes for op, impl in CASES}
    issues = []
    frequencies = set()
    rows = 0
    with path.open(encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream, strict=True)
        if reader.fieldnames != HEADER:
            raise ValueError(f"Unexpected CSV header. Expected {','.join(HEADER)}")
        for row in reader:
            rows += 1
            key = row["fixture"], row["operation"], row["implementation"]
            group = groups.get(key)
            label = f"CSV line {reader.line_num} ({'/'.join(s or '?' for s in key)})"
            try:
                if group is None:
                    raise ValueError("unexpected fixture, operation or implementation")
                if None in row or any(value is None for value in row.values()):
                    raise ValueError("wrong number of CSV fields")
                sample = integer(row, "sample", 1)
                if sample > count or sample in group.samples:
                    raise ValueError(f"unexpected or duplicate sample {sample}")
                group.samples[sample] = None
                if row["status"] != "ok" or row["error"]:
                    raise ValueError(f"sample {sample} status {row['status']!r}, diagnostic {row['error']!r}")
                operations = integer(row, "operations", 1)
                if operations != batch_sizes[key[0]]:
                    raise ValueError(f"expected {batch_sizes[key[0]]} operations, got {operations}")
                frequency = integer(row, "stopwatch_frequency_hz", 1)
                elapsed = integer(row, "elapsed_ticks", 1)
                allocated = integer(row, "managed_bytes", 0)
                frequencies.add(frequency)
                group.samples[sample] = (Fraction(elapsed * 1_000_000, frequency * operations),
                                         Fraction(allocated, operations))
            except ValueError as error:
                if group is not None:
                    group.invalid = True
                issues.append(f"{label}: {error}")
    for key, group in groups.items():
        missing = sorted(set(range(1, count + 1)) - group.samples.keys())
        if missing:
            group.invalid = True
            issues.append(f"{'/'.join(key)}: missing samples {', '.join(map(str, missing))}")
    if len(frequencies) > 1:
        issues.append("The recorded stopwatch frequency changed within the run.")
    return {key: group.medians() for key, group in groups.items()}, issues, rows


def positive_gate(ratios):
    # Compare exactly at 50%, independently of the rounded geometric mean displayed below.
    return math.prod(ratios) <= Fraction(1, 2) ** len(ratios)


def geometric_mean(ratios):
    return math.exp(math.fsum(math.log(float(r)) for r in ratios) / len(ratios))


def formatted(value, digits):
    return "—" if value is None else f"{float(value):,.{digits}f}".rstrip("0").rstrip(".")


def cell(text):
    return str(text).replace("|", r"\|").replace("\r", " ").replace("\n", " ")


def source_link(path, output_dir):
    return f"[{cell(path.name)}](<{os.path.relpath(path.resolve(), output_dir)}>)"


def check_run_metadata(path, manifest, count, issues):
    # The release runner publishes this sidecar before starting the timed process.
    if not path.is_file():
        return
    try:
        run = json.loads(path.read_bytes())
        if run["corpusManifestSha256"] != hashlib.sha256(manifest.read_bytes()).hexdigest():
            issues.append("The run metadata identifies a different frozen manifest.")
        if run["samples"] != count:
            issues.append(f"The run metadata declared {run['samples']} samples per workload, but {count} were requested.")
    except (OSError, KeyError, TypeError, ValueError) as error:
        issues.append(f"Unusable run metadata: {error}")


def report(batch_sizes, measurements, issues, rows, args):
    directory = args.output.resolve().parent if args.output else Path.cwd()
    times, allocations, zero_pairs = [], [], []
    extract = ["| Fixture | Raitung µs/op | Blattkern µs/op | Time ratio | Raitung B/op | Blattkern B/op | Allocation ratio |",
               "| --- | ---: | ---: | ---: | ---: | ---: | ---: |"]
    other = ["| Fixture | List µs/op | List B/op | Append µs/op | Append B/op |",
             "| --- | ---: | ---: | ---: | ---: |"]
    for name in batch_sizes:
        baseline = measurements[name, "extract", "raitung"]
        candidate = measurements[name, "extract", "blattkern"]
        base_time, base_bytes = baseline or (None, None)
        new_time, new_bytes = candidate or (None, None)
        time_ratio = byte_ratio = "—"
        if baseline and candidate:
            times.append(new_time / base_time)
            time_ratio = f"{float(times[-1]):.4f}×"
            if base_bytes and new_bytes:
                allocations.append(new_bytes / base_bytes)
                byte_ratio = f"{float(allocations[-1]):.4f}×"
            else:
                passed = 2 * new_bytes <= base_bytes
                zero_pairs.append(passed)
                byte_ratio = "direct pass" if passed else "direct miss"
        extract.append("| " + " | ".join([cell(name), formatted(base_time, 3), formatted(new_time, 3), time_ratio,
                                          formatted(base_bytes, 2), formatted(new_bytes, 2), byte_ratio]) + " |")
        lt, lb = measurements[name, "list", "blattkern"] or (None, None)
        at, ab = measurements[name, "append", "blattkern"] or (None, None)
        other.append("| " + " | ".join([cell(name), formatted(lt, 3), formatted(lb, 2),
                                        formatted(at, 3), formatted(ab, 2)]) + " |")

    if issues:
        code = 2
        outcome = "**INVALID.** The run has incomplete or inconsistent evidence. No aggregate qualifies for the gate."
    else:
        passed = positive_gate(times) and positive_gate(allocations) and all(zero_pairs)
        code = 0 if passed else 1
        outcome = ("**PASS.** Both extraction metrics met the 50% target." if passed else
                   "**MISSED.** At least one extraction metric exceeded the 50% target.")
        outcome += f" The geometric mean time ratio was **{geometric_mean(times):.4f}×**."
        if allocations:
            outcome += f" The geometric mean allocation ratio over positive pairs was **{geometric_mean(allocations):.4f}×**."
        if zero_pairs:
            outcome += f" Zero-allocation pairs passed the direct test on {sum(zero_pairs)} of {len(zero_pairs)} fixtures."

    raw = source_link(args.raw, directory)
    corpus = source_link(args.manifest, directory)
    lines = ["# Benchmark measurements", "", outcome, "",
             f"The frozen corpus contains {len(batch_sizes)} fixtures. Expected {args.samples} samples for each of "
             f"{len(CASES)} workloads per fixture. Observed {rows} CSV rows. {raw} · {corpus}", "",
             f"Raw CSV SHA-256 `{hashlib.sha256(args.raw.read_bytes()).hexdigest()}`. "
             f"Manifest SHA-256 `{hashlib.sha256(args.manifest.read_bytes()).hexdigest()}`.", "",
             "## Open and extract", "",
             "Ratios divide Blattkern by Raitung. Each cell is the median of the per-operation batch averages. "
             "Each fixture contributes equally to the geometric mean. A zero allocation on either side gets the direct "
             "test `2 × Blattkern bytes ≤ Raitung bytes` and is excluded from the allocation geometric mean.", "",
             *extract, "", "## List and append", "",
             "Blattkern list measures the first listing on a pre-opened document. Append measures a fresh open and "
             "one incremental update to a memory destination. Each figure is per operation.", "", *other]
    if issues:
        lines += ["", "## Evidence problems", "",
                  "An em dash marks a workload with missing or unusable samples. The raw CSV retains all observations.", ""]
        lines += ["- " + cell(issue) for issue in issues]
    return "\n".join(lines) + "\n", code


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("raw", type=Path, help="combined raw CSV produced by the release benchmark harness")
    parser.add_argument("--manifest", type=Path, default=Path(__file__).parent / "corpus" / "manifest.json")
    parser.add_argument("--samples", type=int, default=31, help="predeclared sample count per workload (default 31)")
    parser.add_argument("--output", type=Path, help="write the Markdown report here (default stdout)")
    args = parser.parse_args()
    if args.samples < 15 or args.samples % 2 == 0:
        parser.error("--samples must be odd and at least 15")
    if args.output and args.output.resolve() in (args.raw.resolve(), args.manifest.resolve()):
        parser.error("--output must be distinct from the raw CSV and corpus manifest")
    try:
        batch_sizes = plan(args.manifest)
        measurements, issues, rows = read_samples(args.raw, batch_sizes, args.samples)
        check_run_metadata(args.raw.parent / "environment.json", args.manifest, args.samples, issues)
        markdown, code = report(batch_sizes, measurements, issues, rows, args)
    except (OSError, KeyError, TypeError, ValueError, csv.Error) as error:
        markdown, code = f"# Benchmark measurements\n\n**INVALID.** {cell(error)}\n", 2
    if args.output:
        args.output.write_text(markdown, encoding="utf-8")
    else:
        sys.stdout.write(markdown)
    return code


if __name__ == "__main__":
    sys.exit(main())
