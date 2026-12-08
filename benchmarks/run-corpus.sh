#!/usr/bin/env bash
# Run the committed harness and both pinned implementations in one process.
set -euo pipefail
if [[ $# -lt 1 || $# -gt 2 ]]; then
    echo "Usage: bash benchmarks/run-corpus.sh <raitung-checkout> [output-directory]" >&2
    exit 2
fi
root=$(cd "$(dirname "$0")/.." && pwd)
upstream=$(cd "$1" && pwd)
if [[ $# == 2 ]]; then
    mkdir -p "$2"
    out=$(cd "$2" && pwd)
else
    mkdir -p "$root/artifacts/benchmarks"
    out=$(mktemp -d "$root/artifacts/benchmarks/run.XXXXXX")
fi
for result in raw.csv runner.log environment.json summary.md manifest.json; do
    if [[ -e "$out/$result" ]]; then echo "Choose a new results directory to preserve $out/$result." >&2; exit 2; fi
done
echo "Recording results in $out" >&2
revision=$(git -C "$root" rev-parse HEAD)
pin=57fa70272d86f19f01b3017396a59ae2e59af3d8
samples=31
work=$(mktemp -d)
work=$(cd -P "$work" && pwd -P)
trap 'rm -rf -- "$work"' EXIT
source="$work/blattkern"
mkdir "$source" "$work/raitung"
git -C "$root" archive "$revision" README.md benchmarks fixtures pilot src/Blattkern | tar -xf - -C "$source"
git -C "$upstream" archive "$pin" Directory.Build.props Directory.Packages.props LICENSE NOTICE README.md THIRD-PARTY-NOTICES global.json src/Raitung src/Raitung.Pdf | tar -xf - -C "$work/raitung"
cp "$work/raitung/global.json" "$work/"
cd "$work"
python3 "$source/benchmarks/corpus/prepare.py" --output-dir "$work/corpus"
runner=("$source"/benchmarks/corpus-runner/*.csproj)
project=$(basename "${runner[0]}" .csproj)
export DOTNET_CLI_UI_LANGUAGE=en-US
dotnet build "${runner[0]}" -c Release --disable-build-servers -m:1 "-p:RaitungSource=$work/raitung" >&2
binary="$source/benchmarks/corpus-runner/bin/Release/net10.0/$project"
cp "$work/corpus/manifest.json" "$out/manifest.json"
# Disable tiering as in the original baseline. Both extractors share these GC and JIT settings.
export DOTNET_TieredCompilation=0 DOTNET_gcServer=0 DOTNET_ReadyToRun=1
python3 - "$binary.deps.json" "$revision" "$pin" "$work/corpus/manifest.json" "$samples" "$out/environment.json" <<'PY'
from datetime import datetime, timezone
from pathlib import Path
import hashlib, json, os, platform, subprocess, sys
deps, revision, pin, manifest, samples, output = sys.argv[1:]
def run(*args):
    return subprocess.check_output(args, text=True).strip()
packages = json.loads(Path(deps).read_text())['libraries']
[pdfpig] = [name for name in packages if name.split('/')[0].casefold() == 'pdfpig']
if pdfpig != 'PdfPig/0.1.17-alpha-202612060029-d6339':
    raise ValueError(f'Unexpected resolved PdfPig: {pdfpig}')
if platform.system() == 'Darwin':
    def sysctl(key):
        return run('sysctl', '-n', key)
    machine = dict(os='macOS ' + run('sw_vers', '-productVersion'), build=run('sw_vers', '-buildVersion'),
                   model=sysctl('hw.model'), cpu=sysctl('machdep.cpu.brand_string'), logicalCores=int(sysctl('hw.logicalcpu')),
                   physicalCores=int(sysctl('hw.physicalcpu')), ramBytes=int(sysctl('hw.memsize')))
elif platform.system() == 'Linux':
    cpuinfo = Path('/proc/cpuinfo').read_text().splitlines()
    cpu = next((line.split(':', 1)[1].strip() for line in cpuinfo if line.startswith('model name')), platform.machine())
    machine = dict(os=platform.freedesktop_os_release()['PRETTY_NAME'], kernel=platform.release(), cpu=cpu,
                   logicalCores=os.cpu_count(), ramBytes=os.sysconf('SC_PAGE_SIZE') * os.sysconf('SC_PHYS_PAGES'))
else:
    machine = dict(os=platform.platform(), cpu=platform.processor(), logicalCores=os.cpu_count())
data = dict(startedUtc=datetime.now(timezone.utc).isoformat(timespec='seconds'), blattkernCommit=revision,
            raitungCommit=pin, resolvedPdfPig=pdfpig, sdk=run('dotnet', '--version'), architecture=platform.machine(),
            machine=machine, loadAverageAtStart=list(os.getloadavg()), configuration='Release', mode='JIT', samples=int(samples),
            runtimeSettings={key: os.environ[key] for key in ('DOTNET_TieredCompilation','DOTNET_gcServer','DOTNET_ReadyToRun')},
            corpusManifestSha256=hashlib.sha256(Path(manifest).read_bytes()).hexdigest())
Path(output).write_text(json.dumps(data, indent=2) + '\n')
PY
run_status=0
dotnet "$binary.dll" "$work/corpus/manifest.json" "$out/raw.csv" "$samples" 2>"$out/runner.log" || run_status=$?
cat "$out/runner.log" >&2
analysis_status=0
python3 "$source/benchmarks/analyze.py" "$out/raw.csv" --manifest "$out/manifest.json" --samples "$samples" --output "$out/summary.md" || analysis_status=$?
if (( run_status != 0 )); then exit "$run_status"; fi
# A complete measurement can miss the performance target. Incomplete evidence is an error.
if (( analysis_status == 1 )); then echo 'The measured corpus missed its performance target.' >&2; exit 0; fi
exit "$analysis_status"
