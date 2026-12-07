"""Build selection cases and independently inspect the pilot with qpdf via pikepdf."""

import hashlib
import json
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

import pikepdf as p


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def selection_fixtures(directory):
    directory.mkdir(parents=True, exist_ok=True)
    cases = {
        "ranking": (["ZUGFERD-INVOICE.XML", "xrechnung.xml", "other"],
                    [("  FaCtUr-X.XML ", 2), ("a", 0), ("b", 1)], [0]),
        "association-tie": (["factur-x.xml", "FACTUR-X.XML"], [("a", 0), ("b", 1)], [1]),
        "later-alias": (["other", "factur-x.xml"], [("a", 0), ("b", 1), ("factur-x.xml", 0)], []),
    }
    for case, (names, keys, associated) in cases.items():
        with p.Pdf.new() as pdf:
            pdf.add_blank_page()
            files = []
            for index, name in enumerate(names):
                payload = pdf.make_stream(f"{case}-{index}".encode())
                payload.Type = p.Name.EmbeddedFile
                payload.Subtype = p.Name("/text/xml")
                files.append(pdf.make_indirect(p.Dictionary(Type=p.Name.Filespec, F=name,
                    EF=p.Dictionary(F=payload), AFRelationship=p.Name.Alternative)))
            pairs = p.Array()
            for key, index in keys:
                pairs.extend([p.String(key), files[index]])
            pdf.Root.Names = p.Dictionary(EmbeddedFiles=p.Dictionary(Names=pairs))
            pdf.Root.AF = p.Array([files[i] for i in associated])
            pdf.save(directory / f"{case}.pdf", force_version="2.0", deterministic_id=True)


def compliant(report_file):
    root = ET.parse(report_file)
    reports = root.findall("./jobs/job/validationReport")
    require(len(reports) == 1, f"No single validation result in {report_file}")
    result = reports[0]
    require(result.get("jobEndStatus") == "normal" and result.get("isCompliant") == "true" and
            result.get("profileName") == "PDF/A-3b validation profile", f"PDF/A-3b failed: {report_file}")
    require(root.find("./batchSummary/validationReports").get("failedJobs") == "0", "Failed validator job")
    return root.find("./buildInformation/releaseDetails[@id='core']").get("version")


