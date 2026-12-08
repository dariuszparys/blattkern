# Benchmark corpus

The nine fixtures each contribute one extraction result to the comparison. The manifest pins the PDF and extracted invoice by byte length and SHA-256. It also records the page count, invoice name and association, attachment count, expected display names in Blattkern discovery order and operations per sample. The four names in the tree case identify four Filespecs, including two distinct attachments called `duplicate.xml`. [Frozen manifest](manifest.json)

From the repository root, prepare the inputs with Python 3.9 or later.

```sh
python3 benchmarks/corpus/prepare.py --output-dir artifacts/benchmarks/corpus
```

Preparation verifies the source XML and PDF bytes against the checked-in manifest before placing the PDFs and an identical manifest in the output directory. Its manifest SHA-256 is `d97bf4b50b47c0bd6189abfb337855f5b4d49cc8d1bbdaab92dc8c70708af871`. Input generation and integrity checks run outside the timed workloads.

| Fixture | Reason for inclusion |
| --- | --- |
| `classic` | Small classic table with one direct, unfiltered invoice stream. This also anchors the original Raitung measurement. |
| `predictor` | Flate xref stream with PNG predictor 15 cycling through all five row filters. |
| `object-stream` | A compressed Filespec and an indirect embedded-stream length in the same object stream. |
| `hybrid` | A classic table uses its companion xref stream for the current Filespec and payload length. |
| `mixed-revisions` | Three revisions alternate table and stream xrefs. The earlier revisions contain different invoice bytes. |
| `tree-af` | Nested name tree, aliases, a repeated association, duplicate display names and a catalog-only Unicode attachment. The invoice is discoverable through both registrations. |
| `pilot` | The externally validated PDF/A-3b invoice with an embedded EN 16931 XML document, fonts, XMP and output intent. [Pilot evidence](../../pilot/README.md) |
| `many-pages` | A balanced page tree holds 1,024 separate numbered pages and content streams. The embedded invoice has the same 4,963 bytes as the pilot, isolating the page-count change from payload growth. |
| `near-limit` | A 62,913,801-byte CII invoice exercises approximately 94% of the 64 MiB decoded stream limit and uses one operation per sample. It has 52,425 line items with distinct line IDs, service descriptions and reconciled VAT and payable totals. |

The reader test corpus covers further predictor values, hybrid variants, malformed inputs and limits. Here each small structural case exercises a different lookup path. The first six reuse the same 458-byte synthetic XML so structural differences dominate. The two generated PDFs contain uncompressed XML and use explicit LF line endings and deterministic object numbering. Only the small source inputs and generation recipe are stored in Git. [Reader fixture generator](../../fixtures/reader_cases.py) · [Benchmark generator](prepare.py)

The page and payload scale cases use the pilot’s invoice XML and its licensing terms. The near-limit case repeats the pilot’s billed service line and updates the header totals. Its extracted XML was validated against the pinned Factur-X EN 16931 XSD. Only the pilot has the complete PDF/A and invoice business-rule validation reports. [Original XML](../../pilot/fixtures/factur-x.xml) · [License and provenance](../../pilot/README.md#fixture-provenance)
