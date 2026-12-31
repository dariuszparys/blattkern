"""Write invented trusted lists, certificates and signed PDFs. Each run creates new keys, so the bytes change.

Usage: python3 fixtures/trusted-lists/generate.py OUTPUT-DIRECTORY
Needs pyhanko 0.38.2, cryptography and lxml.
"""
import base64
import datetime
import hashlib
import pathlib
import sys
from io import BytesIO

from asn1crypto import core, keys, x509 as asn1_x509
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec, padding, rsa
from cryptography.x509.oid import ExtendedKeyUsageOID, NameOID
from lxml import etree
from pyhanko.pdf_utils.incremental_writer import IncrementalPdfFileWriter
from pyhanko.sign import fields, signers
from pyhanko.sign.timestamps import DummyTimeStamper
from pyhanko_certvalidator.registry import SimpleCertificateStore

ROOT = pathlib.Path(__file__).resolve().parents[1]
UTC = datetime.timezone.utc
START, END = datetime.datetime(2012, 1, 1), datetime.datetime(2056, 1, 1)
ISSUED = datetime.datetime(2025, 1, 1)
SIGNED = datetime.datetime(2026, 1, 15, 12, tzinfo=UTC)

TSL = "http://uri.etsi.org/02231/v2#"
MORE = "http://uri.etsi.org/02231/v2/additionaltypes#"
RULES = "http://uri.etsi.org/TrstSvc/SvcInfoExt/eSigDir-1999-93-EC-TrustedList/#"
XADES = "http://uri.etsi.org/01903/v1.3.2#"
IDENTIFIER = "http://uri.etsi.org/01903/v1.3.2#"
DSIG = "http://www.w3.org/2000/09/xmldsig#"
EXCLUSIVE = "http://www.w3.org/2001/10/xml-exc-c14n#"
INCLUSIVE = "http://www.w3.org/TR/2001/REC-xml-c14n-20010315"
LIST = "http://uri.etsi.org/TrstSvc/TrustedList/"
STATUS = LIST + "Svcstatus/"
INFO = LIST + "SvcInfoExt/"
# Reserved for invented policies.
POLICY = "2.25.4000."


class Party:
    def __init__(self, name, issuer=None, country="XA", start=START, end=END, authority=False, extensions=(), key=None, organization="Invented Trust Company",
                 key_usage=None, issuer_key_id=True, critical=False):
        self.key = key or ec.generate_private_key(ec.SECP256R1())
        self.name = x509.Name([x509.NameAttribute(NameOID.COUNTRY_NAME, country), x509.NameAttribute(NameOID.ORGANIZATION_NAME, organization),
                               x509.NameAttribute(NameOID.COMMON_NAME, name)])
        by = issuer or self
        usage = key_usage or (not authority, not authority, False, False, False, authority, authority, False, False)
        builder = (x509.CertificateBuilder().subject_name(self.name).issuer_name(by.name).public_key(self.key.public_key())
                   .serial_number(x509.random_serial_number()).not_valid_before(start).not_valid_after(end)
                   .add_extension(x509.BasicConstraints(authority, None), True)
                   .add_extension(x509.SubjectKeyIdentifier.from_public_key(self.key.public_key()), False))
        if key_usage is not False:
            builder = builder.add_extension(x509.KeyUsage(*usage), True)
        if issuer_key_id:
            builder = builder.add_extension(x509.AuthorityKeyIdentifier.from_issuer_public_key(by.key.public_key()), False)
        for extension in extensions:
            builder = builder.add_extension(extension, critical or isinstance(extension, x509.ExtendedKeyUsage))
        self.certificate = builder.sign(by.key, hashes.SHA256())

    def der(self):
        return self.certificate.public_bytes(serialization.Encoding.DER)

    def pair(self):
        private = self.key.private_bytes(serialization.Encoding.DER, serialization.PrivateFormat.PKCS8, serialization.NoEncryption())
        return asn1_x509.Certificate.load(self.der()), keys.PrivateKeyInfo.load(private)


class DamagedCountry(Party):
    """Has bytes in place of the country in its name."""
    def der(self):
        return super().der().replace(b"\x13\x02XQ", b"\x13\x02\xff\xff")


class DamagedDate(Party):
    """Is valid from a day in month 99."""
    def der(self):
        return super().der().replace(b"\x17\x0d120101000000Z", b"\x17\x0d129901000000Z")


class Unreadable:
    """Has bytes in place of a certificate."""
    def der(self):
        return b"not a certificate"


class Statement(core.Sequence):
    _fields = [("id", core.ObjectIdentifier), ("info", core.SequenceOf, {"spec": core.SequenceOf, "optional": True})]


class Identifiers(core.SequenceOf):
    _child_spec = core.ObjectIdentifier


class TypedStatement(core.Sequence):
    _fields = [("id", core.ObjectIdentifier), ("info", Identifiers)]


class Countries(core.SequenceOf):
    _child_spec = core.PrintableString


class LawStatement(core.Sequence):
    _fields = [("id", core.ObjectIdentifier), ("info", Countries)]


class Statements(core.SequenceOf):
    _child_spec = core.Any


def statements(qualified=True, types=(), device=False):
    """The statements of ETSI EN 319 412-5. Types: 1 signature, 2 seal, 3 website."""
    result = []
    if qualified:
        result.append(core.Any(Statement({"id": "0.4.0.1862.1.1"})))
    if device:
        result.append(core.Any(Statement({"id": "0.4.0.1862.1.4"})))
    if types:
        result.append(core.Any(TypedStatement({"id": "0.4.0.1862.1.6", "info": [f"0.4.0.1862.1.6.{kind}" for kind in types]})))
    return [x509.UnrecognizedExtension(x509.ObjectIdentifier("1.3.6.1.5.5.7.1.3"), Statements(result).dump())] if result else []


def under_law_of(country):
    """A statement that the certificate is qualified under the law of a country."""
    result = Statements([core.Any(Statement({"id": "0.4.0.1862.1.1"})), core.Any(TypedStatement({"id": "0.4.0.1862.1.6", "info": ["0.4.0.1862.1.6.1"]})),
                         core.Any(LawStatement({"id": "0.4.0.1862.1.7", "info": [country]}))])
    return [x509.UnrecognizedExtension(x509.ObjectIdentifier("1.3.6.1.5.5.7.1.3"), result.dump())]


