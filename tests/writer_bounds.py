"""Verify writer boundaries and historical signature checks with a built Blattkern CLI."""

import argparse
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

FIXTURES = Path(__file__).resolve().parents[1] / "fixtures"
sys.path.insert(0, str(FIXTURES))
from generate import classic_pdf
from reader_cases import HEADER, PAGE, PAGES, direct, eof, table, xref_stream

CATALOG = b"<< /Type /Catalog /Pages 2 0 R >>"


def startxref(pdf):
    return int(pdf.rsplit(b"startxref\n", 1)[1].splitlines()[0])


def carrier_with_entries(count):
    # Keep object numbers contiguous. The unused entries have generation 65535.
    pdf = bytearray(HEADER)
    offsets = [direct(pdf, number, value)[1] for number, value in enumerate((CATALOG, PAGES, PAGE), 1)]
    offset = len(pdf)
    pdf.extend(f"xref\n0 {count}\n".encode() + b"0000000000 65535 f \n")
    for location in offsets:
        pdf.extend(f"{location:010d} 00000 n \n".encode())
    pdf.extend(b"0000000000 65535 f \n" * (count - 4))
    pdf.extend(f"trailer\n<< /Size {count} /Root 1 0 R >>\n".encode())
    eof(pdf, offset)
    return pdf


def check_index_limits(write):
    # Derive the number of rows the change requires instead of fixing an object allocation strategy.
    sample = write("measure-rows", carrier_with_entries(4))
    xref_rows = sample[startxref(sample):].split(b"trailer", 1)[0].splitlines()
    added = sum(row.rstrip().endswith(b" n") for row in xref_rows)
    assert added > 0
    write("exactly-250000-rows", carrier_with_entries(250_000 - added))
    write("over-250000-rows", carrier_with_entries(250_001 - added), error="LimitExceeded")

    pdf = carrier_with_entries(4)
    previous = startxref(pdf)
    for _ in range(62):
        previous = table(pdf, {0: (0, 0, 65535)}, 4, f"/Prev {previous}".encode())
    last_supported = write("revision-64", pdf)
    write("revision-65", last_supported, error="LimitExceeded")


def check_header_marker(write):
    def carrier(marker, version):
        # A reference in /Version exercises the catalog override as well as the header version.
        pdf = bytearray(b"%PDF-1.7\n%" + marker + b"\n")
        entries = {0: (0, 0, 65535)}
        catalog = b"<< /Type /Catalog /Pages 2 0 R /Version 4 0 R >>"
        for number, value in enumerate((catalog, PAGES, PAGE, version), 1):
            entries[number] = direct(pdf, number, value)
        table(pdf, entries, 5)
        return pdf

    marker = b"\x80\x81\x82\x83"
    write("legacy-marker", carrier(b"a" + marker, b"/1.7"), payload=b"\xff")
    modern = carrier(b"a" + marker, b"/2.0")
    write("modern-marker-rejected", modern, payload=b"\xff", error="UnsupportedFeature")
    write("modern-ascii-revision", modern, payload=b"hello\n")
    write("modern-binary-revision", carrier(marker, b"/2.0"), payload=b"\xff")


def check_serialized_catalog(write):
    number = b"1.234567890123456789012345"
    catalog = b"<< /Type /Catalog /Pages 2 0 R /Precise " + number + b" >>"
    source = classic_pdf([catalog, PAGES, PAGE])
    output = write("decimal-precision", source)
    assert number in output[len(source):], "The revised catalog lost the original decimal precision"

    # Literal strings fit in the source object. Their hex encodings in the revised catalog exceed 4 MiB.
    literal = b"(" + b"a" * 900_000 + b") "
    catalog = b"<< /Type /Catalog /Pages 2 0 R /Keep [" + literal * 3 + b"] >>"
    write("serialized-catalog-limit", classic_pdf([catalog, PAGES, PAGE]), error="LimitExceeded")


def check_cumulative_trailers(write):
    # Each source opens: all four dictionaries fit their own per-object limit and shared 250k-value budget.
    # An append preserves Example_Keep in a fifth trailer, whose values must also fit during the next open.
    for mode in ("table", "stream"):
        for count, error in ((49_000, None), (51_000, "LimitExceeded")):
            retained = b"/Example_Keep [" + b"null " * count + b"]"
            original = classic_pdf([CATALOG, PAGES, PAGE])
            pdf = original.replace(b"/Root 1 0 R >>", b"/Root 1 0 R " + retained + b" >>")
            previous = startxref(pdf)
            for _ in range(2):
                previous = table(pdf, {0: (0, 0, 65535)}, 4, f"/Prev {previous} ".encode() + retained)
            fields = f"/Prev {previous} ".encode() + retained
            if mode == "table":
                table(pdf, {0: (0, 0, 65535)}, 4, fields)
            else:
                section = xref_stream(pdf, 4, {4: (1, len(pdf), 0)}, 5, extra=fields)
                eof(pdf, section)
            write(f"cumulative-{mode}-{count}", pdf, error=error)


def check_historical_value(write):
    # The catalog and its Fields array are identical throughout. Only the field's /V disappears.
    pdf = classic_pdf([
        b"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] >> >>", PAGES, PAGE,
        b"<< /FT /Sig /V 5 0 R >>", b"<< /Type /DocTimeStamp /SubFilter /ETSI.RFC3161 /Contents <abcd> >>",
    ])
    previous = startxref(pdf)
    changed = direct(pdf, 4, b"<< /FT /Sig >>")
    table(pdf, {4: changed}, 6, f"/Prev {previous}".encode())
    write("removed-signature-value", pdf, error="ProtectedDocument")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("cli", type=Path)
    cli = parser.parse_args().cli.resolve()
    with TemporaryDirectory() as work:
        directory = Path(work)

        def write(case, data, payload=b"sample", error=None):
            source = directory / f"{case}-input.pdf"
            output = directory / f"{case}-output.pdf"
            attachment = directory / "payload.bin"
            source.write_bytes(data)
            attachment.write_bytes(payload)
            result = subprocess.run(
                [cli, "append", source, case, "application/octet-stream", attachment, output], capture_output=True
            )
            if error is not None:
                assert result.returncode and result.stderr.startswith(error.encode() + b":"), (case, result.stderr)
                assert not output.exists(), case
                return
            assert result.returncode == 0, (case, result.stderr)
            assert subprocess.check_output([cli, "extract", output, case]) == payload, case
            return output.read_bytes()

        check_index_limits(write)
        check_header_marker(write)
        check_serialized_catalog(write)
        check_cumulative_trailers(write)
        check_historical_value(write)
    print("Verified writer index limits, binary markers, catalog serialization and historical signature values.")


if __name__ == "__main__":
    main()
