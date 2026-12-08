"""Install the selected backend into a disposable checkout of the pinned Raitung source."""
import argparse
import base64
import hashlib
from pathlib import Path
import shutil
import subprocess
import xml.etree.ElementTree as ET
import zipfile

PIN = "57fa70272d86f19f01b3017396a59ae2e59af3d8"
HERE = Path(__file__).resolve().parent


def install(checkout, package, stage):
    def git(*args):
        return subprocess.check_output(["git", "-C", checkout, *args])
    if git("rev-parse", "HEAD").decode().strip() != PIN:
        raise ValueError(f"Consumer checkout must be at {PIN}")

    marker = checkout / ".blattkern-integration"
    if marker.exists():
        if marker.read_text() != stage:
            raise ValueError("Use a fresh disposable checkout when switching integration stages.")
    else:
        if git("status", "--porcelain", "--untracked-files=no").strip():
            raise ValueError("Start with a clean disposable checkout.")
        marker.write_text(stage)

    def original(path):
        return git("show", f"HEAD:{path}").decode()

    def replace_once(source, before, after):
        if source.count(before) != 1:
            raise ValueError(f"Expected one occurrence of {before!r}")
        return source.replace(before, after)

    pdf = checkout / "src/Raitung.Pdf"
    with zipfile.ZipFile(package) as archive:
        version = ET.fromstring(archive.read("Blattkern.nuspec")).findtext(".//{*}version")
    package_props = "Directory.Packages.props"
    (checkout / package_props).write_text(replace_once(original(package_props), '    <PackageVersion Include="PdfPig"',
        f'    <PackageVersion Include="Blattkern" Version="[{version}]" />\n    <PackageVersion Include="PdfPig"'))
    project = "src/Raitung.Pdf/Raitung.Pdf.csproj"
    (checkout / project).write_text(replace_once(original(project), '<PackageReference Include="PdfPig" />',
        '<PackageReference Include="Blattkern" />\n    <PackageReference Include="PdfPig" />'))
    hybrid = original("src/Raitung.Pdf/HybridPdf.cs")
    hybrid = replace_once(hybrid, "using var opened = Carrier.Open(pdf);\n        return Extract(opened);",
                          "return ExtractionAdapter.Extract(pdf);")
    if stage == "full":
        project_text = (checkout / project).read_text().replace('    <PackageReference Include="PdfPig" />\n', '')
        (checkout / project).write_text(project_text)
        for name in ("Raitung.Pdf.Tests", "Raitung.Validation.Pdf.Tests"):
            tests = f"tests/{name}/{name}.csproj"
            (checkout / tests).write_text(replace_once(original(tests), '<PackageReference Include="xunit.v3" />',
                '<PackageReference Include="xunit.v3" />\n    <PackageReference Include="PdfPig" />'))
        # Ship the input as a sample resource. The published AOT application then has no fixture-generator dependency.
        sample_source = "samples/Raitung.Samples.Aot/Program.cs"
        sample = original(sample_source).replace("using UglyToad.PdfPig.Core;\nusing UglyToad.PdfPig.Writer;\n", "")
        a = sample.index("    var builder = new PdfDocumentBuilder();")
        sample = sample[:a] + """    using var stream = typeof(Program).Assembly.GetManifestResourceStream("carrier.pdf")!;
    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    return buffer.ToArray();
}
"""
        (checkout / sample_source).write_text(sample)
        sample_project = "samples/Raitung.Samples.Aot/Raitung.Samples.Aot.csproj"
        (checkout / sample_project).write_text(replace_once(original(sample_project), "</Project>",
            '<ItemGroup><EmbeddedResource Include="carrier.pdf" LogicalName="carrier.pdf" /></ItemGroup>\n</Project>'))
        shutil.copyfile(HERE.parent / "fixtures/no-attachment.pdf", checkout / sample_source.replace("Program.cs", "carrier.pdf"))
        check = hybrid.index('        try', hybrid.index('public static ValueList<PdfProblem> Check'))
        end = hybrid.index('\n    }', check)
        hybrid = hybrid[:check] + '        return [.. PreflightAdapter.Check(carrier)];' + hybrid[end:]
        hybrid = replace_once(hybrid,
            'using var opened = Carrier.Open(pdf);\n        return ConsistencyCheck.Run(Extract(opened), () => PageTextReader.Read(opened));',
            """try
        {
            using var opened = Blattkern.PdfDocument.OpenReadOnlyWithEmptyPassword(pdf);
            return ConsistencyCheck.Run(ExtractionAdapter.Extract(opened), () => PageTextReader.Read(opened));
        }
        catch (Blattkern.PdfException exception)
        {
            throw ExtractionAdapter.Failure(exception);
        }""")
        a = hybrid.index("    private static EmbeddedInvoice? Extract(Carrier")
        b = hybrid.index("    /// <summary>", a)
        hybrid = hybrid[:a] + hybrid[b:]
        a = hybrid.index("        using var opened = Carrier.Open(carrier);")
        b = hybrid.index("\n    }", a)
        hybrid = hybrid[:a] + """        if (checkCarrier)
        {
            var problems = Check(carrier);
            if (problems.Count != 0)
            {
                throw new HybridPdfException(problems);
            }
        }

        try
        {
            return WriterAdapter.Write(carrier, invoiceXml, settings);
        }
        catch (Blattkern.PdfException exception)
        {
            throw new HybridPdfException([new PdfProblem(PdfProblemKind.Unreadable,
                $"The PDF cannot be updated ({exception.Code}): {exception.Message}")], exception);
        }""" + hybrid[b:]
        # Blattkern reports signed carriers as a finding, and the adapter maps finding kinds by name.
        # Raitung's own switch to Blattkern adds the same public member.
        kinds = "src/Raitung.Pdf/PdfProblemKind.cs"
        (checkout / kinds).write_text(replace_once(original(kinds), "    UnsupportedAttachment,\n}", """    UnsupportedAttachment,

    /// <summary>
    /// The PDF has a certification signature, a document timestamp or a signed signature field in any revision, or its
    /// signature status cannot be established. An appended update would alter a signed document, so it is refused.
    /// </summary>
    DigitallySigned,
}"""))
        for name in ("Carrier", "ContentCheck", "HybridWriter", "LastSection", "PdfObjects", "PdfUpdate", "Preflight"):
            (pdf / f"Internal/{name}.cs").unlink(missing_ok=True)
        for name in ("PreflightAdapter", "WriterAdapter", "PageTextReader"):
            shutil.copyfile(HERE / f"raitung/{name}.cs", pdf / f"Internal/{name}.cs")
        # Keep the consumer's historical filename ranking verbatim.
        source = original("src/Raitung.Pdf/Internal/Attachments.cs")
        a = source.index("internal static class Attachments")
        b = source.index("    /// <summary>All embedded files", a)
        (pdf / "Internal/Attachments.cs").write_text("namespace Raitung.Pdf.Internal;\n\n" + source[a:b].rstrip() + "\n}\n")
        test_source = "tests/Raitung.Pdf.Tests/PageTextTests.cs"
        (checkout / test_source).write_text(original(test_source))
        subprocess.run(["git", "-C", checkout, "apply", HERE / "raitung/page-tests.patch"], check=True)
        for test in sorted((HERE / "raitung-tests").glob("*.cs")):
            shutil.copyfile(test, checkout / "tests/Raitung.Pdf.Tests" / test.name)
        shutil.copyfile(HERE / "raitung/PdfStreamInput.cs", pdf / "Internal/PdfStreamInput.cs")
        hybrid = replace_once(hybrid, "ReadAll(carrier), ReadAll(invoiceXml)",
            "PdfStreamInput.Read(carrier, PdfStreamInput.MaximumPdfBytes), PdfStreamInput.Read(invoiceXml, PdfStreamInput.MaximumAttachmentBytes)")
        hybrid = hybrid.replace("ReadAll(pdf)", "PdfStreamInput.Read(pdf, PdfStreamInput.MaximumPdfBytes)")
        hybrid = hybrid[:hybrid.index("    private static byte[] ReadAll(Stream stream)")].rstrip() + "\n}\n"
        validation_project = "src/Raitung.Validation.Pdf/Raitung.Validation.Pdf.csproj"
        (checkout / validation_project).write_text(replace_once(original(validation_project), "</Project>",
            '<ItemGroup><Compile Include="../Raitung.Pdf/Internal/PdfStreamInput.cs" Link="Internal/PdfStreamInput.cs" /></ItemGroup>\n</Project>'))
        validation = "src/Raitung.Validation.Pdf/InvoiceValidatorPdfExtensions.cs"
        source = original(validation)
        a = source.index("        using var buffer = new MemoryStream();")
        b = source.index("\n    }", a)
        (checkout / validation).write_text("using Raitung.Pdf.Internal;\n" + source[:a] + """        try
        {
            return validator.ValidatePdf(PdfStreamInput.Read(pdf, PdfStreamInput.MaximumPdfBytes, preserveMemoryPosition: false));
        }
        catch (HybridPdfException exception)
        {
            return FormatFailure($"The PDF cannot be read: {exception.Message}");
        }""" + source[b:])
        # Keep every original packaging assertion, changing the expected exact PDF backend dependency.
        test_packages = "eng/test_packages.py"
        (checkout / test_packages).write_text(original(test_packages).replace("PdfPig", "Blattkern").replace("pdfpig", "blattkern"))
    (pdf / "HybridPdf.cs").write_text(hybrid)
    shutil.copyfile(HERE / "raitung/ExtractionAdapter.cs", pdf / "Internal/ExtractionAdapter.cs")

    # A unique cache per archive prevents a stale package with the same local build version being restored.
    digest = hashlib.sha256(package.read_bytes()).hexdigest()
    config = ET.Element("configuration")
    sources = ET.SubElement(config, "packageSources")
    ET.SubElement(sources, "clear")
    cache = Path.home() / ".nuget/packages"
    feeds = [("candidate", str(package.parent)), ("nuget.org", "https://api.nuget.org/v3/index.json")]
    if cache.is_dir():
        feeds.insert(1, ("cache", str(cache)))
    for key, path in feeds:
        ET.SubElement(sources, "add", key=key, value=path)
    mapping = ET.SubElement(config, "packageSourceMapping")
    for key, _ in feeds:
        pattern = "Blattkern" if key == "candidate" else "*"
        ET.SubElement(ET.SubElement(mapping, "packageSource", key=key), "package", pattern=pattern)
    ET.SubElement(ET.SubElement(config, "config"), "add", key="globalPackagesFolder",
                  value=str(checkout / ".packages" / digest))
    ET.ElementTree(config).write(checkout / "NuGet.Config", encoding="utf-8", xml_declaration=True)
    (checkout / ".candidate-archive.sha512").write_text(base64.b64encode(hashlib.sha512(package.read_bytes()).digest()).decode())
    print(f"{stage} {version} sha256={digest}")


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("checkout", type=Path)
    p.add_argument("package", type=Path)
    p.add_argument("--stage", choices=["extract", "full"], default="full")
    args = p.parse_args()
    install(args.checkout.resolve(), args.package.resolve(), args.stage)
