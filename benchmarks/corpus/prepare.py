"""Materialize and verify the frozen extraction, listing and append benchmark inputs."""

import argparse
import hashlib
import json
from pathlib import Path
import shutil
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
sys.path.insert(0, str(ROOT / "fixtures"))
from reader_cases import HEADER, stream


def digest(path):
    with path.open("rb") as source:
        result = hashlib.sha256()
        for chunk in iter(lambda: source.read(1024 * 1024), b""):
            result.update(chunk)
    return result.hexdigest()


def write_large_invoice(path):
    """Scale the pilot invoice by repeating its line item and reconciling all header totals."""
    data = (ROOT / "pilot/fixtures/factur-x.xml").read_bytes()
    start = data.index(b"    <ram:IncludedSupplyChainTradeLineItem>")
    end_tag = b"    </ram:IncludedSupplyChainTradeLineItem>\n"
    end = data.index(end_tag, start) + len(end_tag)
    item = data[start:end].replace(b"<ram:LineID>1<", b"<ram:LineID>{line}<")
    item = item.replace(b"Beratung Softwarearchitektur", b"Beratung Softwarearchitektur {line}")
    count = 52_425
    amounts = {1000: count * 1000, 190: count * 190, 1190: count * 1190}
    totals = data[end:]
    for original, amount in amounts.items():
        totals = totals.replace(f">{original}.00<".encode(), f">{amount}.00<".encode())
    with path.open("wb") as target:
        target.write(data[:start])
        for i in range(1, count + 1):
            target.write(item.replace(b"{line}", f"{i:05d}".encode()))
        target.write(totals)


def embedded_data(xml):
    size = xml.stat().st_size
    yield f"<< /Type /EmbeddedFile /Subtype /text#2Fxml /Length {size} /Params << /Size {size} >> >>\nstream\n".encode()
    with xml.open("rb") as source:
        yield from iter(lambda: source.read(1024 * 1024), b"")
    yield b"\nendstream"


def page_tree(groups, per_group):
    """Build a balanced page tree with a numbered, visible statement on each page."""
    first_group = 7  # Object 6 is the font.
    first_page = first_group + groups
    count = groups * per_group
    root_kids = " ".join(f"{n} 0 R" for n in range(first_group, first_page))
    root = (f"<< /Type /Pages /Count {count} /Kids [{root_kids}] /MediaBox [0 0 595 842] "
            "/Resources << /Font << /F1 6 0 R >> >> >>").encode()
    objects = [b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"]
    for group in range(groups):
        kids = " ".join(f"{first_page + 2 * p} 0 R" for p in range(group * per_group, (group + 1) * per_group))
        objects.append(f"<< /Type /Pages /Parent 2 0 R /Count {per_group} /Kids [{kids}] >>".encode())
    for p in range(count):
        parent = first_group + p // per_group
        objects.append(f"<< /Type /Page /Parent {parent} 0 R /Contents {first_page + 2 * p + 1} 0 R >>".encode())
        text = f"BT /F1 12 Tf 36 796 Td (RE-2026-0001 - Statement annex - Page {p + 1} of {count}) Tj ET\n".encode()
        objects.append(stream(text))
    return root, objects


def write_pdf(path, xml, many_pages):
    if many_pages:
        pages, page_objects = page_tree(groups=32, per_group=32)
    else:
        pages = b"<< /Type /Pages /Count 1 /Kids [6 0 R] >>"
        page_objects = [b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << >> >>"]
    objects = [
        b"<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles 3 0 R >> >>",
        pages,
        b"<< /Names [(factur-x.xml) 4 0 R] >>",
        b"<< /Type /Filespec /F (factur-x.xml) /EF << /F 5 0 R >> >>",
        embedded_data(xml),
        *page_objects,
    ]
    with path.open("wb") as out:
        out.write(HEADER)
        offsets = []
        for number, body in enumerate(objects, start=1):
            offsets.append(out.tell())
            out.write(f"{number} 0 obj\n".encode())
            if isinstance(body, bytes):
                out.write(body)
            else:
                out.writelines(body)
            out.write(b"\nendobj\n")
        xref = out.tell()
        size = len(offsets) + 1
        out.write(f"xref\n0 {size}\n0000000000 65535 f \n".encode())
        for offset in offsets:
            out.write(f"{offset:010d} 00000 n \n".encode())
        out.write(f"trailer\n<< /Size {size} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n".encode())


def verify(path, expected_size, expected_hash):
    if path.stat().st_size != expected_size or digest(path) != expected_hash:
        raise ValueError(f"{path.name} differs from its frozen length or SHA-256")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output-dir", type=Path, default=ROOT / "artifacts/benchmarks/corpus")
    output = parser.parse_args().output_dir.resolve()
    output.mkdir(parents=True, exist_ok=True)
    manifest_path = HERE / "manifest.json"
    manifest = json.loads(manifest_path.read_bytes())
    with TemporaryDirectory(prefix=".prepare-", dir=output) as temp:
        staging = Path(temp)
        for row in manifest["fixtures"]:
            pdf = staging / row["path"]
            if row["id"] == "near-limit":
                xml = staging / "large-invoice.xml"
                write_large_invoice(xml)
            else:
                xml = ROOT / row["sourceInvoice"]
            verify(xml, row["invoiceBytes"], row["invoiceSha256"])
            if row.get("sourcePdf"):
                shutil.copyfile(ROOT / row["sourcePdf"], pdf)
            else:
                write_pdf(pdf, xml, many_pages=row["id"] == "many-pages")
            verify(pdf, row["pdfBytes"], row["pdfSha256"])
        for row in manifest["fixtures"]:
            (staging / row["path"]).replace(output / row["path"])
        shutil.copyfile(manifest_path, staging / "manifest.json")
        (staging / "manifest.json").replace(output / "manifest.json")
    print(f"Verified {len(manifest['fixtures'])} benchmark PDFs. Manifest SHA-256 {digest(manifest_path)}")


if __name__ == "__main__":
    main()
