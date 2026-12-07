#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 1 && $# != 2 ]]; then
    echo "Usage: bash pilot/run.sh <local-raitung-checkout> [output-directory]" >&2
    exit 2
fi

root=$(cd "$(dirname "$0")/.." && pwd)
output=${2:-"$root/artifacts/pilot/reports"}
python=${PILOT_PYTHON:-python3}
commit=57fa70272d86f19f01b3017396a59ae2e59af3d8
validator=verapdf/cli@sha256:d5ee329657cf9bc4b2400392dd54c7d0a0ce9980ff6fa2da5590eebeec007cdb
mkdir -p "$root/artifacts/pilot" "$output"
work=$(mktemp -d "$root/artifacts/pilot/replay.XXXXXX")
trap 'rm -rf -- "$work"' EXIT
mkdir -p "$work/raitung" "$work/result"
git -C "$1" archive "$commit" Directory.Build.props Directory.Packages.props LICENSE NOTICE README.md THIRD-PARTY-NOTICES global.json src spike/pdf/samples |
    tar -xf - -C "$work/raitung"
cmp "$work/raitung/spike/pdf/samples/factur-x.xml" "$root/pilot/fixtures/factur-x.xml"

validate_pdf() {
    local file=$1
    local report=$2
    docker run --rm --platform linux/amd64 --network none \
        --mount "type=bind,source=$file,target=/data/$(basename "$file"),readonly" \
        "$validator" --flavour 3b --format xml "/data/$(basename "$file")" > "$report"
    "$python" "$root/pilot/verify.py" compliant "$report"
}

validate_pdf "$root/pilot/fixtures/carrier.pdf" "$work/result/verapdf-carrier.xml"
"$python" "$root/pilot/verify.py" selection "$work/result/selection"
dotnet build "$root/pilot/Pilot.csproj" -c Release -m:1 --disable-build-servers \
    --artifacts-path "$work/build" "-p:RaitungSource=$work/raitung"
dotnet "$work/build/bin/Pilot/release/Pilot.dll" "$root" "$work/result"
validate_pdf "$work/result/invoice.pdf" "$work/result/verapdf-invoice.xml"
"$python" "$root/pilot/verify.py" inspect "$root" "$work/raitung" "$work/result"
for file in invoice.pdf invoice-validation.json verapdf-carrier.xml verapdf-invoice.xml manifest.json; do
    cp "$work/result/$file" "$output/$file"
done
echo "Pilot passed. Reports and PDF: $output"
