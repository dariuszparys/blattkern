"""Measure page creation and Raitung's attachment step with the pinned packages, then validate the invoices."""

import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
from tempfile import TemporaryDirectory, mkdtemp


ROOT = Path(__file__).resolve().parents[2]
PROJECT = "benchmarks/page-writer"
# Pin the last full-embedding, uncompressed implementation for the two single-change controls.
BASELINE = "8434af4c18646560e6278f08cb36f3e129f5b60d"  # Blattkern 0.5.1
SOURCES = (PROJECT, "fixtures/fonts", "pilot/fixtures/factur-x.xml", "tests/HandoffCarrier/HandoffInvoice.cs",
           "tests/RaitungHandoff/HandoffChecks.cs", "tests/handoff_conformance.py")
# Disable tiering as in the attachment benchmarks. Both steps share these GC and JIT settings.
RUNTIME_SETTINGS = {"DOTNET_TieredCompilation": "0", "DOTNET_gcServer": "0", "DOTNET_ReadyToRun": "1"}


def run(*command):
    return subprocess.check_output(command, text=True).strip()


def machine():
    if platform.system() == "Darwin":
        sysctl = lambda key: run("sysctl", "-n", key)
        return dict(os="macOS " + run("sw_vers", "-productVersion"), build=run("sw_vers", "-buildVersion"),
                    model=sysctl("hw.model"), cpu=sysctl("machdep.cpu.brand_string"),
                    logicalCores=int(sysctl("hw.logicalcpu")), physicalCores=int(sysctl("hw.physicalcpu")),
                    ramBytes=int(sysctl("hw.memsize")))
    if platform.system() == "Linux":
        cpuinfo = Path("/proc/cpuinfo").read_text().splitlines()
        cpu = next((line.split(":", 1)[1].strip() for line in cpuinfo if line.startswith("model name")), platform.machine())
        return dict(os=platform.freedesktop_os_release()["PRETTY_NAME"], kernel=platform.release(), cpu=cpu,
                    logicalCores=os.cpu_count(), ramBytes=os.sysconf("SC_PAGE_SIZE") * os.sysconf("SC_PHYS_PAGES"))
    return dict(os=platform.platform(), cpu=platform.processor(), logicalCores=os.cpu_count())


def load_average():
    try:
        return list(os.getloadavg())
    except (AttributeError, OSError):
        return None  # The host may not expose load averages.


def control_source(subset, compression):
    if subset == compression:
        return None
    path = "src/Blattkern/" + ("PdfPageWriter.cs" if subset else "PdfPageFont.cs")
    return {"path": path, "commit": BASELINE}