def policies(*identifiers):
    return [x509.CertificatePolicies([x509.PolicyInformation(x509.ObjectIdentifier(name), None) for name in identifiers])] if identifiers else []


def element(parent, name, /, text=None, space=TSL, **attributes):
    child = etree.SubElement(parent, f"{{{space}}}{name}", {key.replace("xml_lang", "{http://www.w3.org/XML/1998/namespace}lang"): value
                                                            for key, value in attributes.items()})
    child.text = text
    return child


def named(parent, name, *values):
    group = element(parent, name)
    for language, value in values:
        element(group, "Name", value, xml_lang=language)


def moment(value):
    return value.strftime("%Y-%m-%dT%H:%M:%SZ")


def identity(parent, name, parties):
    group = element(parent, name)
    if name == "ServiceDigitalIdentities":
        for party in parties:
            identity(group, "ServiceDigitalIdentity", [party])
        return
    for party in parties:
        element(element(group, "DigitalId"), "X509Certificate", "?" if party is None else base64.b64encode(party.der()).decode())


def build_list(territory, sequence, issued=datetime.datetime(2026, 11, 1), due=datetime.datetime(2027, 5, 1), version="6", pointers=None, information=()):
    kind = "EUlistofthelists" if pointers is not None else "EUgeneric"
    root = etree.Element(f"{{{TSL}}}TrustServiceStatusList", {"TSLTag": "http://uri.etsi.org/19612/TSLTag", "Id": f"list-{territory}"},
                         nsmap={None: TSL, "ds": DSIG, "q": RULES, "m": MORE, "x": XADES})
    # A comment, markup characters and unusual white space, for the canonical form.
    root.append(etree.Comment(" Invented for tests "))
    head = element(root, "SchemeInformation")
    element(head, "TSLVersionIdentifier", version)
    element(head, "TSLSequenceNumber", str(sequence))
    element(head, "TSLType", LIST + "TSLType/" + kind)
    named(head, "SchemeOperatorName", ("en", 'Invented "Agency" <Tests> & Söhne\r\n\t😀'), ("de", "Erfundene Behörde"))
    address = element(head, "SchemeOperatorAddress")
    postal = element(element(address, "PostalAddresses"), "PostalAddress", xml_lang="en")
    for name, value in (("StreetAddress", "Test Street 1"), ("Locality", "Test City"), ("CountryName", territory)):
        element(postal, name, value)
    element(element(address, "ElectronicAddress"), "URI", "mailto:test@example.invalid", xml_lang="en")
    named(head, "SchemeName", ("en", f"{territory}:Invented trusted list"))
    links = element(head, "SchemeInformationURI")
    for link in information or ["https://example.invalid/information"]:
        element(links, "URI", link, xml_lang="en")
    element(head, "StatusDeterminationApproach", LIST + "StatusDetn/EUappropriate" if pointers is None else LIST + "StatusDetn/EUlistofthelists")
    rules = element(head, "SchemeTypeCommunityRules")
    element(rules, "URI", LIST + "schemerules/EUcommon", xml_lang="en")
    element(head, "SchemeTerritory", territory)
    element(element(head, "PolicyOrLegalNotice"), "TSLLegalNotice", "Invented", xml_lang="en")
    element(head, "HistoricalInformationPeriod", "65535")
    if pointers is not None:
        group = element(head, "PointersToOtherTSL")
        for place, location, signers_, mime in pointers:
            pointer = element(group, "OtherTSLPointer")
            identity(pointer, "ServiceDigitalIdentities", signers_)
            element(pointer, "TSLLocation", location)
            extra = element(pointer, "AdditionalInformation")
            element(element(extra, "OtherInformation"), "TSLType", LIST + "TSLType/" + ("EUlistofthelists" if place == "EU" else "EUgeneric"))
            named(element(extra, "OtherInformation"), "SchemeOperatorName", ("en", "Invented Agency"))
            element(element(extra, "OtherInformation"), "SchemeTerritory", place)
            element(element(extra, "OtherInformation"), "MimeType", mime, space=MORE)
    element(head, "ListIssueDateTime", moment(issued))
    update = element(head, "NextUpdate")
    if due:
        element(update, "dateTime", moment(due))
    return root


def criteria(parent, content):
    """Write ("all", ...), ("policy", oid, ...), ("usage", {bit: value}), ("purpose", oid), ("subject", oid) or a damaged condition."""
    kind, *values = content
    if kind in ("all", "atLeastOne", "none"):
        group = element(parent, "CriteriaList", space=RULES, **{"assert": kind})
        for value in values:
            criteria(group, value)
    elif kind == "policy":
        group = element(parent, "PolicySet", space=RULES)
        for value in values:
            element(element(group, "PolicyIdentifier", space=RULES), "Identifier", value, space=IDENTIFIER, Qualifier="OIDAsURN")
    elif kind == "usage":
        group = element(parent, "KeyUsage", space=RULES)
        for bit, value in values[0].items():
            element(group, "KeyUsageBit", str(value).lower(), space=RULES, name=bit)
    elif kind == "purpose":
        group = element(element(parent, "otherCriteriaList", space=RULES), "ExtendedKeyUsage", space=MORE)
        element(element(group, "KeyPurposeId", space=MORE), "Identifier", values[0], space=IDENTIFIER)
    elif kind == "subject":
        group = element(element(parent, "otherCriteriaList", space=RULES), "CertSubjectDNAttribute", space=MORE)
        element(element(group, "AttributeOID", space=MORE), "Identifier", values[0], space=IDENTIFIER)
    elif kind == "empty policies":
        element(parent, "PolicySet", space=RULES)
    elif kind == "foreign policies":
        element(element(element(parent, "PolicySet", space=RULES), "PolicyIdentifier", space=MORE), "Identifier", POLICY + "1", space=IDENTIFIER)
    elif kind == "empty purposes":
        element(element(parent, "otherCriteriaList", space=RULES), "ExtendedKeyUsage", space=MORE)
    elif kind == "no other criteria":
        element(parent, "otherCriteriaList", space=RULES)
    elif kind == "empty usages":
        element(parent, "KeyUsage", space=RULES)
    else:
        element(element(parent, "otherCriteriaList", space=RULES), kind, "?", space="https://example.invalid/unknown")


