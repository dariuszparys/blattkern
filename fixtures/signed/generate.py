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

from asn1crypto import cms as asn1_cms, keys, x509 as asn1_x509
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec, padding, rsa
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


def certify(name, key):
    """Certificates for different names have the same length, issuer and serial number."""
    start = datetime.datetime(2026, 1, 1)
    return (x509.CertificateBuilder().subject_name(x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, name)]))
            .issuer_name(x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "Test Issuer")])).public_key(key.public_key())
            .serial_number(7).not_valid_before(start).not_valid_after(start + datetime.timedelta(days=3650))
            .sign(key, hashes.SHA256())).public_bytes(serialization.Encoding.PEM)


def old_attribute(data, key):
    """Replace the reference to the signer's certificate by its first version, which uses SHA-1, and sign again."""
    content = asn1_cms.ContentInfo.load(data)
    signer_info = content["content"]["signer_infos"][0]
    certificate = content["content"]["certificates"][0].chosen.dump()
    digest = hashes.Hash(hashes.SHA1())
    digest.update(certificate)
    kept = [a for a in signer_info["signed_attrs"] if a["type"].native != "signing_certificate_v2"]
    # SEQUENCE { SEQUENCE { SEQUENCE { OCTET STRING hash } } }
    value = bytes.fromhex("301a30183016") + b"\x04\x14" + digest.finalize()
    old = (bytes.fromhex("060b2a864886f70d010910020c") + b"\x31" + bytes([len(value)]) + value)
    attributes = asn1_cms.CMSAttributes([*kept, asn1_cms.CMSAttribute.load(b"\x30" + bytes([len(old)]) + old)])
    signer_info["signed_attrs"] = attributes
    signer_info["signature"] = key.sign(attributes.untag().dump(), padding.PKCS1v15(), hashes.SHA256())
    return content.dump(force=True)


def sha_1_reference(data, key):
    """Name the signer's certificate with SHA-1 in the second version of the reference, and sign again."""
    content = asn1_cms.ContentInfo.load(data)
    signer_info = content["content"]["signer_infos"][0]
    digest = hashes.Hash(hashes.SHA1())
    digest.update(content["content"]["certificates"][0].chosen.dump())
    # SEQUENCE { SEQUENCE { SEQUENCE { SEQUENCE { SHA-1 } OCTET STRING hash } } }
    value = bytes.fromhex("3025302330213009" "06052b0e03021a0500" "0414") + digest.finalize()
    named = bytes.fromhex("060b2a864886f70d010910022f") + b"\x31" + bytes([len(value)]) + value
    kept = [a for a in signer_info["signed_attrs"] if a["type"].native != "signing_certificate_v2"]
    attributes = asn1_cms.CMSAttributes([*kept, asn1_cms.CMSAttribute.load(b"\x30" + bytes([len(named)]) + named)])
    signer_info["signed_attrs"] = attributes
    signer_info["signature"] = key.sign(attributes.untag().dump(), padding.PKCS1v15(), hashes.SHA256())
    return content.dump(force=True)


