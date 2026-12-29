"""Check the standalone report with qpdf, Poppler and the pinned veraPDF 3b profile."""
from pathlib import Path
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

from flow_report import check_xmp
from handoff_conformance import VERAPDF_IMAGE
from writer import FIXTURES, ROOT, file_bytes, inspect, obj_value, qpdf, run, sha


FILES = {
    "flow.csv": ("/Data", "/text/csv", "D:20260514093000+02'00'"),
    "method.txt": ("/Supplement", "/text/plain", "D:20260401080000Z"),
}
# Conversion keeps the supplied offset. Registration on an existing report writes UTC.
CONVERTED = {**FILES, "method.txt": ("/Supplement", "/text/plain", "D:20260401080000+00'00'")}


def validate(checks, report):
    """Validate all PDFs in one veraPDF run. Each check holds a PDF, its SHA-256 and the rule failures it must have."""
    mounts, expected = [], {}
    for pdf, digest, failures in checks:
        assert sha(pdf.read_bytes()) == digest, (pdf, "changed after its other checks")
        # Include the hash in veraPDF's input name, so that the saved report identifies the exact file.
        target = f"/data/{pdf.stem}-{digest}.pdf"
        assert target not in expected, target
        expected[target] = failures
        mounts += ["--mount", f"type=bind,source={pdf},target={target},readonly"]
    result = subprocess.run(["docker", "run", "--rm", "--network", "none", "--platform", "linux/amd64", *mounts,
                             VERAPDF_IMAGE, "--flavour", "3b", "--format", "xml", *expected], capture_output=True)
    report.write_bytes(result.stdout)
    controls = sum(map(bool, expected.values()))
    if result.returncode not in (0, 1) or not result.stdout:
        raise RuntimeError(f"Unexpected veraPDF exit {result.returncode} for {report}: {result.stderr!r}")
    root = ET.fromstring(result.stdout)
    jobs = root.findall("jobs/job")
    names = [job.findtext("item/name") for job in jobs]
    if sorted(names) != sorted(expected):
        raise ValueError(f"Unexpected inputs in {report}: {names}")
    for name, job in zip(names, jobs, strict=True):
        validation = job.find("validationReport")
        details = None if validation is None else validation.find("details")
        if details is None:
            raise ValueError(f"No validation of {name} in {report}: {result.stderr!r}")
        failures = [(r.get("clause"), r.get("testNumber"), r.get("status")) for r in details.findall("rule")]
        if (validation.get("jobEndStatus") != "normal"
                or validation.get("profileName") != "PDF/A-3b validation profile"
                or validation.get("isCompliant") != str(not expected[name]).lower()
                or int(details.get("passedChecks")) <= 0 or int(details.get("failedRules")) != len(expected[name])
                or failures != expected[name]):
            raise ValueError(f"Incomplete or unexpected validation of {name} in {report}, failed rules: {failures}")
        print(f"{Path(name).stem} verified, failed rules: {failures}", flush=True)
    # Check the totals last, so that an unexpected verdict above names its file and rules.
    summary = root.find("batchSummary")
    counts = summary.find("validationReports")
    if (result.returncode != int(controls > 0) or summary.get("totalJobs") != str(len(expected))
            or counts.get("failedJobs") != "0"
            or counts.get("compliant") != str(len(expected) - controls) or counts.get("nonCompliant") != str(controls)
            or any(summary.get(k) != "0" for k in ("failedToParse", "encrypted", "outOfMemory", "veraExceptions"))):
        raise ValueError(f"Incomplete or unexpected validation in {report}: {result.stderr!r}")


