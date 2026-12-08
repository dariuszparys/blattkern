"""Generate small structural PDFs. Offsets and lengths come from the emitted bytes."""

import base64
import itertools
import zlib


HEADER = b"%PDF-1.7\n%\xe2\xe3\xcf\xd3\n"
PAGES = b"<< /Type /Pages /Count 1 /Kids [3 0 R] >>"
PAGE = b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> >>"
CATALOG = b"<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles 4 0 R >> >>"
TREE = b"<< /Names [(factur-x.xml) 5 0 R] >>"
FILESPEC = b"<< /Type /Filespec /F (factur-x.xml) /EF << /F 6 0 R >> >>"


def stream(data, fields=b"", length=None):
    if length is None:
        length = str(len(data)).encode()
    return b"<< " + fields + b" /Length " + length + b" >>\nstream\n" + data + b"\nendstream"


def direct(pdf, number, value):
    offset = len(pdf)
    pdf.extend(f"{number} 0 obj\n".encode() + value + b"\nendobj\n")
    return (1, offset, 0)


def subsections(entries):
    for _, group in itertools.groupby(enumerate(sorted(entries)), key=lambda item: item[1] - item[0]):
        yield [number for _, number in group]


def eof(pdf, pointer):
    pdf.extend(f"startxref\n{pointer}\n%%EOF\n".encode())


def table(pdf, entries, size, extra=b""):
    offset = len(pdf)
    pdf.extend(b"xref\n")
    if not entries:
        pdf.extend(b"0 0\n")
    for numbers in subsections(entries):
        pdf.extend(f"{numbers[0]} {len(numbers)}\n".encode())
        for number in numbers:
            kind, value, generation = entries[number]
            flag = "n" if kind else "f"
            pdf.extend(f"{value:010d} {generation:05d} {flag} \n".encode())
    pdf.extend(f"trailer\n<< /Size {size} /Root 1 0 R ".encode() + extra + b" >>\n")
    eof(pdf, offset)
    return offset


def paeth(left, above, upper_left):
    estimate = left + above - upper_left
    return min((left, above, upper_left), key=lambda neighbour: abs(estimate - neighbour))


def png_rows(rows, predictor):
    encoded = bytearray()
    above = bytes(7)
    for index, row in enumerate(rows):
        filter_kind = index % 5 if predictor == 15 else predictor - 10
        encoded.append(filter_kind)
        for column, value in enumerate(row):
            left = row[column - 1] if column else 0
            upper_left = above[column - 1] if column else 0
            prediction = (0, left, above[column], (left + above[column]) // 2,
                          paeth(left, above[column], upper_left))[filter_kind]
            encoded.append((value - prediction) & 255)
        above = row
    return bytes(encoded)


def xref_stream(pdf, number, entries, size, *, indexed=True, predictor=None,
                extra=b"", short_row=False, widths=(1, 4, 2)):
    mapping = " ".join(map(str, widths))
    fields = f"/Type /XRef /Size {size} /Root 1 0 R /W [{mapping}] ".encode() + extra
    if indexed:
        ranges = " ".join(f"{r[0]} {len(r)}" for r in subsections(entries))
        fields += f" /Index [{ranges}]".encode()
    rows = [b"".join(value.to_bytes(width, "big") for value, width in zip(entries[n], widths) if width)
            for n in sorted(entries)]
    if predictor is None:
        raw = b"".join(rows)
    else:
        raw = zlib.compress(png_rows(rows, predictor))
        fields += (f" /Filter [/FlateDecode] /DecodeParms [<< /Predictor {predictor}"
                   " /Columns 7 /Colors 1 /BitsPerComponent 8 >>]").encode()
    return direct(pdf, number, stream(raw[:-1] if short_row else raw, fields))[1]


def initial_objects(xml):
    return {1: CATALOG, 2: PAGES, 3: PAGE, 4: TREE, 5: FILESPEC,
            6: stream(xml, b"/Type /EmbeddedFile /Subtype /text#2Fxml")}


def pure_xref(xml, predictor=None, *, short_row=False):
    pdf = bytearray(HEADER)
    entries = {0: (0, 0, 65535)}
    for number, body in initial_objects(xml).items():
        entries[number] = direct(pdf, number, body)
    entries[7] = (1, len(pdf), 0)
    offset = xref_stream(pdf, 7, entries, 8, indexed=False, predictor=predictor, short_row=short_row)
    eof(pdf, offset)
    return pdf