def rewrite(data, old, new):
    """Replace one ASN.1 element and correct the lengths around it."""
    if data == old:
        return new
    if old not in data or not data[0] & 0x20:
        return data
    count = data[1] & 0x7F if data[1] & 0x80 else 0
    content, at = b"", 2 + count
    while at < len(data):
        extra = data[at + 1] & 0x7F if data[at + 1] & 0x80 else 0
        length = int.from_bytes(data[at + 2:at + 2 + extra], "big") if extra else data[at + 1]
        end = at + 2 + extra + length
        content += rewrite(data[at:end], old, new)
        at = end
    size = len(content)
    if size < 0x80:
        return data[:1] + bytes([size]) + content
    digits = size.to_bytes((size.bit_length() + 7) // 8, "big")
    return data[:1] + bytes([0x80 | len(digits)]) + digits + content


def signer_certificate(data):
    return asn1_cms.ContentInfo.load(data)["content"]["certificates"][0].chosen.dump()


def put_first(data, other):
    """Put another certificate in front of the signer's."""
    certificate = signer_certificate(data)
    return rewrite(data, certificate, other + certificate)


def restrict_key(data):
    """Say in the certificate that its RSA key is only for RSA-PSS."""
    certificate = signer_certificate(data)
    key = asn1_x509.Certificate.load(certificate).public_key.dump()
    restricted = rewrite(key, bytes.fromhex("300d06092a864886f70d0101010500"), bytes.fromhex("300b06092a864886f70d01010a"))
    assert restricted != key
    return rewrite(data, certificate, rewrite(certificate, key, restricted))


def long_length(data):
    """Encode the length of a signed attribute's value with one byte more than DER allows."""
    value = bytes.fromhex("310b06092a864886f70d010701")
    assert data.count(value) == 1
    return rewrite(data, value, value[:1] + b"\x81" + value[1:])


def openssl_signed(source, key, work, *options, certificate=None, change=None, entries=b"/Reason (Released)", after=b"",
                   covers_rest=True, line=0, extra=(), direct=False):
    """Append a revision by hand and let OpenSSL make the CMS data."""
    size = int(re.findall(rb"/Size (\d+)", source)[-1])
    previous = int(source[source.rindex(b"startxref") + 9:].split()[0])
    marker = b"0" * (RESERVED * 2)
    if line:
        marker = b"\n".join(marker[i:i + line] for i in range(0, len(marker), line))
    body, offsets = source, {}
    objects = [
        (1, re.search(rb"1 0 obj\n(<<.*?>>)\nendobj", source, re.S)[1][:-2] +
            b"/AcroForm << /Fields [%d 0 R] /SigFlags 3 >> >>" % size),
        (size, b"<< /FT /Sig /T (Approval) /V %d 0 R >>" % (size + 1)),
        (size + 1, b"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached " + entries + b" "
                   b"/ByteRange [0 0000000 0000000 0000000] /Contents <" + marker + b">" + after + b" >>"),
        *extra,
    ]
    if direct:
        catalog = objects[0][1].replace(b"<< /Fields [%d 0 R] /SigFlags 3 >>" % size, b"%d 0 R" % size)
        field = objects[1][1].replace(b"%d 0 R" % (size + 1), objects[2][1])
        objects = [(1, catalog), (size, b"<< /Fields [%s] /SigFlags 3 >>" % field)]
    for number, value in objects:
        offsets[number] = len(body)
        body += b"%d 0 obj\n%s\nendobj\n" % (number, value)
    start = len(body)
    rows = b"".join(b"%d 1\n%010d 00000 n \n" % entry for entry in sorted(offsets.items()))
    companion = b"".join(b" /XRefStm %d" % offsets[number] for number, value in extra if b"/XRef " in value)
    body += (b"xref\n%strailer\n<< /Size %d /Root 1 0 R /Prev %d%s >>\nstartxref\n%d\n%%%%EOF\n"
             % (rows, max(offsets) + 1, previous, companion, start))
    first = body.index(marker) - 1
    second = first + len(marker) + 2
    end = len(body) if covers_rest else second
    body = body.replace(b"[0 0000000 0000000 0000000]", b"[0 %07d %07d %07d]" % (first, second, end - second))
    (work / "content").write_bytes(body[:first] + body[second:end])
    (work / "key.pem").write_bytes(key if isinstance(key, bytes) else private_bytes(key, serialization.Encoding.PEM))
    (work / "cert.pem").write_bytes(certificate or identity("Test OpenSSL", key).public_bytes(serialization.Encoding.PEM))
    cms = subprocess.run(["openssl", "cms", "-sign", "-binary", "-md", "sha256", "-outform", "DER", "-in", work / "content",
                          "-signer", work / "cert.pem", "-inkey", work / "key.pem", *options], check=True, capture_output=True).stdout
    if change:
        cms = change(cms)
    digits = cms.hex().encode().ljust(RESERVED * 2, b"0")
    if line:
        digits = b"\n".join(digits[i:i + line] for i in range(0, len(digits), line))
    return body[:first + 1] + digits + body[second - 1:]


def main():
    output = pathlib.Path(sys.argv[1])
    output.mkdir(parents=True, exist_ok=True)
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
        original, impostor = (certify(name, rsa_key) for name in ("Test Original", "Test Impostor"))

        older = certify("Test Original", rsa.generate_private_key(65537, 2048))

        def swap(data):
            der = [x509.load_pem_x509_certificate(pem).public_bytes(serialization.Encoding.DER) for pem in (original, impostor)]
            assert data.count(der[0]) == 1 and len(der[0]) == len(der[1])
            return data.replace(*der)

        # Only OpenSSL makes a certificate whose key is restricted to RSA-PSS.
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa-pss", "-pkeyopt", "rsa_keygen_bits:2048", "-nodes", "-sha256",
                        "-sigopt", "rsa_pss_saltlen:32", "-subj", "/CN=Test OpenSSL", "-days", "3650", "-set_serial", "7",
                        "-keyout", work / "pss-key.pem", "-out", work / "pss-cert.pem"], check=True, capture_output=True)
        compressed = b"13 0 14 11 (Released) << /Type /SigRef /TransformMethod /DocMDP /TransformParams << /P 2 >> >>"
        files = {
            "openssl-extra-certificate": openssl_signed(plain, rsa_key, work, "-keyid", change=lambda data: put_first(data, b"\x30\x00")),
            # Objects 12 and later follow the field and the signature. The signature value is broken into lines.
            "openssl-indirect-values": openssl_signed(
                plain, rsa_key, work, line=64, entries=b"/Reason 12 0 R /Reference [13 0 R]",
                extra=[(12, b"(Draft)"), (12, b"(Released)"), (13, b"<< /Type /SigRef /TransformMethod /DocMDP /TransformParams << /P 1 >> >>")]),
            "openssl-compressed-values": openssl_signed(
                plain, rsa_key, work, entries=b"/Reason 13 0 R /Reference [14 0 R]",
                extra=[(12, b"<< /Type /ObjStm /N 2 /First 11 /Length %d >>\nstream\n%s\nendstream" % (len(compressed), compressed)),
                       (15, b"<< /Type /XRef /Size 16 /Index [13 2] /W [1 1 1] /Length 6 >>\nstream\n\x02\x0c\x00\x02\x0c\x01\nendstream")]),
            "openssl-restricted-key": openssl_signed(plain, rsa_key, work, change=restrict_key),
            "openssl-long-length": openssl_signed(plain, rsa_key, work, change=long_length),
            # Both certificates have the same key, issuer and serial number. The signature names the second one.
            "openssl-cades-two-certificates": openssl_signed(plain, rsa_key, work, "-cades", certificate=original, change=lambda data: put_first(
                data, x509.load_pem_x509_certificate(impostor).public_bytes(serialization.Encoding.DER))),
            # The first certificate has the same issuer and serial number for an older key.
            "openssl-renewed-key": openssl_signed(plain, rsa_key, work, certificate=original, change=lambda data: put_first(
                data, x509.load_pem_x509_certificate(older).public_bytes(serialization.Encoding.DER))),
            "openssl-cades-sha-1-reference": openssl_signed(plain, rsa_key, work, "-cades", certificate=original,
                                                            change=lambda data: sha_1_reference(data, rsa_key)),
            # The form is object 10. It contains the field, which contains the signature. Object 99 does not exist.
            "openssl-direct": openssl_signed(plain, rsa_key, work, entries=b"/Reason (Released) /Reference 99 0 R", direct=True),
            "openssl-many-certificates": openssl_signed(plain, rsa_key, work, change=lambda data: put_first(data, b"\x30\x00" * 256)),
            "openssl-short-range": openssl_signed(plain, rsa_key, work, entries=b"", after=b" /Reason (Released)", covers_rest=False),
            "openssl-pss-key": openssl_signed(plain, (work / "pss-key.pem").read_bytes(), work, "-keyopt", "rsa_pss_saltlen:32",
                                              certificate=(work / "pss-cert.pem").read_bytes()),
            "openssl-cades": openssl_signed(plain, rsa_key, work, "-cades", certificate=original),
            "openssl-cades-swapped": openssl_signed(plain, rsa_key, work, "-cades", certificate=original, change=swap),
            "openssl-old-cades": openssl_signed(plain, rsa_key, work, "-cades", certificate=original,
                                                change=lambda data: old_attribute(data, rsa_key)),
            "openssl-old-cades-swapped": openssl_signed(plain, rsa_key, work, "-cades", certificate=original,
                                                        change=lambda data: swap(old_attribute(data, rsa_key))),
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
