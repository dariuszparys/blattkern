#!/usr/bin/env bash
# Build the same CLI source twice against the nupkg on the current target platform.
set -euo pipefail
repo=$(cd "$(dirname "$0")/.." && pwd)
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT
rid=$(dotnet --info | awk '/^[[:space:]]*RID:/ {print $2; exit}')
case "$rid" in linux-x64|osx-arm64) ;; *) echo "Unsupported test RID: $rid" >&2; exit 1 ;; esac
out=${1:-"$repo/artifacts/package-checks/$rid"}
mkdir -p "$out" "$scratch/src/Blattkern" "$scratch/feed" "$scratch/consumer"
out=$(cd "$out" && pwd)
cp "$repo/src/Blattkern.Cli/Program.cs" "$scratch/consumer/"
if [[ $# -ge 2 ]]; then
    cp "$2" "$scratch/feed/"
else
    cp "$repo"/src/Blattkern/*.cs "$repo"/src/Blattkern/*.csproj "$scratch/src/Blattkern/"
    cp "$repo/README.md" "$scratch/"
    dotnet pack "$scratch/src/Blattkern" -c Release --disable-build-servers -m:1 -o "$scratch/feed"
fi
package=$(python3 - "$scratch/feed" <<'PY'
from pathlib import Path
import sys
import xml.etree.ElementTree as ET
import zipfile
[path] = Path(sys.argv[1]).glob('*.nupkg')
with zipfile.ZipFile(path) as archive:
    assert 'lib/net10.0/Blattkern.dll' in archive.namelist()
    [spec] = [n for n in archive.namelist() if n.endswith('.nuspec')]
    metadata = ET.fromstring(archive.read(spec)).find('{*}metadata')
    assert metadata.findtext('{*}id') == 'Blattkern'
    assert not metadata.findall('.//{*}dependency')
    print(metadata.findtext('{*}version'))
PY
)
cat > "$scratch/consumer/Consumer.csproj" <<EOF_PROJECT
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <ILLinkTreatWarningsAsErrors>true</ILLinkTreatWarningsAsErrors>
    <IlcTreatWarningsAsErrors>true</IlcTreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup><PackageReference Include="Blattkern" Version="[$package]" /></ItemGroup>
</Project>
EOF_PROJECT
# Keep the freshly packed version isolated from any previous build with the same version.
# The installed global cache can supply existing SDK packs. Only the local feed supplies Blattkern.
cache_feed=${NUGET_PACKAGES:-"$HOME/.nuget/packages"}
if [[ ! -d "$cache_feed" ]]; then
    cache_feed="$scratch/empty-cache"
    mkdir "$cache_feed"
fi
cat > "$scratch/NuGet.Config" <<EOF_CONFIG
<configuration>
  <packageSources><clear/>
    <add key="built" value="$scratch/feed"/>
    <add key="cached" value="$cache_feed"/>
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json"/>
  </packageSources>
  <packageSourceMapping>
    <packageSource key="built"><package pattern="Blattkern"/></packageSource>
    <packageSource key="cached"><package pattern="*"/></packageSource>
    <packageSource key="nuget.org"><package pattern="*"/></packageSource>
  </packageSourceMapping>
</configuration>
EOF_CONFIG
export NUGET_PACKAGES="$scratch/packages"
dotnet build "$scratch/consumer" -c Release --disable-build-servers -m:1 -o "$scratch/jit"
dotnet publish "$scratch/consumer" -c Release --disable-build-servers -m:1 -r "$rid" -p:PublishAot=true -o "$scratch/native"
python3 "$repo/tests/package_roundtrip.py" "$scratch/jit/Consumer" "$scratch/native/Consumer" "$scratch/feed" "$rid" "$out/report.json"
if [[ ${CHECK_WRITER_LAYOUTS:-0} == 1 ]]; then
    python3 "$repo/tests/writer.py" "$scratch/native/Consumer"
fi
