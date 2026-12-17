"""Verify matching native and JIT NuGet consumers and record independently computed hashes."""
import argparse
import hashlib
import json
from pathlib import Path
import platform
import shutil
import struct
import subprocess
from tempfile import TemporaryDirectory

from compare_consumer_reports import CULTURES, FONT_SHA256
from offline_consumer import run_offline


def digest(data):
    return hashlib.sha256(data).hexdigest()


def generate_fresh_pdf(executable, mode, directory, offline):
    output = directory / f"searchable-{mode}.pdf"
    requested = CULTURES[mode]
    args = ["write-text-fixture", directory, output, requested]
    if offline:
        stdout = run_offline(executable, args, directory)
    else:
        stdout = subprocess.check_output([executable, *args], cwd=directory, text=True)
    observed = stdout.splitlines()
    if observed != [requested, requested]:
        raise ValueError(f"{mode} expected culture and UI culture {requested}, got {observed}")
    pdf = output.read_bytes()
    if not pdf.startswith(b"%PDF-1.7") or not pdf.endswith(b"%%EOF\n"):
        raise ValueError(f"{mode} did not generate a complete PDF 1.7 fixture")
    return dict(culture=observed[0], uiCulture=observed[1], sha256=digest(pdf))


def native_format(executable, rid):
    if rid != "win-x64":
        description = subprocess.check_output(["file", "-b", executable], text=True).strip()
        tags = ("Mach-O", "arm64") if rid == "osx-arm64" else ("ELF", "x86-64")
        assert all(tag in description for tag in tags), description
        return description.split(",")[0]

    # The DOS stub points to the PE signature and COFF header at e_lfanew.
    with executable.open("rb") as image:
        dos = image.read(64)
        if len(dos) != 64 or dos[:2] != b"MZ":
            raise ValueError(f"{executable} has no PE DOS header")
        image.seek(struct.unpack_from("<I", dos, 60)[0])
        coff = image.read(24)
        if len(coff) != 24 or coff[:4] != b"PE\0\0":
            raise ValueError(f"{executable} has no PE signature")
        machine = struct.unpack_from("<H", coff, 4)[0]
        size, flags = struct.unpack_from("<HH", coff, 20)
        if machine != 0x8664 or not flags & 0x0002 or flags & 0x2000:
            raise ValueError(f"{executable} is not an AMD64 executable image")
        optional = image.read(size)
        if len(optional) != size or size < 112 or struct.unpack_from("<H", optional)[0] != 0x20b:
            raise ValueError(f"{executable} has no PE32+ optional header")
        directories = struct.unpack_from("<I", optional, 108)[0]
        if directories > (size - 112) // 8:
            raise ValueError(f"{executable} has a truncated PE data directory")
        # A regular managed PE has a CLR runtime header at data-directory index 14.
        if directories > 14 and optional[112 + 14 * 8:112 + 15 * 8] != bytes(8):
            raise ValueError(f"{executable} contains a CLR runtime header")
    return "PE32+ executable x86-64"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("jit", type=Path)
    parser.add_argument("native", type=Path)
    parser.add_argument("feed", type=Path)
    parser.add_argument("rid")
    parser.add_argument("report", type=Path)
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    rid = args.rid
    targets = {"Darwin": ("osx-arm64", ("arm64",)), "Linux": ("linux-x64", ("x86_64",)),
               "Windows": ("win-x64", ("amd64", "x86_64"))}
    host_rid, architectures = targets[platform.system()]
    assert rid == host_rid and platform.machine().lower() in architectures, (rid, platform.machine())
    file_type = native_format(args.native, rid)

    fixtures = Path(__file__).resolve().parents[1] / "fixtures"
    original = fixtures / "classic-invoice.pdf"
    invoice = (fixtures / "factur-x.xml").read_bytes()
    payload = b"\x00Blattkern\r\nendstream\xff"
    expected = (fixtures / "factur-x.xml.sha256").read_text().split()[0]
    assert digest(invoice) == expected
    results = {}
    fresh_pdf = {}
    with TemporaryDirectory() as work:
        directory = Path(work).resolve()
        font = directory / "fonts" / "Lato-Regular.ttf"
        font.parent.mkdir()
        shutil.copyfile(fixtures / "fonts" / font.name, font)
        font_hash = digest(font.read_bytes())
        if font_hash != FONT_SHA256:
            raise ValueError(f"Staged Lato fixture has unexpected SHA-256 {font_hash}")
        attachment = directory / "payload.bin"
        attachment.write_bytes(payload)
        # Run the published executable on its own, apart from build outputs or managed assemblies.
        standalone = directory / "standalone" / ("Consumer.exe" if rid == "win-x64" else "Consumer")
        standalone.parent.mkdir()
        shutil.copy2(args.native, standalone)
        for mode, exe in (("jit", args.jit.resolve()), ("native-aot", standalone)):
            fresh_pdf[mode] = generate_fresh_pdf(exe, mode, directory, args.offline)
            subprocess.run([exe, "backend-check", fixtures.parent], cwd=exe.parent, check=True)
            chained = fixtures / "reader" / "chained-payload.pdf"
            listing = json.loads(subprocess.check_output([exe, "list", "--json", chained], cwd=exe.parent))
            assert listing == [dict(index=0, displayName="factur-x.xml", mediaType="text/xml",
                                    declaredSize=None, relationship=None)], listing
            assert subprocess.check_output([exe, "extract", "--index", "0", chained], cwd=exe.parent) == invoice
            output = directory / f"{mode}.pdf"
            assert subprocess.check_output([exe, "extract", original, "factur-x.xml"], cwd=exe.parent) == invoice
            subprocess.run([exe, "append", original, "second.bin", "application/octet-stream", attachment, output],
                           cwd=exe.parent, check=True)
            assert output.read_bytes().startswith(original.read_bytes())
            assert subprocess.check_output([exe, "extract", output, "factur-x.xml"], cwd=exe.parent) == invoice
            assert subprocess.check_output([exe, "extract", output, "second.bin"], cwd=exe.parent) == payload
            results[mode] = digest(output.read_bytes())
    assert results["jit"] == results["native-aot"]
    [pkg] = args.feed.glob("*.nupkg")
    data = dict(rid=rid, sdk=subprocess.check_output(["dotnet", "--version"], text=True).strip(),
                package=pkg.name, packageSha256=digest(pkg.read_bytes()), runtimeDependencies=[],
                backendChecks=["extract", "preflight", "archival-write", "page-evidence", "per-document-parser-limit",
                               "carrier-repairs", "font-embedding", "object-offsets", "pdf-headers", "indirect-names",
                               "cross-references", "direct-attachments", "empty-unicode-mappings", "inline-images",
                               "page-inheritance", "signature-history"],
                nativeFormat=file_type,
                inputSha256=digest(original.read_bytes()), invoiceSha256=expected,
                addedPayloadSha256=digest(payload), outputSha256=results,
                offlineGeneration=args.offline, fontSha256=font_hash, freshPdf=fresh_pdf)
    args.report.write_text(json.dumps(data, indent=2) + "\n")
    print(args.report.read_text(), end="")


if __name__ == "__main__":
    main()
