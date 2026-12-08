"""Attribute ExtractCandidate allocations on the classic and near-limit fixtures."""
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
parser.add_argument("--original", action="store_true", help="replay the original stream/ToArray diagnostic at its recorded revision")
args = parser.parse_args()
pilot = root / "pilot/RaitungPilot.cs"

if args.original:
    revision = "9c651760c18a8bac823b22ccf38fe3d6047b08d1"
    with tempfile.TemporaryDirectory() as work:
        directory = Path(work)
        archive = directory / "original.tar"
        subprocess.run(["git", "-C", str(root), "archive", "-o", str(archive), revision, "README.md",
                        "src/Blattkern", "pilot/RaitungPilot.cs", "benchmarks/profile-extraction.py",
                        "benchmarks/allocation-profile/Program.cs"], check=True)
        subprocess.run(["tar", "-xf", str(archive), "-C", str(directory)], check=True)
        subprocess.run([sys.executable, str(directory / "benchmarks/profile-extraction.py"),
                        str(args.corpus.resolve()), str(args.raitung.resolve())], check=True)
    sys.exit(0)

# Instrument an exact copy of the adapter and require every probe site to be unique.
measured = pilot.read_text()
for before, after in [
    ("class RaitungPilot", "class MeasuredPilot"),
    ("var attachments = pdf.ListAttachments();", "Phase.Mark(1);\n        var attachments = pdf.ListAttachments();"),
    ("if (Select(attachments) is not { } match) return null;",
     "Phase.Mark(2);\n        if (Select(attachments) is not { } match) return null;"),
    ("var xml = pdf.ReadAttachment(match.File.Handle);",
     "Phase.Mark(3);\n        var xml = pdf.ReadAttachment(match.File.Handle);"),
    ("return new EmbeddedInvoice\n", "Phase.Mark(4);\n        return new EmbeddedInvoice\n"),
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
    artifacts = directory / "build"
    subprocess.run(["dotnet", "build", str(project), "-c", "Release", "--disable-build-servers", "-m:1",
                    "--artifacts-path", str(artifacts),
                    f"-p:BlattkernSource={root}", f"-p:RaitungSource={args.raitung.resolve()}"],
                   stdout=sys.stderr, check=True)
    env = dict(os.environ, DOTNET_TieredCompilation="0", DOTNET_gcServer="0", DOTNET_ReadyToRun="1")
    subprocess.run(["dotnet", str(artifacts / "bin/Profile/release/Profile.dll"), str(args.corpus.resolve())],
                   env=env, check=True)