def check_archive(pdf, expected, files=FILES):
    state = inspect(pdf)
    assert sorted(state["attachments"]) == expected
    objects = state["qpdf"][1]
    catalog = obj_value(objects, objects["trailer"]["value"]["/Root"])
    names = obj_value(objects, catalog["/Names"])
    tree = obj_value(objects, names["/EmbeddedFiles"])
    pairs = obj_value(objects, tree["/Names"])
    assert pairs[::2] == ["u:" + key for key in expected]
    assert sorted(pairs[1::2]) == sorted(obj_value(objects, catalog["/AF"]))
    for key, ref in zip(expected, pairs[1::2], strict=True):
        role, mime, stamp = files[key]
        spec = objects["obj:" + ref]["value"]
        assert spec["/Type"] == "/Filespec" and spec["/AFRelationship"] == role
        assert spec["/F"] == spec["/UF"] == "u:" + key
        payload = spec["/EF"]["/F"]
        assert spec["/EF"]["/UF"] == payload
        attrs = objects["obj:" + payload]["stream"]["dict"]
        assert attrs["/Type"] == "/EmbeddedFile" and attrs["/Subtype"] == mime
        assert attrs["/Params"]["/ModDate"] == "u:" + stamp
        original = (FIXTURES / "report" / key).read_bytes()
        assert qpdf(pdf, "--show-attachment=" + key) == file_bytes(pdf, payload) == original

    [ref] = obj_value(objects, catalog["/OutputIntents"])
    intent = obj_value(objects, ref)
    assert intent["/S"] == "/GTS_PDFA1"
    profile = intent["/DestOutputProfile"]
    assert objects["obj:" + profile]["stream"]["dict"]["/N"] == 3
    assert file_bytes(pdf, profile) == (FIXTURES / "report/sRGB-v2-magic.icc").read_bytes()
    packet = file_bytes(pdf, catalog["/Metadata"])
    check_xmp(packet)
    return packet


def appearance(pdf):
    qpdf(pdf, "--check")
    text = run("pdftotext", "-layout", pdf, "-")
    pixels = run("pdftoppm", "-r", "144", pdf)
    assert b"Flow test FT-01" in text and b"1.000 L/min" in text and pixels.startswith(b"P6")
    return text, pixels


def check_page_links(directory, queue):
    """Compare each page's /AF array with the pages that PageLinkChecks.cs requested, using qpdf."""
    subprocess.run(["dotnet", "run", "--project", "tests/WriterChecks", "-c", "Release", "--no-build", "--",
                    "--write-page-links", FIXTURES, directory], cwd=ROOT, check=True)
    converted = [["flow.csv"], ["pressure.csv", "notes.txt"], ["pressure.csv"]]
    registered = [["flow.csv", "late.csv", "more.csv"], ["pressure.csv", "notes.txt"], ["pressure.csv", "late.csv"]]
    for name, expected in (("links-converted", converted), ("links-registered", registered),
                           ("links-replaced", [["flow.csv"], []])):
        pdf = directory / f"{name}.pdf"
        qpdf(pdf, "--check")
        assert page_files(pdf) == expected, (name, page_files(pdf))
        queue(pdf)

    original = directory / "links-original.pdf"
    text = run("pdftotext", "-layout", original, "-")
    pixels = run("pdftoppm", "-r", "144", original)
    previous = original.read_bytes()
    for name, expected in (("links-first", [[], ["Prüfung.csv"], ["Prüfung.csv"]]),
                           ("links-second", [["late.csv"], ["Prüfung.csv"], ["Prüfung.csv", "late.csv"]])):
        pdf = directory / f"{name}.pdf"
        data = pdf.read_bytes()
        assert data.startswith(previous) and data[len(previous):].count(b"startxref") == 1
        previous = data
        qpdf(pdf, "--check")
        assert run("pdftotext", "-layout", pdf, "-") == text
        assert run("pdftoppm", "-r", "144", pdf) == pixels
        assert page_files(pdf) == expected
        state = inspect(pdf)
        objects = state["qpdf"][1]
        catalog = obj_value(objects, objects["trailer"]["value"]["/Root"])
        refs = obj_value(objects, catalog["/AF"])
        linked = {file for page in expected for file in page}
        assert set(state["attachments"]) == linked | {"method.txt"}
        assert len(refs) == len(linked)
        for key, file in state["attachments"].items():
            assert (file["filespec"] in refs) == (key in linked)
            # qpdf displays the Unicode key but name lookup can miss its UTF-16BE spelling.
            assert file_bytes(pdf, file["preferredcontents"]) == ("content of " + key).encode()