def inspect(root, source, output):
    fixture = root / "pilot" / "fixtures"
    carrier, xml, result = fixture / "carrier.pdf", fixture / "factur-x.xml", output / "invoice.pdf"
    vera_version = compliant(output / "verapdf-carrier.xml")
    require(compliant(output / "verapdf-invoice.xml") == vera_version, "Validator versions differ")
    fx = "{urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#}"
    schema = "{http://www.aiim.org/pdfa/ns/schema#}"
    expected = {"DocumentType": "INVOICE", "DocumentFileName": "factur-x.xml", "Version": "1.0", "ConformanceLevel": "EN 16931"}
    require(result.read_bytes().startswith(carrier.read_bytes()), "Carrier prefix changed")
    with p.open(carrier, attempt_recovery=False) as before, p.open(result, attempt_recovery=False) as after:
        require(before.pdf_version == after.pdf_version == "1.7", "Pilot carrier version changed")
        require(before.Root.OutputIntents[0].S == p.Name.GTS_PDFA1, "Missing PDF/A output intent")
        require(before.Root.OutputIntents[0].DestOutputProfile.objgen == after.Root.OutputIntents[0].DestOutputProfile.objgen
                and before.Root.OutputIntents[0].DestOutputProfile.read_bytes() == after.Root.OutputIntents[0].DestOutputProfile.read_bytes(),
                "Output profile changed")
        require([page.obj.objgen for page in before.pages] == [page.obj.objgen for page in after.pages],
                "Page references changed")
        associations = after.Root.AF
        tree = p.NameTree(after.Root.Names.EmbeddedFiles)
        require(len(associations) == 1 and list(tree.keys()) == ["factur-x.xml"], "Attachment registration differs")
        file = associations[0]
        require(file.objgen == tree["factur-x.xml"].objgen and file.is_indirect, "Tree and AF do not share one Filespec")
        require(str(file.F) == str(file.UF) == "factur-x.xml" and str(file.AFRelationship) == "/Alternative", "Filespec metadata differs")
        stream = file.EF.F
        require(stream.objgen == file.EF.UF.objgen and str(stream.Subtype) == "/text/xml", "Embedded stream metadata differs")
        require(str(stream.Params.ModDate).startswith("D:20261203120000") and stream.read_bytes() == xml.read_bytes(),
                "Modification time or XML differs")
        old = ET.fromstring(before.Root.Metadata.read_bytes())
        new = ET.fromstring(after.Root.Metadata.read_bytes())
        for key, value in expected.items():
            require(new.findtext(f".//{fx}{key}") == value, f"Incorrect XMP {key}")
        require(new.findtext(f".//{schema}namespaceURI") == fx[1:-1], "Missing Factur-X extension schema")
        title = ".//{http://purl.org/dc/elements/1.1/}title"
        require("".join(old.find(title).itertext()).strip() ==
                "".join(new.find(title).itertext()).strip() == "Rechnung RE-2026-0001", "Carrier title changed")
        producer = "{http://ns.adobe.com/pdf/1.3/}Producer"
        require([n.get(producer) for n in old.iter() if producer in n.attrib] ==
                [n.get(producer) for n in new.iter() if producer in n.attrib] == ["WeasyPrint 70.0"], "Producer changed")
        require(not before.get_warnings() and not after.get_warnings(), "Unexpected qpdf warning")
        registration = {"filespec": file.objgen, "embeddedStream": stream.objgen, "filename": str(file.UF),
                        "relationship": str(file.AFRelationship), "mediaType": str(stream.Subtype)[1:],
                        "modificationTime": str(stream.Params.ModDate), "xmp": expected}

    reference = source / "src"
    schemas = sorted((reference / "Raitung/Schemas/FacturX/EN16931").glob("*.xsd"))
    rules = sorted((reference / "Raitung.Validation/Rules/ferd").glob("FACTUR-X_EN16931*"))
    require(len(schemas) == 4 and len(rules) >= 2, "Incomplete validation artefacts")
    manifest = {
        "profile": "Factur-X 1.09.2 / ZUGFeRD 2.5.2, German EN 16931",
        "raitungCommit": "57fa70272d86f19f01b3017396a59ae2e59af3d8",
        "pdfPig": "0.1.17-alpha-202612060029-d6339", "carrierGenerator": "WeasyPrint 70.0",
        "dotnetSdk": subprocess.check_output(["dotnet", "--version"], text=True).strip(),
        "veraPDFImage": "verapdf/cli@sha256:d5ee329657cf9bc4b2400392dd54c7d0a0ce9980ff6fa2da5590eebeec007cdb",
        "veraPDF": vera_version, "qpdf": p.__libqpdf_version__, "pikepdf": p.__version__,
        "fixtureSource": "spike/pdf/samples/invoice.html and factur-x.xml at the recorded Raitung commit",
        "sha256": {file.name: digest(file) for file in
                   [source / "spike/pdf/samples/invoice.html", carrier, xml, result,
                    output / "verapdf-carrier.xml", output / "verapdf-invoice.xml", output / "invoice-validation.json"]},
        "validationArtefacts": {str(file.relative_to(reference)): digest(file) for file in schemas + rules},
        "registration": registration,
    }
    (output / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")


if __name__ == "__main__":
    command, *args = sys.argv[1:]
    if command == "selection":
        selection_fixtures(Path(args[0]))
    elif command == "compliant":
        print(compliant(Path(args[0])))
    elif command == "inspect":
        inspect(*map(Path, args))
    else:
        raise SystemExit("Expected selection, compliant or inspect")
