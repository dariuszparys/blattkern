"""Verify matching native and JIT NuGet consumers and record independently computed hashes."""
import hashlib
import json
from pathlib import Path
import platform
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory

fixtures = Path(__file__).resolve().parents[1] / "fixtures"
jit, native, feed, rid, report = sys.argv[1:]
original = fixtures / "classic-invoice.pdf"
invoice = (fixtures / "factur-x.xml").read_bytes()
payload = b"\x00Blattkern\r\nendstream\xff"
def digest(data):
    return hashlib.sha256(data).hexdigest()

expected = (fixtures / "factur-x.xml.sha256").read_text().split()[0]
assert digest(invoice) == expected
assert rid == {"Darwin": "osx-arm64", "Linux": "linux-x64"}[platform.system()]
assert platform.machine() == {"linux-x64": "x86_64", "osx-arm64": "arm64"}[rid]
file_type = subprocess.check_output(["file", "-b", native], text=True).strip()
format_tags = ("Mach-O", "arm64") if rid == "osx-arm64" else ("ELF", "x86-64")
assert all(tag in file_type for tag in format_tags), file_type
results = {}
with TemporaryDirectory() as work:
    directory = Path(work)
    attachment = directory / "payload.bin"
    attachment.write_bytes(payload)
    # Run the published executable on its own, apart from build outputs or managed assemblies.
    standalone = directory / "standalone" / "Consumer"
    standalone.parent.mkdir()
    shutil.copy2(native, standalone)
    for mode, exe in (("jit", jit), ("native-aot", standalone)):
        output = directory / f"{mode}.pdf"
        assert subprocess.check_output([exe, "extract", original, "factur-x.xml"]) == invoice
        subprocess.run([exe, "append", original, "second.bin", "application/octet-stream", attachment, output], check=True)
        assert output.read_bytes().startswith(original.read_bytes())
        assert subprocess.check_output([exe, "extract", output, "factur-x.xml"]) == invoice
        assert subprocess.check_output([exe, "extract", output, "second.bin"]) == payload
        results[mode] = digest(output.read_bytes())
assert results["jit"] == results["native-aot"]
[pkg] = Path(feed).glob("*.nupkg")
data = dict(rid=rid, sdk=subprocess.check_output(["dotnet", "--version"], text=True).strip(),
            package=pkg.name, packageSha256=digest(pkg.read_bytes()), runtimeDependencies=[], nativeFormat=file_type.split(",")[0],
            inputSha256=digest(original.read_bytes()), invoiceSha256=expected,
            addedPayloadSha256=digest(payload), outputSha256=results)
Path(report).write_text(json.dumps(data, indent=2) + "\n")
print(Path(report).read_text(), end="")
