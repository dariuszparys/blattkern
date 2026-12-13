"""Check that compression alone preserves the benchmark carriers, including decoded fonts and rendered pages."""

import argparse
import hashlib
import json
from pathlib import Path
import subprocess


def carrier_objects(pdf):
    command = ["qpdf", "--suppress-recovery"]
    subprocess.run([*command, "--check", pdf], stdout=subprocess.DEVNULL, check=True)
    data = subprocess.check_output([*command, "--json", "--json-key=qpdf", "--json-stream-data=inline",
                                    "--decode-level=generalized", pdf])
    # qpdf includes decoded stream data and drops /Filter and /Length. The file
    # identifier hashes the stored representation and should differ between runs.
    _, objects = json.loads(data)["qpdf"]
    del objects["trailer"]["value"]["/ID"]
    return objects


def raster_hash(pdf):
    digest = hashlib.sha256()
    with subprocess.Popen(["pdftoppm", "-r", "288", pdf], stdout=subprocess.PIPE) as process:
        while chunk := process.stdout.read(1 << 20):
            digest.update(chunk)
    if process.returncode:
        raise subprocess.CalledProcessError(process.returncode, process.args)
    return digest.digest()


def compare(plain, compressed):
    runs = [json.loads((root / "outputs.json").read_bytes()) for root in (plain, compressed)]
    if (runs[0]["subset"] != runs[1]["subset"] or runs[0]["compression"] or not runs[1]["compression"]):
        raise ValueError("Expected the same embedding mode, first without compression and then with it.")
    for name in ("one-page", "two-page", "sixteen-page"):
        before, after = [next(w for w in run["workloads"] if w["id"] == name) for run in runs]
        if before["fontProgramSha256"] != after["fontProgramSha256"]:
            raise ValueError(f"{name}: the decoded font program changed.")
        if any(before[key] <= after[key] for key in ("carrierBytes", "hybridBytes")):
            raise ValueError(f"{name}: expected both outputs to shrink.")
        paths = [root / name / "carrier.pdf" for root in (plain, compressed)]
        for path, record in zip(paths, (before, after)):
            if hashlib.sha256(path.read_bytes()).hexdigest() != record["carrierSha256"]:
                raise ValueError(f"{path} differs from the measured carrier.")
        if carrier_objects(paths[0]) != carrier_objects(paths[1]):
            raise ValueError(f"{name}: qpdf found different decoded objects.")
        text = [subprocess.check_output(["pdftotext", "-bbox", path, "-"]) for path in paths]
        if text[0] != text[1] or raster_hash(paths[0]) != raster_hash(paths[1]):
            raise ValueError(f"{name}: Poppler text, geometry or rendered pages changed.")
        print(f"{name} passed with identical decoded objects, text, geometry and 288 dpi rendering.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("plain", type=Path)
    parser.add_argument("compressed", type=Path)
    args = parser.parse_args()
    compare(args.plain, args.compressed)
