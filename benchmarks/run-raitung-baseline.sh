#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 1 && $# != 3 ]]; then
    echo "Usage: bash benchmarks/run-raitung-baseline.sh <raitung-checkout> [input.pdf expected-payload.sha256]" >&2
    exit 2
fi

benchmark_dir=$(cd "$(dirname "$0")" && pwd)
input_pdf=${2:-"$benchmark_dir/../fixtures/classic-invoice.pdf"}
expected_hash=${3:-"$benchmark_dir/../fixtures/factur-x.xml.sha256"}
commit=57fa70272d86f19f01b3017396a59ae2e59af3d8
scratch_dir=$(mktemp -d)
trap 'rm -rf -- "$scratch_dir"' EXIT

mkdir "$scratch_dir/raitung" "$scratch_dir/harness"
git -C "$1" archive "$commit" Directory.Build.props Directory.Packages.props LICENSE NOTICE README.md THIRD-PARTY-NOTICES global.json src/Raitung src/Raitung.Pdf |
    tar -xf - -C "$scratch_dir/raitung"
cp "$scratch_dir/raitung/global.json" "$scratch_dir/"
cp "$benchmark_dir/Program.cs" "$benchmark_dir/RaitungBaseline.csproj" "$scratch_dir/harness/"
(
    cd "$scratch_dir"
    dotnet build harness/RaitungBaseline.csproj -c Release --disable-build-servers -m:1 >&2
)
DOTNET_TieredCompilation=0 dotnet "$scratch_dir/harness/bin/Release/net10.0/RaitungBaseline.dll" "$input_pdf" "$expected_hash"
