---
name: verify
description: "Check a change to Blattkern (the PDF library: reading and writing PDFs, attachments, page text, fonts, PDF/A) by running its CLI and API on real PDFs and trying to break them. Use before committing any change to Blattkern's src/, but not for docs or tests alone. Raitung has its own verify skill."
user-invocable: true
---

Run everything from the Blattkern repository root. This comes on top of the checks in `docs/DEVELOPMENT.md`: it
looks at what a caller gets, not at whether the checks pass.

1. Build: `dotnet build Blattkern.slnx -c Release`
2. Run the changed behaviour. For attachments, use the CLI, with a new output path each time:

   ```bash
   mkdir -p artifacts/verify   # ignored by git
   cli=src/Blattkern.Cli/bin/Release/net10.0/Blattkern.Cli
   $cli append fixtures/no-attachment.pdf flow.csv text/csv fixtures/report/flow.csv artifacts/verify/new.pdf
   $cli list --json artifacts/verify/new.pdf
   $cli extract artifacts/verify/new.pdf flow.csv | cmp - fixtures/report/flow.csv
   ```

   For anything the CLI doesn't expose, write a small program and run it with
   `dotnet run --no-cache artifacts/verify/check.cs`. Without `--no-cache`, `dotnet run` reuses the previous build of
   the program and misses your changes in `src/`.

   ```csharp
   #:project ../../src/Blattkern/Blattkern.csproj
   using Blattkern;

   var document = new PdfDocumentBuilder();
   var font = document.RegisterFont(File.ReadAllBytes("fixtures/fonts/Lato-Regular.ttf"));
   document.AddPage(595, 842).DrawText(font, 16, "Prüfung 1.000 L/min", x: 48, baselineY: 790);
   File.WriteAllBytes("artifacts/verify/pages.pdf", document.Finish());
   ```

3. Try to break the change. Pick the cases that fit it:
   - PDFs from other producers (`fixtures/corpus/files/`) and the odd structures in `fixtures/reader/`
   - truncated, cyclic, over-limit or encrypted input: expect a `PdfException` with the documented code, never a
     crash, a hang or a silently wrong result
   - no attachments, an empty file, duplicate names, umlauts in names, a second append to the CLI's own output
   - the same call twice: the bytes must be identical, and an append must keep the original bytes as its prefix
4. Let other tools judge the output, because Blattkern's reader and writer can share a bug:
   - Structure: `qpdf --check artifacts/verify/new.pdf` and `qpdf --list-attachments artifacts/verify/new.pdf`
   - Text and pages: `pdftotext artifacts/verify/pages.pdf -` and
     `pdftoppm -r 80 -png artifacts/verify/pages.pdf artifacts/verify/page`, then open the PNGs and look at them.
   - PDF/A and the full report workflow (Docker): `python3 tests/report_conformance.py artifacts/report-checks`
   - Carrier repairs (Docker): `python3 tests/repair_conformance.py artifacts/repair-checks`
5. Say what you ran and what it showed, including what you could not run and why. If something didn't build or
   start, give the error. Turn each bug you found into a check with a synthetic fixture.

A Claude Code cloud session may already have the tools from its environment's setup script. Install them if
`dotnet` or `qpdf` is missing, and start Docker in every session:

```bash
{ command -v dotnet && command -v qpdf; } || {
  apt-get update && apt-get install -y --no-install-recommends dotnet-sdk-10.0 qpdf
}
(dockerd > /tmp/dockerd.log 2>&1 &)
```

`tests/repair_conformance.py` stops there at the font comparison, because the preinstalled Poppler ignores the font
configuration of the check. Report it as not run and leave it to CI.
