#!/usr/bin/env bash
# Requires the strict consumer's Release bin folder and Raitung's fetched inputs and conformance export.
set -euo pipefail
if [[ $# != 4 ]]; then
    echo "Usage: bash integration/profiles/validate.sh <strict-consumer-bin> <raitung-checkout> <ordinary-carrier.pdf> <new-output-dir>" >&2
    exit 2
fi
project=$(cd "$(dirname "$0")" && pwd)
consumer=$(cd "$1" && pwd)
raitung=$(cd "$2" && pwd)
carrier=$3
mkdir "$4"
out=$(cd "$4" && pwd)
mkdir "$out/pdfs" "$out/mustang"
dotnet build "$project/Profiles.csproj" -c Release -m:1 --disable-build-servers --artifacts-path "$out/build" \
    "-p:RaitungBin=$consumer" -p:NuGetAudit=false
dotnet "$out/build/bin/Profiles/release/Profiles.dll" "$raitung" "$carrier" "$out/pdfs" > "$out/raitung.jsonl"
docker run --rm --platform linux/amd64 --network none \
    --mount "type=bind,source=$out/pdfs,target=/data,readonly" \
    verapdf/cli@sha256:d5ee329657cf9bc4b2400392dd54c7d0a0ce9980ff6fa2da5590eebeec007cdb \
    --flavour 3b --format xml /data > "$out/verapdf.xml"
jar="$raitung/eng/.tools/Mustang-CLI-2.26.0.jar"
for pdf in "$out"/pdfs/*.pdf; do
    name=$(basename "$pdf" .pdf)
    docker run --rm --network none --mount "type=bind,source=$out/pdfs,target=/data,readonly" \
        --mount "type=bind,source=$jar,target=/tools/Mustang.jar,readonly" eclipse-temurin:21-jre \
        java -jar /tools/Mustang.jar --no-notices --action validate --source "/data/$name.pdf" \
        > "$out/mustang/$name.xml" 2> "$out/mustang/$name.err"
done
python3 -I "$raitung/eng/conformance_summary.py" "$out/pdfs/manifest.tsv" "$out/verapdf.xml" "$out/mustang"
