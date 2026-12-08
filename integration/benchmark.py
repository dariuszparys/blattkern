"""Measure the public byte-array extraction path after checking the matching comparison table."""
import argparse
import csv
import json
from pathlib import Path
from statistics import geometric_mean, median
import subprocess
import os

p = argparse.ArgumentParser(description=__doc__)
p.add_argument("comparison", type=Path)
args = p.parse_args()
out = args.comparison
with (out / "comparison.tsv").open() as f:
    rows = [r for r in csv.DictReader(f, delimiter="\t") if r["input"].startswith("corpus/") and r["operation"] == "extract"]
if len(rows) != 104 or any(r["match"] != "True" for r in rows):
    raise ValueError("The complete public corpus must pass extraction parity before measuring")
paths = {r["sha256"] for r in rows}
logs = [json.loads(s) for s in (out / "reference.jsonl").read_text().splitlines()]
inputs = out / "benchmark-inputs.txt"
inputs.write_text("".join(r["path"] + "\n" for r in logs if r["operation"] == "extract" and r["digest"] in paths and 'hybrid-samples' in r["path"]))
env = {**os.environ, "DOTNET_TieredCompilation": "0", "DOTNET_gcServer": "0", "DOTNET_ReadyToRun": "1"}
medians = []
for label in ("reference", "candidate"):
    dest = out / (label + "-timing.jsonl")
    with dest.open("w") as f:
        subprocess.run(["dotnet", out / f"{label}-build/bin/Probe/release/Probe.dll", "benchmark", inputs], env=env, stdout=f, check=True)
    records = [json.loads(s) for s in dest.read_text().splitlines()]
    medians.append({path: {metric: median(x[metric] for x in records if x["path"] == path) for metric in ("micros","bytes")}
                    for path in inputs.read_text().splitlines()})
a, b = medians
print({metric: geometric_mean(b[k][metric] / a[k][metric] for k in a) for metric in ("micros", "bytes")})