def compressed_filespec(xml, *, hybrid_base=None, empty_table=False, wrong_slot=False, conflict=False):
    # Object stream 7 holds integer 9 (the encoded attachment length), then Filespec 5.
    # Its slot numbers deliberately differ from the contained object numbers.
    pdf = bytearray(HEADER if hybrid_base is None else hybrid_base)
    encoded = zlib.compress(xml)
    length = str(len(encoded)).encode()
    header = f"9 0 5 {len(length) + 1} ".encode()
    objects = initial_objects(xml)
    del objects[5]
    objects[6] = stream(encoded, b"/Type /EmbeddedFile /Subtype /text#2Fxml /Filter /FlateDecode", b"9 0 R")
    objects[7] = stream(zlib.compress(header + length + b" " + FILESPEC),
                        f"/Type /ObjStm /N 2 /First {len(header)} /Filter /FlateDecode".encode())
    primary = {0: (0, 0, 65535)} if hybrid_base is None else {}
    for number, body in objects.items():
        if hybrid_base is None or number >= 6:
            primary[number] = direct(pdf, number, body)
    primary[8] = (1, len(pdf), 0)
    compressed = {5: (2, 7, 0 if wrong_slot else 1), 9: (2, 7, 0)}
    if hybrid_base is not None:
        previous = int(hybrid_base.split(b"startxref\n")[-1].splitlines()[0])
        if empty_table:
            compressed.update(primary)
            primary.clear()
        companion = xref_stream(pdf, 8, compressed, 10)
        if conflict:
            primary[5] = direct(pdf, 5, FILESPEC.replace(b"factur-x.xml", b"conflict.xml"))
        table(pdf, primary, 10, f"/XRefStm {companion} /Prev {previous}".encode())
    else:
        offset = xref_stream(pdf, 8, primary | compressed, 10, indexed=False)
        eof(pdf, offset)
    return pdf


def latest_revisions(xml, classic_pdf):
    objects = initial_objects(b"first revision")
    objects[5] = FILESPEC.replace(b"factur-x.xml", b"old-name.xml")
    pdf = classic_pdf(objects.values())
    first = int(pdf.split(b"startxref\n")[-1].splitlines()[0])
    revised = {5: direct(pdf, 5, FILESPEC), 6: direct(pdf, 6, stream(b"middle revision"))}
    revised[7] = (1, len(pdf), 0)
    # All rows in this update are direct, generation zero: /W [0 4 0] supplies both defaults.
    middle = xref_stream(pdf, 7, revised, 8, extra=f"/Prev {first}".encode(), widths=(0, 4, 0))
    eof(pdf, middle)
    final = table(pdf, {6: direct(pdf, 6, stream(xml, b"/Type /EmbeddedFile"))},
                  8, f"/Prev {middle}".encode())
    freed = bytearray(pdf)
    table(freed, {0: (0, 6, 65535), 6: (0, 0, 1)}, 8, f"/Prev {final}".encode())
    return pdf, freed


def tree_objects(xml):
    unicode_name = (b"\xfe\xff" + "annexe-é(1).xml".encode("utf-16-be")).hex().encode("ascii")
    return [
        b"<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles 4 0 R >> /AF [5 0 R 10 0 R 11 0 R 13 0 R] >>",
        PAGES, PAGE,
        b"<< /Kids [7 0 R 8 0 R] >>",
        b"<< /Type /Filespec /F (invoice-fallback.xml) /UF (factur-x.xml) /EF << /F 6 0 R >> /AFRelationship /Alternative >>",
        stream(xml, f"/Type /EmbeddedFile /Subtype /text#2Fxml /Params << /Size {len(xml)} >>".encode()),
        b"<< /Limits [(a-key)(f-key)] /Kids [12 0 R 14 0 R] >>",
        b"<< /Limits [(z-key)(z-key)] /Names [(z-key) 9 0 R] >>",
        b"<< /Type /Filespec /F (duplicate.xml) /EF << /F 15 0 R >> >>",
        b"<< /Type /Filespec /F (duplicate.xml) /EF << /F 16 0 R >> /AFRelationship /Data >>",
        rb"<< /Type /Filespec /F (annexe-e\(1\).xml) /UF <" + unicode_name
        + b"> /EF << /UF 17 0 R >> /AFRelationship /Supplement >>",
        b"<< /Limits [(a-key)(a-key)] /Names [(a-key) 5 0 R] >>",
        b"<< /Type /Filespec /FS /URL /F (https://example.invalid/file) /AFRelationship /Supplement >>",
        b"<< /Limits [(f-key)(f-key)] /Names [(f-key) 5 0 R] >>",
        stream(b"tree duplicate\n", b"/Type /EmbeddedFile"),
        stream(b"associated duplicate\n", b"/Type /EmbeddedFile /Subtype /text#2Fplain"),
        stream(b"\x00endstream\n\xff", b"/Type /EmbeddedFile /Subtype /application#2Foctet-stream"),
    ]


