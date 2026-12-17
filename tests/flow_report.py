"""Expected metadata shared by the independent and packed report checks."""
import xml.etree.ElementTree as ET


NS = {"rdf": "http://www.w3.org/1999/02/22-rdf-syntax-ns#", "dc": "http://purl.org/dc/elements/1.1/",
      "xmp": "http://ns.adobe.com/xap/1.0/", "id": "http://www.aiim.org/pdfa/ns/id/"}


def check_xmp(packet):
    [description] = ET.fromstring(packet).findall("rdf:RDF/rdf:Description", NS)
    assert description.get(f"{{{NS['id']}}}part") == "3"
    assert description.get(f"{{{NS['id']}}}conformance") == "B"
    [title] = description.findall("dc:title/rdf:Alt/rdf:li", NS)
    assert title.get("{http://www.w3.org/XML/1998/namespace}lang") == "x-default"
    assert title.text == "Flow test FT-01"
    assert description.findtext("dc:creator/rdf:Seq/rdf:li", namespaces=NS) == "Müller & Lee"
    assert description.findtext("xmp:CreateDate", namespaces=NS) == "2026-05-14T09:35:00+02:00"
    assert description.findtext("xmp:ModifyDate", namespaces=NS) == "2026-05-14T09:40:00+02:00"
