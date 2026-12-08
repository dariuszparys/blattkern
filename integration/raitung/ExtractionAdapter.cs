using Blattkern;

namespace Raitung.Pdf.Internal;

/// <summary>Raitung chooses the invoice. Blattkern opens, enumerates and decodes the PDF.</summary>
internal static class ExtractionAdapter
{
    internal static EmbeddedInvoice? Extract(PdfDocument document)
    {
        var matches = from file in document.ListFileSpecifications()
                      let associated = file.Sources.HasFlag(PdfAttachmentSources.CatalogAf)
                      from key in file.NameTreeKeys.DefaultIfEmpty()
                      from name in new[] { key?.Text, file.UnicodeFileName, file.FileName }.OfType<string>()
                      let rank = Attachments.InvoiceNameRank(name)
                      where rank >= 0
                      orderby rank, associated descending, key?.Position ?? int.MaxValue
                      select new { file, name, associated };

        var best = matches.FirstOrDefault();
        return best is null || document.ReadEmbeddedFile(best.file.Handle) is not { } bytes ? null : new EmbeddedInvoice
        {
            FileName = best.name,
            Xml = bytes,
            Relationship = Enum.TryParse<AttachmentRelationship>(best.file.Relationship, out var value) ? value : null,
            IsAssociatedFile = best.associated,
        };
    }

    internal static EmbeddedInvoice? Extract(byte[] bytes)
    {
        try
        {
            using var document = PdfDocument.OpenReadOnlyWithEmptyPassword(bytes);
            return Extract(document);
        }
        catch (PdfException exception)
        {
            throw Failure(exception);
        }
    }

    internal static HybridPdfException Failure(PdfException exception) => new(
        [exception.Code == PdfErrorCode.ProtectedDocument
            ? new PdfProblem(PdfProblemKind.Encrypted, "The PDF is encrypted and needs a password to open.")
            : new PdfProblem(PdfProblemKind.Unreadable, $"The PDF cannot be read ({exception.Code}): {exception.Message}")],
        exception);
}