def export(revision, destination, subset, compression):
    """Extract the committed harness and inputs, so that the recorded revision identifies what ran."""
    paths = (*SOURCES, "src/Blattkern") if subset or compression else SOURCES
    archive = subprocess.Popen(["git", "-C", ROOT, "archive", revision, *paths], stdout=subprocess.PIPE)
    subprocess.run(["tar", "-xf", "-", "-C", destination], stdin=archive.stdout, check=True)
    if archive.wait():
        raise RuntimeError(f"Could not export {revision}. Commit the benchmark sources first.")
    # Only the temporary benchmark build uses an older source file. The combined
    # run uses the untouched candidate, and the baseline uses the released package.
    control = control_source(subset, compression)
    if control:
        path = control["path"]
        (destination / path).write_bytes(subprocess.check_output(["git", "-C", ROOT, "show", f"{BASELINE}:{path}"]))
    return control


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, nargs="?", help="new or empty results directory (default: under artifacts/benchmarks)")
    parser.add_argument("--samples", type=int, default=31, help="odd number of measured batches per step, at least 15")
    parser.add_argument("--subset", action="store_true", help="use the committed font subsetter")
    parser.add_argument("--compression", action="store_true", help="use the committed stream compressor")
    args = parser.parse_args()
    if not os.environ.get("MUSTANG_JAR"):
        parser.error("Set MUSTANG_JAR to the Mustang CLI 2.26.0 release jar")
    jar = Path(os.environ["MUSTANG_JAR"]).resolve(strict=True)
    if args.output:
        args.output.mkdir(parents=True, exist_ok=True)
        out = args.output.resolve()
        if any(out.iterdir()):
            parser.error(f"Choose a new or empty results directory to preserve the contents of {out}.")
    else:
        (ROOT / "artifacts/benchmarks").mkdir(parents=True, exist_ok=True)
        out = Path(mkdtemp(prefix="page-writer.", dir=ROOT / "artifacts/benchmarks"))
    print(f"Recording results in {out}", file=sys.stderr)

    revision = run("git", "-C", ROOT, "rev-parse", "HEAD")
    with TemporaryDirectory() as temporary:
        work = Path(temporary).resolve()
        source = work / "source"
        source.mkdir()
        control = export(revision, source, args.subset, args.compression)
        writer_options = []
        if args.subset or args.compression:
            writer = work / "writer"
            subprocess.run(["dotnet", "build", source / "src/Blattkern", "-c", "Release", "-o", writer,
                            "--disable-build-servers", "-m:1", "-p:AssemblyName=Blattkern.Writer",
                            f"-p:SourceRevisionId={revision}"], check=True, stdout=sys.stderr)
            writer_options = [f"-p:WriterPath={writer / 'Blattkern.Writer.dll'}"]
        subprocess.run(["dotnet", "build", source / PROJECT, "-c", "Release", "--artifacts-path", work / "build",
                        "--disable-build-servers", "-m:1", "-p:RestoreLockedMode=true", *writer_options,
                        "--source", "https://api.nuget.org/v3/index.json"],
                       check=True, stdout=sys.stderr, env=os.environ | {"DOTNET_CLI_UI_LANGUAGE": "en-US"})
        harness = work / "build/bin/PageWriterBenchmark/release/PageWriterBenchmark.dll"
        locked = json.loads((source / PROJECT / "packages.lock.json").read_bytes())["dependencies"]["net10.0"]
        environment = dict(
            startedUtc=datetime.now(timezone.utc).isoformat(timespec="seconds"), harnessCommit=revision,
            packages={name: dict(version=entry["resolved"], contentHash=entry["contentHash"]) for name, entry in locked.items()},
            sdk=run("dotnet", "--version"), architecture=platform.machine(), machine=machine(),
            loadAverageAtStart=load_average(), configuration="Release", mode="JIT", samples=args.samples,
            runtimeSettings=RUNTIME_SETTINGS, controlSource=control)

        with (out / "runner.log").open("xb") as log:
            status = subprocess.run(
                ["dotnet", harness, source / "fixtures/fonts/Lato-Regular.ttf", source / "pilot/fixtures/factur-x.xml",
                 out, str(args.samples)], stderr=log, env=os.environ | RUNTIME_SETTINGS).returncode
        log_text = (out / "runner.log").read_text()
        sys.stderr.write(log_text)
        if log_text.startswith("runtime="):
            environment["runtime"] = log_text[len("runtime="):].split(" arch=")[0]
        (out / "environment.json").write_text(json.dumps(environment, indent=2) + "\n", encoding="utf-8")
        if status not in (0, 1):
            return status  # The harness could not start. A failed measurement returns 1 and is reported by the analysis.

        # veraPDF and Mustang check each reference invoice. Every timed output equals those bytes.
        sys.path.insert(0, str(source / "tests"))
        import handoff_conformance
        outputs = json.loads((out / "outputs.json").read_bytes())
        if (outputs["subset"], outputs["compression"]) != (args.subset, args.compression):
            raise ValueError("The loaded page writer does not match the requested embedding and compression modes.")
        validated = []
        for workload in outputs["workloads"]:
            name = workload["id"]
            invoice = out / name / "invoice.pdf"
            handoff_conformance.validate_hybrid(invoice, out / name, jar)
            validated.append(dict(id=name, invoiceSha256=hashlib.sha256(invoice.read_bytes()).hexdigest(),
                                  verapdf=f"{name}/verapdf.xml", mustang=f"{name}/mustang.xml"))
        validation = dict(verapdfImage=handoff_conformance.VERAPDF_IMAGE, temurinImage=handoff_conformance.TEMURIN_IMAGE,
                          mustangCliSha256=handoff_conformance.MUSTANG_SHA256, workloads=validated)
        (out / "validation.json").write_text(json.dumps(validation, indent=2) + "\n", encoding="utf-8")
        return subprocess.run([sys.executable, source / PROJECT / "analyze.py", out, "--samples", str(args.samples),
                               "--output", out / "summary.md"]).returncode


if __name__ == "__main__":
    sys.exit(main())