def state(parent, kind, name, party, status, since, purposes, rules):
    if status.startswith("PKC:"):
        kind, status = "CA/PKC", status[4:]
    element(parent, "ServiceTypeIdentifier", "http://uri.etsi.org/TrstSvc/Svctype/" + kind)
    named(parent, "ServiceName", ("de", name + " (deutsch)"), ("en", name))
    identity(parent, "ServiceDigitalIdentity", [party])
    element(parent, "ServiceStatus", STATUS + status)
    element(parent, "StatusStartingTime", moment(since))
    if not purposes and not rules:
        return
    extensions = element(parent, "ServiceInformationExtensions")
    if rules:
        group = element(element(extensions, "Extension", Critical="true"), "Qualifications", space=RULES)
        for qualifiers, condition in rules:
            rule = element(group, "QualificationElement", space=RULES)
            listed = element(rule, "Qualifiers", space=RULES)
            for qualifier in qualifiers:
                element(listed, "Qualifier", space=RULES, uri=INFO + qualifier)
            criteria(rule, condition)
    for purpose in purposes:
        if purpose == "unknown":
            element(element(extensions, "Extension", Critical="true"), "Limit", "?", space="https://example.invalid/unknown")
            continue
        information = element(element(extensions, "Extension", Critical="true"), "AdditionalServiceInformation")
        element(information, "URI", INFO + purpose, xml_lang="en")


ALL = ("ForeSignatures", "ForeSeals", "ForWebSiteAuthentication")
NEW, OLD = datetime.datetime(2016, 6, 30, 22), datetime.datetime(2013, 1, 1)


def services(root, *entries):
    """Entries: (type, name, certificate, [(status, since, purposes, rules), ...]) with the newest state first."""
    providers = element(root, "TrustServiceProviderList")
    provider = element(providers, "TrustServiceProvider")
    company = element(provider, "TSPInformation")
    named(company, "TSPName", ("de", "Erfundene Firma"), ("en", "Invented Trust Company"))
    named(company, "TSPTradeName", ("en", "VATXA-1"))
    address = element(company, "TSPAddress")
    postal = element(element(address, "PostalAddresses"), "PostalAddress", xml_lang="en")
    for name, value in (("StreetAddress", "Test Street 2"), ("Locality", "Test City"), ("CountryName", "XA")):
        element(postal, name, value)
    element(element(address, "ElectronicAddress"), "URI", "mailto:test@example.invalid", xml_lang="en")
    element(element(company, "TSPInformationURI"), "URI", "https://example.invalid/company", xml_lang="en")
    group = element(provider, "TSPServices")
    for kind, name, party, (current, *earlier) in entries:
        service = element(group, "TSPService")
        state(element(service, "ServiceInformation"), kind, name, party, *current)
        if earlier:
            history = element(service, "ServiceHistory")
            for old in earlier:
                state(element(history, "ServiceHistoryInstance"), kind, name, party, *old)


def canonical(node, exclusive=True):
    return etree.tostring(node, method="c14n", exclusive=exclusive, with_comments=False)


def sign_list(root, party, exclusive=True, others=()):
    """Sign with an enveloped XAdES signature, using the canonical form of libxml2."""
    method = EXCLUSIVE if exclusive else INCLUSIVE
    digest = base64.b64encode(hashlib.sha256(etree.tostring(root.getroottree(), method="c14n", exclusive=exclusive, with_comments=False)).digest()).decode()
    signature = etree.SubElement(root, f"{{{DSIG}}}Signature", {"Id": "signature"})
    info = element(signature, "SignedInfo", space=DSIG)
    element(info, "CanonicalizationMethod", space=DSIG, Algorithm=method)
    is_rsa = isinstance(party.key, rsa.RSAPrivateKey)
    element(info, "SignatureMethod", space=DSIG, Algorithm="http://www.w3.org/2001/04/xmldsig-more#" + ("rsa-sha256" if is_rsa else "ecdsa-sha256"))
    value = element(signature, "SignatureValue", space=DSIG)
    data = element(element(signature, "KeyInfo", space=DSIG), "X509Data", space=DSIG)
    for named_party in (*others, party):
        element(data, "X509Certificate", base64.b64encode(named_party.der()).decode(), space=DSIG)
    qualifying = element(element(signature, "Object", space=DSIG), "QualifyingProperties", space=XADES, Target="#signature")
    properties = element(qualifying, "SignedProperties", space=XADES, Id="properties")
    own = element(properties, "SignedSignatureProperties", space=XADES)
    element(own, "SigningTime", "2026-11-01T00:00:00Z", space=XADES)
    certificate = element(element(element(own, "SigningCertificateV2", space=XADES), "Cert", space=XADES), "CertDigest", space=XADES)
    element(certificate, "DigestMethod", space=DSIG, Algorithm="http://www.w3.org/2001/04/xmlenc#sha256")
    element(certificate, "DigestValue", base64.b64encode(hashlib.sha256(party.der()).digest()).decode(), space=DSIG)
    data = element(element(properties, "SignedDataObjectProperties", space=XADES), "DataObjectFormat", space=XADES, ObjectReference="#document")
    element(data, "MimeType", "text/xml", space=XADES)
    for uri, kind, transforms, content in (
            ("", None, [DSIG + "enveloped-signature", method], digest),
            ("#properties", "http://uri.etsi.org/01903#SignedProperties", [method],
             base64.b64encode(hashlib.sha256(canonical(properties, exclusive)).digest()).decode())):
        reference = element(info, "Reference", space=DSIG, URI=uri, **({"Type": kind} if kind else {"Id": "document"}))
        steps = element(reference, "Transforms", space=DSIG)
        for transform in transforms:
            element(steps, "Transform", space=DSIG, Algorithm=transform)
        element(reference, "DigestMethod", space=DSIG, Algorithm="http://www.w3.org/2001/04/xmlenc#sha256")
        element(reference, "DigestValue", content, space=DSIG)
    data = canonical(info, exclusive)
    if is_rsa:
        encoded = party.key.sign(data, padding.PKCS1v15(), hashes.SHA256())
    else:
        numbers = core.SequenceOf.load(party.key.sign(data, ec.ECDSA(hashes.SHA256())), spec=core.Integer)
        encoded = b"".join(number.native.to_bytes(32, "big") for number in numbers)
    value.text = base64.b64encode(encoded).decode()
    return etree.tostring(root, encoding="UTF-8", xml_declaration=True, standalone=False)