def check_figure_links(directory, queue):
    """Compare each file attachment annotation with the areas that PageLinkChecks.Figures.cs requested, using qpdf."""
    original = directory / "figures-original.pdf"
    text = run("pdftotext", "-layout", original, "-")
    pixels = run("pdftoppm", "-r", "144", original)
    upper, lower = [30, 110, 270, 180], [30, 20, 270, 90]
    converted = [[(upper, "Flow", ["flow.csv", "pressure.csv"]), (lower, "Prüfdruck 🙂", ["pressure.csv"])],
                 [(lower, None, ["pressure.csv"])], []]
    registered = [converted[0], [(upper, "Late", ["late.csv"]), *converted[1]], []]
    previous = original.read_bytes()
    for name, expected, files in (
            ("figures-converted", converted, [["flow.csv", "pressure.csv"], ["pressure.csv"], []]),
            ("figures-registered", registered, [["flow.csv", "pressure.csv"], ["pressure.csv", "late.csv"], ["late.csv"]])):
        pdf = directory / f"{name}.pdf"
        data = pdf.read_bytes()
        assert data.startswith(previous) and data[len(previous):].count(b"startxref") == 1
        previous = data
        qpdf(pdf, "--check")
        # The areas must not change the page or cover it.
        assert run("pdftotext", "-layout", pdf, "-") == text
        assert run("pdftoppm", "-r", "144", pdf) == pixels
        assert page_files(pdf) == files, (name, page_files(pdf))
        assert page_figures(pdf) == expected, (name, page_figures(pdf))
        assert page_jumps(pdf) == [[([36, 30, 100, 44], 3)], [([36, 30, 100, 44.5], 1)], []], (name, page_jumps(pdf))
        queue(pdf)


def page_figures(pdf):
    state = inspect(pdf)
    objects = state["qpdf"][1]
    pages = []
    for page in state["pages"]:
        figures = []
        for ref in obj_value(objects, objects["obj:" + page["object"]]["value"].get("/Annots", [])):
            annotation = objects["obj:" + ref]["value"]
            if annotation["/Subtype"] == "/Link":
                continue
            assert (annotation["/Type"], annotation["/Subtype"], annotation["/F"]) == ("/Annot", "/FileAttachment", 4)
            assert annotation["/FS"] == annotation["/AF"][0] and "/Contents" not in annotation
            assert list(annotation["/AP"]) == ["/N"] and file_bytes(pdf, annotation["/AP"]["/N"]) == b""
            title = annotation.get("/Subj")
            figures.append((annotation["/Rect"], title and title.removeprefix("u:"),
                            [obj_value(objects, file)["/UF"].removeprefix("u:") for file in annotation["/AF"]]))
        pages.append(figures)
    return pages


def page_jumps(pdf):
    """Return the area and target page number of each link, which must follow the figures so that it stays on top."""
    state = inspect(pdf)
    objects = state["qpdf"][1]
    numbers = {page["object"]: number for number, page in enumerate(state["pages"], 1)}
    pages = []
    for page in state["pages"]:
        refs = obj_value(objects, objects["obj:" + page["object"]]["value"].get("/Annots", []))
        annotations = [objects["obj:" + ref]["value"] for ref in refs]
        links = [annotation for annotation in annotations if annotation["/Subtype"] == "/Link"]
        assert annotations[len(annotations) - len(links):] == links
        for link in links:
            target = objects["obj:" + link["/Dest"][0]]["value"]
            assert link["/F"] == 4 and link["/Border"] == [0, 0, 0] and link["/Dest"][1:] == ["/XYZ", 0, target["/MediaBox"][3], None]
        pages.append([(link["/Rect"], numbers[link["/Dest"][0]]) for link in links])
    return pages


