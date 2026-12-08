using Blattkern;

namespace Raitung.Pdf.Internal;

/// <summary>Combines Blattkern's PDF/A carrier findings with Raitung's invoice name and XMP checks.</summary>
internal static class PreflightAdapter
{
    private static readonly FacturXMetadata s_probe = new("INVOICE", "factur-x.xml", "1.0", "EN 16931");

    internal static List<PdfProblem> Check(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        try
        {
            using var document = PdfDocument.OpenReadOnlyWithEmptyPassword(bytes);
            return Check(document);
        }
        catch (PdfException exception)
        {
            return [Problem(exception)];
        }
    }

    internal static List<PdfProblem> Check(PdfDocument document)
    {
        var problems = new List<PdfProblem>();
        if (document.IsEncrypted)
        {
            problems.Add(new PdfProblem(PdfProblemKind.Encrypted, "The PDF is encrypted; PDF/A forbids encryption."));
        }

        try
        {
            Inspect(document, problems);
        }
        catch (PdfException exception)
        {
            problems.Add(Problem(exception));
        }

        return problems;
    }

    private static void Inspect(PdfDocument document, List<PdfProblem> problems)
    {
        var inspection = document.InspectPdfA3Carrier();
        if (!inspection.HasPdfA3Header)
        {
            problems.Add(new PdfProblem(PdfProblemKind.UnsupportedHeader,
                $"The file header '{inspection.Header}' is not %PDF-1.0 to %PDF-1.7 followed by a comment of four binary bytes, as PDF/A-3 requires."));
        }

        var placements = from file in document.ListFileSpecifications()
                         from key in file.NameTreeKeys.DefaultIfEmpty()
                         orderby key?.Position ?? int.MaxValue
                         select new { File = file, Key = key?.Text };
        foreach (var placement in placements)
        {
            var names = new[] { placement.Key, placement.File.UnicodeFileName, placement.File.FileName };
            if (names.FirstOrDefault(name => name is not null && Attachments.InvoiceNameRank(name) >= 0) is { } name)
            {
                problems.Add(new PdfProblem(PdfProblemKind.AlreadyHybridInvoice,
                    $"The PDF already has an invoice attachment '{name}'."));
            }
        }

        CheckXmp(document, problems);
        // Each finding kind other than Encrypted has a PdfProblemKind of the same name, including DigitallySigned.
        foreach (var finding in inspection.Findings)
        {
            if (finding.Kind != PdfA3FindingKind.Encrypted)
            {
                problems.Add(new PdfProblem(Enum.Parse<PdfProblemKind>(finding.Kind.ToString()), finding.Message));
            }
        }
    }

    private static PdfProblem Problem(PdfException exception)
    {
        if (exception.IsInvalidFinalCrossReference)
        {
            return new PdfProblem(PdfProblemKind.Damaged,
                "The cross-reference section the file's last startxref points to could not be read; the parser had to search the file.");
        }

        return exception.Code == PdfErrorCode.ProtectedDocument
            ? new PdfProblem(PdfProblemKind.Encrypted, "The PDF is encrypted and needs a password to open.")
            : new PdfProblem(PdfProblemKind.Unreadable, $"The PDF cannot be read ({exception.Code}): {exception.Message}");
    }

    private static void CheckXmp(PdfDocument document, List<PdfProblem> problems)
    {
        using var buffer = new MemoryStream();
        byte[]? merged;
        try
        {
            if (!document.TryCopyCatalogXmpTo(buffer))
            {
                return;
            }

            merged = XmpPacket.Merge(buffer.ToArray(), s_probe);
        }
        catch (PdfException exception) when (exception.Code is PdfErrorCode.MalformedPdf or PdfErrorCode.UnsupportedFeature)
        {
            merged = null;
        }

        if (merged is null)
        {
            problems.Add(new PdfProblem(PdfProblemKind.InvalidMetadata,
                "The document's XMP metadata cannot be decoded or is not an XMP packet with rdf:RDF, so it cannot be merged."));
            return;
        }

        foreach (var ns in XmpPacket.UndefinedNamespaces(merged))
        {
            problems.Add(new PdfProblem(PdfProblemKind.UndefinedMetadataProperty,
                $"The document's XMP metadata has properties in the namespace '{ns}', which no extension schema describes."));
        }
    }
}
