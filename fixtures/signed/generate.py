"""Sign a small PDF with pyHanko and OpenSSL. Each run creates new keys, which are not kept, so the bytes change.

Usage: python3 fixtures/signed/generate.py OUTPUT-DIRECTORY
Needs pyhanko 0.38.2, cryptography, qpdf and openssl.
"""
import datetime
import pathlib
import re
import subprocess
import sys
import tempfile
from io import BytesIO

from asn1crypto import keys, x509 as asn1_x509
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec, rsa
from cryptography.x509.oid import ExtendedKeyUsageOID, NameOID
from pyhanko.pdf_utils.incremental_writer import IncrementalPdfFileWriter
from pyhanko.sign import fields, signers
from pyhanko.sign.timestamps import DummyTimeStamper
from pyhanko_certvalidator.registry import SimpleCertificateStore

ROOT = pathlib.Path(__file__).resolve().parents[1]
RESERVED = 5000


def identity(name, key, usage=None):
    subject = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, name)])
    start = datetime.datetime(2026, 1, 1)
    builder = (x509.CertificateBuilder().subject_name(subject).issuer_name(subject).public_key(key.public_key())
               .serial_number(7).not_valid_before(start).not_valid_after(start + datetime.timedelta(days=3650))
               .add_extension(x509.SubjectKeyIdentifier.from_public_key(key.public_key()), False)
               .add_extension(x509.KeyUsage(True, True, False, False, False, False, False, False, False), True))
    if usage:
        builder = builder.add_extension(x509.ExtendedKeyUsage([usage]), True)
    return builder.sign(key, hashes.SHA256())


def private_bytes(key, encoding):
    return key.private_bytes(encoding, serialization.PrivateFormat.PKCS8, serialization.NoEncryption())


def pair(name, key, usage=None):
    certificate = identity(name, key, usage).public_bytes(serialization.Encoding.DER)
    return asn1_x509.Certificate.load(certificate), keys.PrivateKeyInfo.load(private_bytes(key, serialization.Encoding.DER))


def signer(name, key):
    certificate, private = pair(name, key)
    return signers.SimpleSigner(signing_cert=certificate, signing_key=private, cert_registry=SimpleCertificateStore())


def sign(source, who, timestamper=None, password=None, **metadata):
    writer = IncrementalPdfFileWriter(BytesIO(source))
    if password is not None:
        writer.encrypt(password)
    metadata = {"field_name": "Approval", "md_algorithm": "sha256", "reason": "Released", "location": "Berlin",
                "name": "Test Person", **metadata}
    return signers.PdfSigner(signers.PdfSignatureMetadata(**metadata), signer=who, timestamper=timestamper).sign_pdf(
        writer, bytes_reserved=RESERVED * 2).getvalue()


def openssl_signed(source, key, work, *options):
    """Append a revision by hand and let OpenSSL make the CMS data."""
    size = int(re.findall(rb"/Size (\d+)", source)[-1])
    previous = int(source[source.rindex(b"startxref") + 9:].split()[0])
    marker = b"0" * (RESERVED * 2)
    body, offsets = source, []
    objects = [
        (1, re.search(rb"1 0 obj\n(<<.*?>>)\nendobj", source, re.S)[1][:-2] +
            b"/AcroForm << /Fields [%d 0 R] /SigFlags 3 >> >>" % size),
        (size, b"<< /FT /Sig /T (Approval) /V %d 0 R >>" % (size + 1)),
        (size + 1, b"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /Reason (Released) "
                   b"/ByteRange [0 0000000 0000000 0000000] /Contents <" + marker + b"> >>"),
    ]
    for number, value in objects:
        offsets.append((number, len(body)))
        body += b"%d 0 obj\n%s\nendobj\n" % (number, value)
    start = len(body)
    rows = b"".join(b"%d 1\n%010d 00000 n \n" % entry for entry in offsets)
    body += (b"xref\n%strailer\n<< /Size %d /Root 1 0 R /Prev %d >>\nstartxref\n%d\n%%%%EOF\n"
             % (rows, size + 2, previous, start))
    first = body.index(marker) - 1
    second = first + len(marker) + 2
    body = body.replace(b"[0 0000000 0000000 0000000]", b"[0 %07d %07d %07d]" % (first, second, len(body) - second))
    (work / "content").write_bytes(body[:first] + body[second:])
    (work / "key.pem").write_bytes(private_bytes(key, serialization.Encoding.PEM))
    (work / "cert.pem").write_bytes(identity("Test OpenSSL", key).public_bytes(serialization.Encoding.PEM))
    cms = subprocess.run(["openssl", "cms", "-sign", "-binary", "-md", "sha256", "-outform", "DER", "-in", work / "content",
                          "-signer", work / "cert.pem", "-inkey", work / "key.pem", *options], check=True, capture_output=True).stdout
    return body[:first + 1] + cms.hex().encode().ljust(len(marker), b"0") + body[second - 1:]