def deep_tree(xml, classic_pdf, levels):
    objects = list(initial_objects(xml).values())
    objects[3] = b"<< /Kids [7 0 R] >>"  # root is level one
    bounds = b"/Limits [(factur-x.xml)(factur-x.xml)]"
    for level in range(2, levels):
        next_object = len(objects) + 2
        objects.append(b"<< " + bounds + f" /Kids [{next_object} 0 R] >>".encode())
    objects.append(b"<< " + bounds + b" /Names [(factur-x.xml) 5 0 R] >>")
    return classic_pdf(objects)


def reader_cases(xml, classic_pdf):
    cases = {f"xref-png-{p}.pdf": pure_xref(xml, p) for p in range(10, 16)}
    cases["object-stream.pdf"] = compressed_filespec(xml)
    original = initial_objects(b"old payload")
    original[5] = FILESPEC.replace(b"factur-x.xml", b"previous.xml")
    hybrid_base = classic_pdf(original.values())
    cases["hybrid-companion.pdf"] = compressed_filespec(xml, hybrid_base=hybrid_base)
    cases["hybrid-empty-table.pdf"] = compressed_filespec(xml, hybrid_base=hybrid_base, empty_table=True)
    cases["bad-object-slot.pdf"] = compressed_filespec(xml, wrong_slot=True)
    cases["hybrid-conflict.pdf"] = compressed_filespec(xml, hybrid_base=hybrid_base, conflict=True)
    cases["short-xref-record.pdf"] = pure_xref(xml, short_row=True)
    cases["mixed-revisions.pdf"], cases["free-shadow.pdf"] = latest_revisions(xml, classic_pdf)
    for depth in (64, 65):
        cases[f"tree-depth-{depth}.pdf"] = deep_tree(xml, classic_pdf, depth)
    tree = tree_objects(xml)
    tree[0] = tree[0].replace(b"/AF [5 0 R 10 0 R 11 0 R 13 0 R]", b"/AF 18 0 R")
    tree.append(b"[5 0 R 5 0 R 10 0 R 11 0 R 11 0 R 13 0 R]")
    cases["tree-associated.pdf"] = classic_pdf(tree).replace(b"%PDF-1.7", b"%PDF-2.0", 1)
    tree[0] = b"<< /Type /Catalog /Pages 2 0 R /AF [5 0 R] >>"
    cases["catalog-only.pdf"] = classic_pdf(tree).replace(b"%PDF-1.7", b"%PDF-2.0", 1)
    tree = tree_objects(xml)
    tree[3] = b"<< /Kids [4 0 R] >>"
    cases["name-tree-cycle.pdf"] = classic_pdf(tree)
    tree = tree_objects(xml)
    tree[11] = tree[11].replace(b"/Limits [(a-key)(a-key)]", b"/Limits [(a-key)(b-key)]")
    cases["wrong-name-limits.pdf"] = classic_pdf(tree)
    basic = initial_objects(xml)
    basic[6] = stream(base64.a85encode(zlib.compress(xml)) + b"~>",
                      b"/Type /EmbeddedFile /Subtype /text#2Fxml /Filter [/ASCII85Decode /FlateDecode]")
    cases["chained-payload.pdf"] = classic_pdf(basic.values())
    basic[6] = stream(b"\x00\x00\x80", b"/Type /EmbeddedFile /Filter /RunLengthDecode")
    cases["unsupported-payload.pdf"] = classic_pdf(basic.values())
    prior = classic_pdf(initial_objects(xml).values())
    pointer = int(prior.split(b"startxref\n")[-1].splitlines()[0])
    cycle = bytearray(prior)
    table(cycle, {0: (0, 0, 65535)}, 7, f"/Prev {len(cycle)}".encode())
    cases["revision-cycle.pdf"] = cycle
    for _ in range(64):
        pointer = table(prior, {0: (0, 0, 65535)}, 7, f"/Prev {pointer}".encode())
    cases["revision-limit.pdf"] = prior
    return cases
