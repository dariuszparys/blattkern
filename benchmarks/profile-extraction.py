"""Attribute ExtractCandidate allocations without modifying the checkout or running the timed corpus."""
import argparse
import os
from pathlib import Path
import subprocess
import sys
import tempfile


root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("corpus", type=Path, help="directory produced by benchmarks/corpus/prepare.py")
parser.add_argument("raitung", type=Path, help="export of the Raitung commit pinned by run-corpus.sh")
args = parser.parse_args()
pilot = root / "pilot/RaitungPilot.cs"

# Make a temporary instrumented sibling of the linked original. Require each probe site to be unique.
# Splitting the original expressions lets us distinguish listing from selection and ToArray from the result.
measured = pilot.read_text()
for before, after in [
    ("class RaitungPilot", "class MeasuredPilot"),
    ("if (Select(pdf.ListAttachments()) is not { } match) return null;",
     "Phase.Mark(1);\n        var files = pdf.ListAttachments();\n        Phase.Mark(2);\n"
     "        if (Select(files) is not { } match) return null;\n        Phase.Mark(3);"),
    ("using var bytes = new MemoryStream();",
     "using var bytes = Phase.Destination ?? new MemoryStream();\n        Phase.Mark(4);"),
    ("return new EmbeddedInvoice\n",
     "Phase.Capacity = bytes.Capacity;\n        Phase.Mark(5);\n"
     "        var xml = bytes.ToArray();\n        Phase.Mark(6);\n        return new EmbeddedInvoice\n"),
    ("Xml = bytes.ToArray(), FileName = match.Name,", "Xml = xml, FileName = match.Name,"),
]:
    if measured.count(before) != 1:
        raise ValueError(f"Check the instrumented source location: {before!r}")
    measured = measured.replace(before, after)

with tempfile.TemporaryDirectory() as work:
    directory = Path(work)
    (directory / "MeasuredPilot.cs").write_text(measured)
    project = directory / "Profile.csproj"
    project.write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$(BlattkernSource)/src/Blattkern/Blattkern.csproj" />
    <ProjectReference Include="$(RaitungSource)/src/Raitung/Raitung.csproj" />
    <ProjectReference Include="$(RaitungSource)/src/Raitung.Pdf/Raitung.Pdf.csproj" />
    <Compile Include="$(BlattkernSource)/pilot/RaitungPilot.cs" Link="RaitungPilot.cs" />
    <Compile Include="$(RaitungSource)/src/Raitung.Pdf/Internal/XmpPacket.cs" Link="XmpPacket.cs" />
    <Compile Include="$(BlattkernSource)/benchmarks/allocation-profile/Program.cs" Link="Program.cs" />
  </ItemGroup>
</Project>""")
    subprocess.run(["dotnet", "build", str(project), "-c", "Release", "--disable-build-servers", "-m:1",
                    f"-p:BlattkernSource={root}", f"-p:RaitungSource={args.raitung.resolve()}"],
                   stdout=sys.stderr, check=True)
    env = dict(os.environ, DOTNET_TieredCompilation="0", DOTNET_gcServer="0", DOTNET_ReadyToRun="1")
    subprocess.run(["dotnet", str(directory / "bin/Release/net10.0/Profile.dll"), str(args.corpus.resolve())],
                   env=env, check=True)