def main():
    output = pathlib.Path(sys.argv[1])
    # pyHanko would rewrite the placeholder XMP packet, so leave it out.
    plain = (ROOT / "encrypted/plain.pdf").read_bytes().replace(b"/Metadata 8 0 R", b" " * 15)
    rsa_key = rsa.generate_private_key(65537, 2048)
    person = signer("Test Person", rsa_key)
    second = signer("Test Second", ec.generate_private_key(ec.SECP256R1()))
    stamper = DummyTimeStamper(*pair("Test Timestamps", rsa.generate_private_key(65537, 2048), ExtendedKeyUsageOID.TIME_STAMPING))
    pades = {"subfilter": fields.SigSeedSubFilter.PADES}
    approved = sign(plain, person)
    stamped = BytesIO()
    signers.PdfTimeStamper(stamper).timestamp_pdf(
        IncrementalPdfFileWriter(BytesIO(plain)), "sha256", output=stamped, bytes_reserved=RESERVED * 2)
    with tempfile.TemporaryDirectory() as directory:
        work = pathlib.Path(directory)
        (work / "plain.pdf").write_bytes(plain)
        encrypted = subprocess.run(["qpdf", "--object-streams=generate", work / "plain.pdf", "--encrypt", "", "owner", "256", "--",
                                    "-"], check=True, capture_output=True).stdout
        files = {
            "rsa": approved,
            "ecdsa-timestamp": sign(plain, second, stamper, **pades),
            "sha-512": sign(plain, person, **{**pades, "md_algorithm": "sha512"}),
            "certified": sign(plain, person, certify=True, docmdp_permissions=fields.MDPPerm.FILL_FORMS, **pades),
            "signed-twice": sign(approved, second, field_name="Second", **pades),
            "document-timestamp": stamped.getvalue(),
            "object-streams-encrypted": sign(encrypted, person, password="", **pades),
            "openssl": openssl_signed(plain, rsa_key, work),
            "openssl-no-attributes": openssl_signed(plain, rsa_key, work, "-noattr"),
            "openssl-key-id": openssl_signed(plain, rsa_key, work, "-keyid"),
            "openssl-no-certificate": openssl_signed(plain, rsa_key, work, "-nocerts"),
            "openssl-own-content": openssl_signed(plain, rsa_key, work, "-stream"),
            "openssl-sha-1": openssl_signed(plain, rsa_key, work, "-md", "sha1"),
            "openssl-pss": openssl_signed(plain, rsa_key, work, "-keyopt", "rsa_padding_mode:pss", "-keyopt", "rsa_pss_saltlen:32"),
            "openssl-pss-long-salt": openssl_signed(plain, rsa_key, work, "-keyopt", "rsa_padding_mode:pss", "-keyopt", "rsa_pss_saltlen:max"),
        }
    for name, content in files.items():
        (output / f"{name}.pdf").write_bytes(content)


main()