def check_pump_report(directory, queue):
    """Recover each page's and chart's file from the example report with qpdf alone."""
    example = ["dotnet", "run", "--project", "examples/PumpReport", "-c", "Release", "--no-build", "--"]
    subprocess.run([*example, "create", directory], cwd=ROOT, check=True)
    pdf = directory / "pump.pdf"
    qpdf(pdf, "--check")
    data = ["flow.csv", "pressure.csv", "temperature.csv"]
    assert page_files(pdf) == [[name] for name in data] + [data], page_files(pdf)
    charts = [([30, 236, 390, 312], "Volume", ["flow.csv"]), ([30, 154, 390, 230], "Outlet pressure", ["pressure.csv"]),
              ([30, 72, 390, 148], "Water temperature", ["temperature.csv"])]
    assert page_figures(pdf) == [[], [], [], charts], page_figures(pdf)
    assert [[target for _, target in links] for links in page_jumps(pdf)] == [[], [], [], [1, 2, 3]], page_jumps(pdf)
    names = ["flow.csv", "pressure.csv", "procedure.txt", "temperature.csv"]
    assert sorted(inspect(pdf)["attachments"]) == names
    for name in names:
        assert qpdf(pdf, "--show-attachment=" + name) == (FIXTURES / "report" / name).read_bytes(), name
    for number, printed in ((1, b"1.000 L/min"), (2, b"2.500 bar"), (3, "20.267 °C".encode())):
        assert printed in run("pdftotext", "-f", str(number), "-l", str(number), "-layout", pdf, "-"), printed
        result = run(*example, "read", pdf, str(number))
        assert b"recalculated " + printed in result, result
    for _, title, [name] in charts:
        rows = (FIXTURES / "report" / name).read_text().splitlines()[1:]
        result = run(*example, "chart", pdf, title).decode()
        assert result.splitlines()[0] == f"Page 4, {title}: {name}", result
        assert result.splitlines()[-1] == "Printed " + " ".join(row.split(",")[1] for row in rows), result
    queue(pdf)
    check_pump_failures(example, pdf, queue)


def check_pump_failures(example, pdf, queue):
    """Edit the generated report, letting qpdf's fix-qdf repair stream lengths and offsets."""
    # PDF/A-3 requires a line break outside the data before each endstream (6.1.7.1).
    qdf = run("qpdf", "--qdf", "--deterministic-id", "--newline-before-endstream",
              "--object-streams=disable", "--normalize-content=n", pdf, "-")
    [ref] = inspect(pdf)["pages"][1]["contents"]
    [result] = [line for line in file_bytes(pdf, ref).splitlines() if b" 22 Tf " in line]
    assert result.startswith(b"BT ") and qdf.count(result) == 1

    def reject(name, changed, message):
        target = pdf.with_name(name + ".pdf")
        target.write_bytes(subprocess.check_output(["fix-qdf"], input=changed))
        qpdf(target, "--check")
        read = subprocess.run([*example, "read", target, "2"], cwd=ROOT, capture_output=True, text=True)
        assert read.returncode == 1 and not read.stdout and read.stderr.splitlines() == [message], (name, read)

    def reject_chart(name, changed, message):
        target = pdf.with_name(name + ".pdf")
        target.write_bytes(subprocess.check_output(["fix-qdf"], input=changed))
        qpdf(target, "--check")
        read = subprocess.run([*example, "chart", target, "Outlet pressure"], cwd=ROOT, capture_output=True, text=True)
        assert (read.returncode, read.stdout, read.stderr.splitlines()) == (1, "", [message]), (name, read)

    assert qdf.count(b"1,2.480") == 1
    reject("changed-reading", qdf.replace(b"1,2.480", b"1,2.780"),
           "Page 2 prints 2.500 bar, but pressure.csv gives 2.600 bar.")
    reject_chart("changed-chart-reading", qdf.replace(b"1,2.480", b"1,2.780"),
                 "The chart Outlet pressure prints 2.480 2.510 2.510, but pressure.csv contains 2.780 2.510 2.510.")
    # Cover the first value of the chart with larger text.
    [ref] = inspect(pdf)["pages"][3]["contents"]
    value = [line for line in file_bytes(pdf, ref).splitlines() if b" 9 Tf " in line][3]
    assert qdf.count(value) == 1
    reject_chart("covered-chart-reading", qdf.replace(value, value + b"\n" + value.replace(b" 9 Tf ", b" 10 Tf ")),
                 "The chart Outlet pressure has hidden, overlapping or unreadable values.")
    reject("invalid-reading", qdf.replace(b"1,2.480", b"1,error"),
           "Page 2 has invalid readings in pressure.csv.")
    reject("missing-reading", qdf.replace(b"1,2.480", b"1"),
           "Expected a header followed by complete rows of readings.")
    hidden = b"q BT 3 Tr " + result[3:] + b" Q"
    # Replace the 5 in 2.500 with the following 0, using the example's four hex digits per glyph.
    start = result.index(b"<") + 1 + 2 * 4
    overlay = (result[:start] + result[start + 4:start + 8] + result[start + 4:]).replace(b" 22 Tf ", b" 21 Tf ")
    assert overlay != result.replace(b" 22 Tf ", b" 21 Tf ")
    shifted = b"q 1 0 0 1 -2 0 cm " + result + b" Q"
    for name, line in (("missing", b""), ("hidden", hidden), ("shifted", shifted),
                       ("hidden-with-overlay", hidden + b"\n" + overlay),
                       ("conflicting", result + b"\n" + overlay), ("duplicate", result + b"\n" + result)):
        reject(name, qdf.replace(result, line), "Page 2 needs one visible result in the expected position.")
    # An invisible result can contradict the visible one even in a conforming report.
    queue(pdf.with_name("hidden-with-overlay.pdf"))