def main():
    output = pathlib.Path(sys.argv[1])
    output.mkdir(parents=True, exist_ok=True)
    files, cases = {}, []

    def case(name, issuer, extensions=(), start=ISSUED, **options):
        party = Party(name, issuer, country=options.pop("country", "XA"), start=start, extensions=extensions, **options)
        cases.append((name, party))
        return party

    # One policy stands for one set of qualifiers.
    sets = [[], ["NotQualified"], ["QCStatement"], ["QCForESig"], ["QCForESeal"], ["QCForWSA"], ["QCStatement", "QCForESig"], ["QCStatement", "QCForESeal"],
            ["QCStatement", "QCForWSA"], ["NotQualified", "QCStatement"], ["NotQualified", "QCForESig"], ["QCForESig", "QCForESeal"], ["QCForLegalPerson"],
            ["QCWithQSCD"], ["QCNoQSCD"], ["QCQSCDStatusAsInCert"], ["QCQSCDManagedOnBehalf"], ["QCWithSSCD"], ["QCNoSSCD"], ["QCWithQSCD", "QCNoQSCD"],
            ["QCWithSSCD", "QCWithQSCD"], ["QCNoSSCD", "QCNoQSCD"], ["QCQSCDStatusAsInCert", "QCWithQSCD"], ["QCQSCDManagedOnBehalf", "QCNoQSCD"],
            ["QCSSCDStatusAsInCert"], ["QCWithSSCD", "QCNoSSCD"]]
    by_policy = [(qualifiers, ("all", ("policy", f"urn:oid:{POLICY}{number}"))) for number, qualifiers in enumerate(sets) if qualifiers]
    bits = {"nonRepudiation": True, "digitalSignature": False}
    by_criteria = [
        (["QCForESeal"], ("all", ("policy", POLICY + "50"), ("usage", bits))),
        (["QCForESeal"], ("atLeastOne", ("policy", "oid:" + POLICY + "51"), ("policy", POLICY + "52", POLICY + "53"))),
        (["QCForESeal"], ("all", ("policy", POLICY + "54"), ("none", ("policy", POLICY + "55"), ("usage", {"digitalSignature": True})))),
        (["QCForESeal"], ("all", ("policy", POLICY + "56"), ("purpose", "1.3.6.1.5.5.7.3.4"))),
        (["QCForESeal"], ("all", ("policy", POLICY + "57"), ("subject", "2.5.4.10"))),
        (["QCForESeal"], ("all", ("policy", POLICY + "58"), ("subject", "2.5.4.42"))),
        (["QCForESeal"], ("all", ("policy", POLICY + "60"), ("usage", {"nonRepudiation": False}))),
        (["QCForESeal"], ("all", ("policy", POLICY + "61"), ("usage", {"nonRepudiation": True}))),
    ]
    rules = by_policy + by_criteria
    root = Party("Invented Root", authority=True)
    full = Party("Invented CA", root, authority=True)
    only_signatures = Party("Invented Signature CA", root, authority=True)
    only_seals = Party("Invented Seal CA", root, authority=True)
    withdrawn = Party("Invented Withdrawn CA", root, authority=True)
    twice = Party("Invented Double CA", root, authority=True)
    odd = Party("Invented Odd CA", root, authority=True)
    old = Party("Invented Old CA", root, authority=True)
    stopped = Party("Invented Stopped CA", root, authority=True)
    revoked = Party("Invented Revoked CA", root, authority=True)
    unlisted = Party("Invented Unlisted CA", root, authority=True)
    moved = Party("Invented Moved CA", root, authority=True)
    # Another certificate for the same name and key, as after a renewal.
    reissued = Party("Invented CA", root, authority=True, key=full.key, start=datetime.datetime(2024, 1, 1), end=datetime.datetime(2060, 1, 1))
    below = Party("Invented Lower CA", full, authority=True)
    # The same authority also has a certificate from an unlisted one.
    crossed = Party("Invented Lower CA", unlisted, authority=True, key=below.key)
    # It has a critical extension that no platform knows.
    limited = Party("Invented Limited CA", full, authority=True, critical=True, extensions=[x509.UnrecognizedExtension(x509.ObjectIdentifier(POLICY + "99"), b"\5\0")])
    # The same name with another key.
    renewed = Party("Invented Lower CA", full, authority=True)
    broken_name = Party("Invented\nBroken CA", root, authority=True)
    # A listed service for certificates also issued this certificate for timestamps.
    foreign_stamps = Party("Unlisted Timestamps", only_signatures, key=rsa.generate_private_key(65537, 2048),
                           extensions=[x509.ExtendedKeyUsage([ExtendedKeyUsageOID.TIME_STAMPING])])
    stamps = Party("Invented Timestamps", root, key=rsa.generate_private_key(65537, 2048), extensions=[x509.ExtendedKeyUsage([ExtendedKeyUsageOID.TIME_STAMPING])])
    old_stamps = Party("Invented Withdrawn Timestamps", root, key=rsa.generate_private_key(65537, 2048),
                       extensions=[x509.ExtendedKeyUsage([ExtendedKeyUsageOID.TIME_STAMPING])])
    closed_stamps = Party("Invented Closed Timestamps", root, key=rsa.generate_private_key(65537, 2048),
                          extensions=[x509.ExtendedKeyUsage([ExtendedKeyUsageOID.TIME_STAMPING])])

    combinations = [(qualified, types) for qualified in (True, False) for types in ((), (1,), (2,), (3,), (1, 2), (1, 3), (2, 3), (1, 2, 3))]
    for number, qualifiers in enumerate(sets):
        for qualified, types in combinations if number < 13 else [(True, (1,)), (True, (2,))]:
            for device in (False, True) if number >= 13 or (number == 0 and qualified) else (False,):
                name = f"{'+'.join(qualifiers) or 'none'} {'stated' if qualified else 'silent'} {''.join(map(str, types)) or '-'}{' device' if device else ''}"
                case(name, full, statements(qualified, types, device) + policies(POLICY + str(number)))
    for issuer, title in ((only_signatures, "signatures only"), (only_seals, "seals only")):
        for qualified, types in combinations:
            case(f"{title} {'stated' if qualified else 'silent'} {''.join(map(str, types)) or '-'}", issuer, statements(qualified, types))
    signing, both = (False, True) + (False,) * 7, (True, True) + (False,) * 7
    for name, identifiers, usage in (("all matches", [50], signing), ("all fails", [50], both), ("one matches", [51], both), ("other matches", [52, 53], both),
                                     ("half fails", [52], both), ("none matches", [54], signing), ("none fails", [54, 55], signing), ("none fails too", [54], both)):
        case("criteria " + name, full, statements(True, (1,)) + policies(*(POLICY + str(number) for number in identifiers)), key_usage=usage)
    mail = [x509.ExtendedKeyUsage([ExtendedKeyUsageOID.EMAIL_PROTECTION])]
    case("criteria purpose matches", full, statements(True, (1,)) + policies(POLICY + "56") + mail)
    case("criteria purpose fails", full, statements(True, (1,)) + policies(POLICY + "56"))
    case("criteria subject matches", full, statements(True, (1,)) + policies(POLICY + "57"))
    case("criteria subject fails", full, statements(True, (1,)) + policies(POLICY + "58"))
    case("law of GB", full, under_law_of("GB"))
    case("law of EU", full, under_law_of("EU"))
    # Issued before the eIDAS regulation.
    early = datetime.datetime(2015, 1, 1)
    for number in (0, 1, 2, 9, 13, 14, 17, 18, 20, 21, 24, 25):
        for name, extensions in (("stated", statements(True)), ("qcp", policies("0.4.0.1456.1.2")), ("qcp+", policies("0.4.0.1456.1.1")), ("silent", [])):
            own = [value for value in extensions if not isinstance(value, x509.CertificatePolicies)]
            listed = [item.policy_identifier.dotted_string for value in extensions if isinstance(value, x509.CertificatePolicies) for item in value]
            case(f"early {'+'.join(sets[number]) or 'none'} {name}", old, own + policies(*listed, POLICY + str(number)), start=early)
    stated = statements(True, (1,), True)
    case("withdrawn later", withdrawn, stated)
    case("issued after withdrawal", withdrawn, stated, start=datetime.datetime(2026, 7, 1))
    case("two services", twice, stated)
    case("line break in the name", broken_name, stated)
    case("moved service", moved, stated)
    damaged = {"nothing": ("all",)} | {kind: ("all", (kind,)) for kind in ("empty policies", "foreign policies", "empty purposes", "no other criteria", "empty usages")}
    careless = {kind: Party(f"Invented {kind} CA", root, authority=True) for kind in damaged}
    for kind, issuer in careless.items():
        case(f"rule with {kind}", issuer)
    # Several lists name this authority: XA, the closed XE and XC, which has the wrong signer.
    shared, absent = Party("Invented Shared CA", country="ZZ", authority=True), Party("Invented Guest CA", country="XC", authority=True)
    case("service in several lists", shared, stated)
    case("list XC with a service in XA", absent, stated)
    restricted = Party("Invented Restricted CA", root, authority=True)
    case("rule with an unknown extension", restricted, stated)
    # Anyone can put the name and key of a listed service in a certificate and sign it with another key.
    cases.append(("copy of a listed service", Party("Invented CA", unlisted, authority=True, key=full.key, start=ISSUED, extensions=stated)))
    case("unknown type", full, statements(True, (4,)))
    guest = Party("Invented Leaving CA", country="XE", authority=True)
    case("service that left a closed list", guest, stated)
    before, after = Party("Invented Former CA", root, authority=True), Party("Invented Later CA", root, authority=True)
    case("service that has another type now", before, stated)
    case("early service of another type", after, statements(True), start=early)
    regranted = Party("Invented Regranted CA", root, authority=True)
    again = case("service granted again", regranted, stated)
    case("usage missing", full, statements(True, (1,)) + policies(POLICY + "60"), key_usage=False)
    case("usage missing too", full, statements(True, (1,)) + policies(POLICY + "61"), key_usage=False)
    case("critical statements", full, stated, critical=True)
    case("below an authority with an unknown limit", limited, stated)
    case("unknown status", odd, stated)
    case("early supervision ended", stopped, statements(True), start=early)
    case("not listed", unlisted, stated)
    case("early status unknown later", revoked, statements(True), start=early)
    case("renewed authority", renewed, stated, issuer_key_id=False)
    case("below a listed service", below, stated)
    # The list names an authority and also the root above it, with other purposes or another status.
    listed_root = Party("Invented Listed Root", authority=True)
    sealing = Party("Invented Sealing CA", listed_root, authority=True)
    ended = Party("Invented Ended CA", listed_root, authority=True)
    # This service and the next one are in the closed list too. The next one had left it before.
    taken = Party("Invented Taken Over CA", country="XE", authority=True)
    case("service taken over", taken, stated)
    early_move = Party("Invented Early Move CA", country="XE", authority=True)
    case("service moved before the closing", early_move, stated, start=datetime.datetime(2026, 9, 1))
    # The list names five authorities with the same name, but not this one.
    twins = [Party("Invented Twin CA", authority=True) for _ in range(6)]
    case("another authority with a listed name", twins[5], stated)
    november = Party("Invented November CA", root, authority=True)
    expired_stamps = Party("Invented Expired Timestamps", root, end=datetime.datetime(2026, 9, 1), key=rsa.generate_private_key(65537, 2048),
                           extensions=[x509.ExtendedKeyUsage([ExtendedKeyUsageOID.TIME_STAMPING])])
    quiet = Party("Invented Quiet CA", listed_root, authority=True)
    case("ended service without a purpose below a listed root", quiet, stated)
    stamp_authority = Party("Invented Timestamp Authority", authority=True, key=rsa.generate_private_key(65537, 2048))
    ended_unit = Party("Invented Ended Unit", stamp_authority, key=rsa.generate_private_key(65537, 2048),
                       extensions=[x509.ExtendedKeyUsage([ExtendedKeyUsageOID.TIME_STAMPING])])
    case("sealing service below a listed root", sealing, stated)
    case("seal from a service below a listed root", sealing, statements(True, (2,)))
    case("ended service below a listed root", ended, stated)
    case("not listed yet", only_signatures, stated, start=datetime.datetime(2014, 1, 1))

    agency = Party("Invented List Signer", country="XA")
    states = [("granted", NEW, ALL, rules)]
    listed = build_list("XA", 7)
    services(listed, ("CA/QC", "Invented CA", full, states),
             ("CA/QC", "Invented Signature CA", only_signatures, [("granted", NEW, ALL[:1], [])]),
             ("CA/QC", "Invented Seal CA", only_seals, [("granted", NEW, ALL[1:2], [])]),
             ("CA/QC", "Invented Withdrawn CA", withdrawn, [("withdrawn", datetime.datetime(2026, 6, 1), ALL, []), ("granted", NEW, ALL, [])]),
             ("CA/QC", "Invented Double CA", twice, [("granted", NEW, ALL, [])]),
             ("CA/QC", "Invented Double CA", twice, [("withdrawn", datetime.datetime(2026, 6, 1), ALL, []), ("granted", NEW, ALL, [])]),
             ("CA/QC", "Invented Odd CA", odd, [("accredited", NEW, ALL, [])]),
             ("CA/QC", "Invented Old CA", old, [("granted", NEW, ALL, rules), ("accredited", OLD, [], rules)]),
             ("CA/QC", "Invented Stopped CA", stopped, [("granted", NEW, ALL, []), ("supervisionceased", OLD, [], [])]),
             ("CA/QC", "Invented Revoked CA", revoked, [("supervisionrevoked", NEW, ALL, []), ("undersupervision", OLD, [], [])]),
             ("CA/QC", "Invented Broken CA", broken_name, [("granted", NEW, ALL, [])]),
             ("CA/QC", "Invented New Service", moved, [("granted", datetime.datetime(2026, 7, 1), ALL, [])]),
             ("CA/QC", "Invented Earlier Service", moved, [("granted", NEW, ALL, [])]),
             *(("CA/QC", f"Invented {kind} CA", issuer, [("granted", NEW, ALL, [(["QCStatement", "QCForESig"], damaged[kind])])]) for kind, issuer in careless.items()),
             ("CA/QC", "Invented Leaving CA", guest, [("granted", NEW, ALL, [])]),
             ("CA/QC", "Invented Former CA", before, [("PKC:recognisedatnationallevel", datetime.datetime(2026, 6, 1), [], []), ("granted", NEW, ALL, [])]),
             ("CA/QC", "Invented Later CA", after, [("granted", NEW, ALL, []), ("PKC:undersupervision", OLD, [], [])]),
             ("CA/QC", "Invented Regranted CA", regranted, [("granted", datetime.datetime(2026, 6, 1), ALL, []), ("withdrawn", datetime.datetime(2025, 12, 1), ALL, []),
                                                            ("granted", NEW, ALL, [])]),
             ("CA/QC", "Invented Taken Over CA", taken, [("granted", datetime.datetime(2026, 10, 15), ALL, [])]),
             ("CA/QC", "Invented November CA", november, [("withdrawn", datetime.datetime(2026, 11, 20), ALL, []), ("granted", NEW, ALL, [])]),
             ("TSA/QTST", "Invented Expired Timestamps", expired_stamps, [("granted", NEW, [], [])]),
             ("CA/QC", "Invented Early Move CA", early_move, [("granted", datetime.datetime(2026, 6, 1), ALL, [])]),
             *(("CA/QC", "Invented Twin CA", twin, [("granted", NEW, ALL, [])]) for twin in twins[:5]),
             ("CA/QC", "Invented Quiet CA", quiet, [("withdrawn", datetime.datetime(2020, 1, 1), [], [])]),
             ("TSA/QTST", "Invented Timestamp Authority", stamp_authority, [("granted", NEW, [], [])]),
             ("TSA/QTST", "Invented Ended Unit", ended_unit, [("withdrawn", datetime.datetime(2025, 6, 1), [], []), ("granted", NEW, [], [])]),
             ("CA/QC", "Invented Listed Root", listed_root, [("granted", NEW, ["ForeSignatures"], [])]),
             ("CA/QC", "Invented Sealing CA", sealing, [("granted", NEW, ["ForeSeals"], [])]),
             ("CA/QC", "Invented Ended CA", ended, [("withdrawn", datetime.datetime(2026, 6, 1), ALL, []), ("granted", NEW, ALL, [])]),
             ("CA/QC", "Invented Restricted CA", restricted, [("granted", NEW, (*ALL, "unknown"), [])]),
             ("CA/QC", "Invented Shared CA", shared, [("granted", NEW, ALL, [])]),
             ("CA/QC", "Invented Guest CA", absent, [("granted", NEW, ALL, [])]),
             ("CA/PKC", "Not a qualified service", unlisted, [("recognisedatnationallevel", NEW, [], [])]),
             ("TSA/QTST", "Invented Timestamps", stamps, [("granted", NEW, [], [])]),
             ("TSA/QTST", "Invented Withdrawn Timestamps", old_stamps, [("withdrawn", datetime.datetime(2025, 6, 1), [], []), ("granted", NEW, [], [])]))
    files["XA.xml"] = sign_list(listed, agency)
    former_stamps = Party("Invented Renewed Timestamps", key=rsa.generate_private_key(65537, 2048), extensions=[x509.ExtendedKeyUsage([ExtendedKeyUsageOID.TIME_STAMPING])])
    # Later issues. XA-damaged.xml has a wrong date, XA-short.xml expires before the others, and XA-version.xml has a
    # future version. XA-date.xml has a wrong date in its head, XA-unnumbered.xml has no number, and XA-old-version.xml repeats an issue in version 5.
    for name, number in (("XA-next.xml", 8), ("XA-damaged.xml", 9), ("XA-short.xml", 10), ("XA-version.xml", 11), ("XA-date.xml", 12), ("XA-unnumbered.xml", 13),
                         ("XA-old-version.xml", 7)):
        later = build_list("XA", number, **{10: {"due": datetime.datetime(2026, 12, 15)}, 11: {"version": "7"}, 7: {"version": "5"}}.get(number, {}))
        services(later, ("CA/QC", "Invented CA", full, [("withdrawn", datetime.datetime(2026, 7, 1), ALL, []), ("granted", NEW, ALL, [])]),
                 ("TSA/QTST", "Invented Misspelled Timestamps", None, [("granted", NEW, [], [])]),
                 ("TSA/QTST", "Invented Renewed Timestamps", former_stamps, [("granted", NEW, [], [])]))
        if number == 9:
            next(later.iter(f"{{{TSL}}}StatusStartingTime")).text = "yesterday"
        if number == 12:
            next(later.iter(f"{{{TSL}}}NextUpdate"))[0].text = "2027-13-01T00:00:00Z"
        if number == 13:
            next(later.iter(f"{{{TSL}}}TSLSequenceNumber")).text = "?"
        files[name] = sign_list(later, agency)

    # The other lists have one problem each. XG has no file.
    helper = Party("Invented Second List Signer", country="XE")
    signers_, others = {"XA": agency}, {}
    for territory, options in (("XB", {"version": "5"}), ("XC", {}), ("XD", {}), ("XE", {"due": None}), ("XF", {}), ("XG", {}),
                               ("XH", {"issued": datetime.datetime(2026, 1, 1), "due": datetime.datetime(2026, 7, 1)})):
        signers_[territory] = Party("Invented List Signer", country=territory)
        authority = Party("Invented CA", country=territory, authority=True)
        others[territory] = case(f"list {territory}", authority, stated, country=territory)
        listed = build_list(territory, 1, **options)
        services(listed, ("CA/QC", "Invented CA", authority, states[:1] if territory != "XF" else [("granted", NEW, ALL, [])]),
                 *([("TSA/QTST", "Invented Closed Timestamps", closed_stamps, [("granted", NEW, [], [])]),
                    ("CA/QC", "Invented Shared CA", shared, [("granted", NEW, ALL, [])]),
                    ("CA/QC", "Invented Leaving CA", guest, [("granted", NEW, ALL, [])]),
                    ("CA/QC", "Invented Taken Over CA", taken, [("granted", NEW, ALL, [])]),
                    ("CA/QC", "Invented Early Move CA", early_move, [("withdrawn", datetime.datetime(2026, 6, 1), ALL, []), ("granted", NEW, ALL, [])]),
                    ("CA/QC", "Invented Unreadable CA", Unreadable(), [("granted", NEW, ALL, [])]),
                    ("CA/QC", "Invented Misspelled CA", None, [("granted", NEW, ALL, [])])] if territory == "XE" else []),
                 *([("CA/QC", "Invented Shared CA", shared, [("granted", NEW, ALL, [])])] if territory == "XC" else []))
        if territory == "XF":
            next(listed.iter(f"{{{TSL}}}StatusStartingTime")).text = "yesterday"
        if territory != "XG":
            files[territory + ".xml"] = sign_list(listed, Party("Stranger", country=territory) if territory == "XC" else signers_[territory], territory != "XD",
                                                  [helper] if territory == "XE" else [])

    case("list XE without the service", Party("Invented Later CA", country="XE", authority=True), stated, country="XE")

    # The second issue is signed with a certificate that only the first one announces.
    first = Party("Invented Commission 1", key=rsa.generate_private_key(65537, 2048), country="XZ")
    second = Party("Invented Commission 2", country="XZ")
    mime = "application/vnd.etsi.tsl+xml"
    pointers = [("XA", "https://example.invalid/XA.pdf", [agency], "application/pdf")] + [
        # The list of XE names both of its announced certificates.
        (territory, f"https://example.invalid/{territory}.xml", [helper, party] if territory == "XE" else [party], mime) for territory, party in signers_.items()]
    for name, sequence, signer, announced, information in (
            ("EU.xml", 1, first, [first, second], ["https://example.invalid/journal"]),
            ("EU-next.xml", 2, second, [second], ["https://example.invalid/EU.xml", "https://example.invalid/journal"])):
        files[name] = sign_list(build_list("EU", sequence, pointers=[("EU", "https://example.invalid/EU-next.xml", announced, mime)] + pointers,
                                             information=information), signer)
    # Two more changes of the signer. Each issue announces the next one.
    fourth = Party("Invented Commission 4", country="XZ")
    for name, sequence, signer, announced, information in (
            ("EU-changed.xml", 5, second, [second, fourth], ["https://example.invalid/EU.xml"]),
            ("EU-changed-again.xml", 6, fourth, [fourth], ["https://example.invalid/EU-changed.xml", "https://example.invalid/EU.xml"])):
        files[name] = sign_list(build_list("EU", sequence, pointers=[("EU", "https://example.invalid/EU-changed-again.xml", announced, mime)] + pointers,
                                             information=information), signer)
    # The next issue has a future version.
    files["EU-version.xml"] = sign_list(build_list("EU", 7, version="7", pointers=[("EU", "https://example.invalid/EU-next.xml", [second], mime)] + pointers), second)
    # This one does not announce its own signer.
    files["EU-unannounced.xml"] = sign_list(build_list("EU", 8, pointers=[("EU", "https://example.invalid/EU-next.xml", [first], mime)] + pointers), second)
    # Later, the Official Journal names a certificate that no earlier issue announces.
    third = Party("Invented Commission 3", country="XZ")
    files["EU-new-journal.xml"] = sign_list(build_list("EU", 3, pointers=[("EU", "https://example.invalid/EU-new-journal.xml", [third], mime)] + pointers
                                                              # One damaged certificate must not affect the other countries.
                                                              + [("XG", "https://example.invalid/XG.xml", [None], mime)]), third)
    # The second issue dropped this signer.
    files["EU-retired-signer.xml"] = sign_list(build_list("EU", 4, pointers=[("EU", "https://example.invalid/EU-next.xml", [first], mime)] + pointers), first)
    files["commission.cer"] = first.der()
    files["commission-new.cer"] = third.der()

    plain = (ROOT / "encrypted/plain.pdf").read_bytes().replace(b"/Metadata 8 0 R", b" " * 15)

    def sign(party, *included, service=None, chain=(), stamped=SIGNED):
        certificate, key = party.pair()
        store = SimpleCertificateStore()
        for other in included:
            store.register(other.pair()[0])
        stamper = None
        if service:
            stamp_store = SimpleCertificateStore()
            for other in (service, *chain):
                stamp_store.register(other.pair()[0])
            stamper = DummyTimeStamper(*service.pair(), certs_to_embed=stamp_store, fixed_dt=stamped)
        return signers.PdfSigner(signers.PdfSignatureMetadata(field_name="Approval", md_algorithm="sha256", subfilter=fields.SigSeedSubFilter.PADES),
                                 signer=signers.SimpleSigner(signing_cert=certificate, signing_key=key, cert_registry=store), timestamper=stamper).sign_pdf(
            IncrementalPdfFileWriter(BytesIO(plain)), bytes_reserved=12000).getvalue()

    person = Party("Test Person", full, start=ISSUED, extensions=stated, organization="Test")
    lost = Party("Test Late Person", withdrawn, start=ISSUED, extensions=stated, organization="Test")
    files["qualified.pdf"] = sign(person, full)
    files["withdrawn-with-timestamp.pdf"] = sign(lost, withdrawn, service=stamps)
    files["withdrawn-with-old-timestamp.pdf"] = sign(lost, withdrawn, service=old_stamps)
    files["withdrawn-with-unlisted-timestamp.pdf"] = sign(lost, withdrawn, service=foreign_stamps, chain=[only_signatures])
    after_closing = datetime.datetime(2026, 11, 15, 12, tzinfo=UTC)
    for name, moment_ in (("timestamp-from-closed-list.pdf", after_closing), ("timestamp-before-closing.pdf", SIGNED)):
        files[name] = sign(lost, withdrawn, service=closed_stamps, stamped=moment_)
    # Only the timestamping service is in a list that can be used.
    files["missing-list-with-timestamp.pdf"] = sign(others["XG"], service=stamps)
    files["missing-list-with-unlisted-timestamp.pdf"] = sign(others["XG"], service=foreign_stamps, chain=[only_signatures])
    distant_stamps = Party("Invented Distant Timestamps", country="XG", key=rsa.generate_private_key(65537, 2048),
                           extensions=[x509.ExtendedKeyUsage([ExtendedKeyUsageOID.TIME_STAMPING])])
    files["withdrawn-with-unchecked-timestamp.pdf"] = sign(lost, withdrawn, service=distant_stamps)
    files["regranted-with-unchecked-timestamp.pdf"] = sign(again, regranted, service=distant_stamps)
    # The list has a damaged certificate for the service. The second certificate is also a qualified one for seals, and the third has the name
    # of another service in the list.
    stamping = x509.ExtendedKeyUsage([ExtendedKeyUsageOID.TIME_STAMPING])
    for name, title, issuer, more in (("misspelled-timestamps.pdf", "Invented Misspelled Timestamps", None, []),
                                      ("misspelled-qualified-timestamps.pdf", "Invented Misspelled Timestamps", full, stated),
                                      ("misspelled-renewed-timestamps.pdf", "Invented Renewed Timestamps", None, [])):
        files[name] = sign(person, full, service=Party(title, issuer, start=ISSUED, key=rsa.generate_private_key(65537, 2048), extensions=[stamping, *more]))
    stamped_only = BytesIO()
    signers.PdfTimeStamper(DummyTimeStamper(*closed_stamps.pair(), certs_to_embed=SimpleCertificateStore(), fixed_dt=SIGNED)).timestamp_pdf(
        IncrementalPdfFileWriter(BytesIO(plain)), "sha256", output=stamped_only)
    files["document-timestamp-before-closing.pdf"] = stamped_only.getvalue()
    # Certificates with a damaged start date or country.
    files["damaged-timestamp-date.pdf"] = sign(person, full, service=DamagedDate(
        "Invented Renewed Timestamps", key=rsa.generate_private_key(65537, 2048), extensions=[stamping]))
    files["damaged-signer-country.pdf"] = sign(DamagedCountry("Test Damaged Person", country="XQ", extensions=stated))
    files["damaged-timestamp-country.pdf"] = sign(person, full, service=DamagedCountry(
        "Invented Damaged Timestamps", country="XQ", key=rsa.generate_private_key(65537, 2048), extensions=[stamping]))
    files["timestamp-from-withdrawn-unit.pdf"] = sign(lost, withdrawn, service=ended_unit)
    files["expired-timestamps.pdf"] = sign(lost, withdrawn, service=expired_stamps)
    files["timestamp-after-closing.pdf"] = sign(Party("Test November Person", november, start=ISSUED, extensions=stated, organization="Test"), november,
                                                service=closed_stamps, stamped=after_closing)
    files["renewed-authority.pdf"] = sign(person, reissued)
    files["not-listed.pdf"] = sign(Party("Test Stranger", unlisted, start=ISSUED, extensions=stated, organization="Test"), unlisted)
    files["certificates.txt"] = "".join(f"{name}\t{base64.b64encode(party.der()).decode()}\n" for name, party in cases + [("lower authority", below), ("renewed lower authority", renewed), ("limited authority", limited),
                                                                                                                 ("crossed lower authority", crossed)]).encode()
    for name, content in files.items():
        (output / name).write_bytes(content)


main()
