"""Sign a small PDF with pyHanko and certificates from invented authorities. Each run creates new keys, so the bytes change.

Usage: python3 fixtures/trust/generate.py OUTPUT-DIRECTORY
Needs pyhanko 0.38.2 and cryptography.
"""
import datetime
import pathlib
import sys
from io import BytesIO

from asn1crypto import keys, x509 as asn1_x509
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec, rsa
from cryptography.x509.oid import AuthorityInformationAccessOID, ExtendedKeyUsageOID, NameOID
from pyhanko.pdf_utils.incremental_writer import IncrementalPdfFileWriter
from pyhanko.sign import fields, signers
from pyhanko.sign.timestamps import DummyTimeStamper
from pyhanko_certvalidator.registry import SimpleCertificateStore

ROOT = pathlib.Path(__file__).resolve().parents[1]
START, END = datetime.datetime(2020, 1, 1), datetime.datetime(2056, 1, 1)
# The reader checks answer at this address.
SERVER = "http://127.0.0.1:18139/"


class Party:
    def __init__(self, name, issuer=None, start=START, end=END, authority=False, usage=None, signing_key=None):
        # pyHanko's timestamper needs RSA.
        self.key = (rsa.generate_private_key(65537, 2048) if usage == ExtendedKeyUsageOID.TIME_STAMPING
                    else ec.generate_private_key(ec.SECP256R1()))
        self.name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, name)])
        by = issuer or self
        builder = (x509.CertificateBuilder().subject_name(self.name).issuer_name(by.name).public_key(self.key.public_key())
                   .serial_number(x509.random_serial_number()).not_valid_before(start).not_valid_after(end)
                   .add_extension(x509.BasicConstraints(authority, None), True)
                   .add_extension(x509.SubjectKeyIdentifier.from_public_key(self.key.public_key()), False)
                   .add_extension(x509.AuthorityKeyIdentifier.from_issuer_public_key(by.key.public_key()), False)
                   .add_extension(x509.KeyUsage(not authority, not authority, False, False, False, authority, authority, False, False), True))
        if usage:
            builder = builder.add_extension(x509.ExtendedKeyUsage([usage]), True)
        if issuer:
            file = SERVER + issuer.file_name()
            builder = builder.add_extension(x509.CRLDistributionPoints([x509.DistributionPoint(
                [x509.UniformResourceIdentifier(file + ".crl")], None, None, None)]), False)
            builder = builder.add_extension(x509.AuthorityInformationAccess([x509.AccessDescription(
                AuthorityInformationAccessOID.CA_ISSUERS, x509.UniformResourceIdentifier(file + ".cer"))]), False)
        self.certificate = builder.sign(signing_key or by.key, hashes.SHA256())

    def file_name(self):
        return self.name.rfc4514_string()[3:].lower().replace(" ", "-")

    def der(self):
        return self.certificate.public_bytes(serialization.Encoding.DER)

    def pair(self):
        private = self.key.private_bytes(serialization.Encoding.DER, serialization.PrivateFormat.PKCS8, serialization.NoEncryption())
        return asn1_x509.Certificate.load(self.der()), keys.PrivateKeyInfo.load(private)

    def revoke(self, *parties):
        builder = x509.CertificateRevocationListBuilder().issuer_name(self.name).last_update(START).next_update(END)
        for party in parties:
            builder = builder.add_revoked_certificate(x509.RevokedCertificateBuilder().serial_number(
                party.certificate.serial_number).revocation_date(datetime.datetime(2026, 6, 1)).build())
        builder = (builder.add_extension(x509.CRLNumber(1), False)
                   .add_extension(x509.AuthorityKeyIdentifier.from_issuer_public_key(self.key.public_key()), False))
        return builder.sign(self.key, hashes.SHA256()).public_bytes(serialization.Encoding.DER)


def store(*parties):
    result = SimpleCertificateStore()
    for party in parties:
        result.register(party.pair()[0])
    return result


def main():
    output = pathlib.Path(sys.argv[1])
    output.mkdir(parents=True, exist_ok=True)
    # pyHanko would rewrite the placeholder XMP packet, so leave it out.
    plain = (ROOT / "encrypted/plain.pdf").read_bytes().replace(b"/Metadata 8 0 R", b" " * 15)
    root = Party("Test Root", authority=True)
    issuer = Party("Test Issuer", root, authority=True)
    other = Party("Other Root", authority=True)
    person = Party("Test Person", issuer)
    revoked = Party("Test Revoked", issuer)
    expired = Party("Test Expired", issuer, datetime.datetime(2026, 1, 1), datetime.datetime(2026, 2, 1))
    server = Party("Test Server", issuer, usage=ExtendedKeyUsageOID.SERVER_AUTH)
    # The certificate names the issuer, but another key signed it.
    forged = Party("Test Forger", issuer, signing_key=ec.generate_private_key(ec.SECP256R1()))
    # A person's certificate is not allowed to issue another one.
    below = Party("Test Below", person)
    service = Party("Test Timestamps", root, usage=ExtendedKeyUsageOID.TIME_STAMPING)
    stranger = Party("Other Timestamps", other, usage=ExtendedKeyUsageOID.TIME_STAMPING)
    moment = datetime.datetime(2026, 1, 15, 12, tzinfo=datetime.timezone.utc)

    def sign(party, *others, service=None):
        certificate, key = party.pair()
        signer = signers.SimpleSigner(signing_cert=certificate, signing_key=key, cert_registry=store(*others))
        stamper = service and DummyTimeStamper(*service.pair(), certs_to_embed=store(service), fixed_dt=moment)
        return signers.PdfSigner(signers.PdfSignatureMetadata(field_name="Approval", md_algorithm="sha256",
                                                              subfilter=fields.SigSeedSubFilter.PADES),
                                 signer=signer, timestamper=stamper).sign_pdf(
            IncrementalPdfFileWriter(BytesIO(plain)), bytes_reserved=10000).getvalue()

    document_timestamp = BytesIO()
    signers.PdfTimeStamper(DummyTimeStamper(*service.pair(), certs_to_embed=store(service), fixed_dt=moment)).timestamp_pdf(
        IncrementalPdfFileWriter(BytesIO(plain)), "sha256", output=document_timestamp, bytes_reserved=10000)
    files = {
        "chain.pdf": sign(person, issuer),
        "missing-issuer.pdf": sign(person),
        "with-root.pdf": sign(person, issuer, root),
        "revoked.pdf": sign(revoked, issuer),
        "expired.pdf": sign(expired, issuer),
        "expired-timestamp.pdf": sign(expired, issuer, service=service),
        "expired-other-timestamp.pdf": sign(expired, issuer, service=stranger),
        "server.pdf": sign(server, issuer),
        "forged.pdf": sign(forged, issuer),
        "below-person.pdf": sign(below, person, issuer),
        "document-timestamp.pdf": document_timestamp.getvalue(),
        "test-root.cer": root.der(), "test-issuer.cer": issuer.der(), "other-root.cer": other.der(), "test-person.cer": person.der(),
        "test-root.crl": root.revoke(), "test-issuer.crl": issuer.revoke(revoked),
    }
    for name, content in files.items():
        (output / name).write_bytes(content)


main()
