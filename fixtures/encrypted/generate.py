"""Write plain.pdf and encrypt it with qpdf. qpdf picks random salts, so a new run changes the bytes.

Usage: python3 fixtures/encrypted/generate.py OUTPUT-DIRECTORY
"""
import pathlib
import subprocess
import sys

VARIANTS = {
    # name: (user password, encryption arguments, file arguments)
    "rc4-40": ("", ["40"], []),
    "rc4-40-password": ("secret", ["40"], []),
    "rc4-128-linearized": ("", ["128", "--use-aes=n"], ["--linearize"]),
    "rc4-128-password": ("Prüfung", ["128", "--use-aes=n"], []),
    "rc4-128-crypt-filter": ("", ["128", "--use-aes=n", "--force-V4"], []),
    "aes-128-object-streams": ("", ["128", "--use-aes=y"], ["--object-streams=generate"]),
    "aes-128-plain-metadata": ("secret", ["128", "--use-aes=y", "--cleartext-metadata"], []),
    "aes-128-no-copying": ("", ["128", "--use-aes=y", "--extract=n"], []),
    "aes-256-object-streams": ("", ["256"], ["--object-streams=generate"]),
    "aes-256-password": ("Prüfung", ["256"], ["--linearize"]),
    "aes-256-plain-metadata": ("", ["256", "--cleartext-metadata"], []),
    "aes-256-no-copying": ("", ["256", "--extract=n"], []),
    "aes-128-same-password": ("owner", ["128", "--use-aes=y", "--extract=n"], []),
    "aes-256-same-password": ("owner", ["256", "--extract=n"], []),
    "aes-256-revision-5": ("", ["256", "--force-R5"], []),
}


def stream(entries, data):
    return b"<< " + entries + b" /Length %d >>\nstream\n%s\nendstream" % (len(data), data)


def plain():
    xmp = (b'<?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?><x:xmpmeta xmlns:x="adobe:ns:meta/"/>'
           b'<?xpacket end="r"?>')
    objects = [
        b"<< /Type /Catalog /Pages 2 0 R /Metadata 8 0 R /AF [6 0 R] /Names << /EmbeddedFiles << /Names [(flow.csv) 6 0 R] >> >> >>",
        b"<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
        stream(b"", b"BT /F1 12 Tf 20 100 Td (Encrypted page) Tj ET"),
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        b"<< /Type /Filespec /F (flow.csv) /UF (flow.csv) /Desc (Flow) /AFRelationship /Data /EF << /F 7 0 R >> >>",
        stream(b"/Type /EmbeddedFile /Subtype /text#2Fcsv", b"time;flow\n0;1.25\n1;1.50\n"),
        stream(b"/Type /Metadata /Subtype /XML", xmp),
        b"<< /Title (Flow report) /Author () >>",
    ]
    data = b"%PDF-1.7\n%\xe2\xe3\xcf\xd3\n"
    rows = b"0000000000 65535 f \n"
    for number, body in enumerate(objects, 1):
        rows += b"%010d 00000 n \n" % len(data)
        data += b"%d 0 obj\n%s\nendobj\n" % (number, body)
    return data + (b"xref\n0 %d\n%strailer\n<< /Size %d /Root 1 0 R /Info 9 0 R /ID [<00112233445566778899aabbccddeeff> "
                   b"<00112233445566778899aabbccddeeff>] >>\nstartxref\n%d\n%%%%EOF\n"
                   % (len(objects) + 1, rows, len(objects) + 1, len(data)))


def main():
    output = pathlib.Path(sys.argv[1])
    source = output / "plain.pdf"
    source.write_bytes(plain())
    for name, (password, encryption, layout) in VARIANTS.items():
        subprocess.run(["qpdf", "--allow-weak-crypto", *(layout or ["--object-streams=disable"]), "--static-id", source,
                        "--encrypt", password, "owner", *encryption, "--", output / f"{name}.pdf"], check=True)


main()