def page_files(pdf):
    state = inspect(pdf)
    objects = state["qpdf"][1]
    catalog = obj_value(objects, objects["trailer"]["value"]["/Root"])
    registered = obj_value(objects, catalog["/AF"])
    pages = []
    for page in state["pages"]:
        refs = obj_value(objects, objects["obj:" + page["object"]]["value"].get("/AF", []))
        assert set(refs) <= set(registered), (pdf, "a page file must stay registered in the catalog")
        pages.append([obj_value(objects, ref)["/UF"].removeprefix("u:") for ref in refs])
    return pages


def main(output):
    output.mkdir(parents=True, exist_ok=True)
    directory = Path(tempfile.mkdtemp(dir=output))
    pages, data, report, complete, control = (
        directory / f"{name}.pdf" for name in ("pages", "data", "report", "complete", "part2"))
    checks = []

    def queue(pdf, failures=()):
        """Record a finished PDF for the veraPDF run at the end. Starting veraPDF once per file dominated this check.

        If an earlier check fails, veraPDF does not run. CI still uploads the PDFs.
        """
        checks.append((pdf, sha(pdf.read_bytes()), list(failures)))

    example = ["dotnet", "run", "--project", "examples/FlowReport", "-c", "Release", "--no-build", "--"]
    subprocess.run([*example, "create", directory], cwd=ROOT, check=True)
    original = appearance(pages)
    assert data.read_bytes().startswith(pages.read_bytes()) and appearance(data) == original
    packet = check_archive(data, ["flow.csv"])
    queue(data)

    subprocess.run([*example, "append", directory], cwd=ROOT, check=True)
    final = report.read_bytes()
    assert final.startswith(data.read_bytes()) and appearance(report) == original
    assert check_archive(report, sorted(FILES)) == packet
    queue(report)

    subprocess.run([*example, "complete", directory], cwd=ROOT, check=True)
    combined = complete.read_bytes()
    assert combined.startswith(pages.read_bytes()) and appearance(complete) == original
    assert combined.count(b"startxref") == data.read_bytes().count(b"startxref")
    assert check_archive(complete, sorted(FILES), CONVERTED) == packet
    queue(complete)

    # Change one byte in the actual catalog packet, keeping lengths, xref and all other bytes fixed.
    part = b'pdfaid:part="3"'
    assert final.count(packet) == packet.count(part) == 1
    control.write_bytes(final.replace(packet, packet.replace(part, b'pdfaid:part="2"')))
    queue(control, [("6.6.4", "2", "failed")])

    check_page_links(directory, queue)
    check_figure_links(directory, queue)
    check_pump_report(directory, queue)
    validate(checks, directory / "verapdf.xml")


if __name__ == "__main__":
    if not __debug__:
        sys.exit("Run the independent report checks with Python assertions enabled.")
    main(Path(sys.argv[1]).resolve())
