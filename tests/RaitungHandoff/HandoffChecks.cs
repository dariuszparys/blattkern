using Blattkern;
using Raitung.Pdf;

/// <summary>Checks shared by the released Raitung handoff and the page-writing benchmark.</summary>
internal static class HandoffChecks
{
    /// <summary>The invoice terms Raitung must find in the visible text for pilot/fixtures/factur-x.xml.</summary>
    internal static readonly string[] SellerTerms = ["BT-1", "BT-2", "BT-9", "BT-31", "BT-84"];
    internal static readonly string[] TotalTerms = ["BT-109", "BT-110", "BT-112"];

    /// <summary>Requires an ordinary carrier that passes Raitung's preflight, with readable pages and no attachment.</summary>
    internal static void RequireCarrier(byte[] carrier, int pageCount)
    {
        var problems = HybridPdf.Check(carrier);
        if (problems.Count != 0)
            throw new InvalidDataException($"Raitung rejected the carrier: {string.Join(", ", problems)}");
        using var document = PdfDocument.Open(carrier);
        var pages = document.ReadPageEvidence();
        if (pages.Count != pageCount)
            throw new InvalidDataException($"Expected {pageCount} carrier pages, found {pages.Count}.");
        foreach (var page in pages)
        {
            if (page.Error is not null)
                throw new InvalidDataException($"Could not read carrier page {page.Number}: {page.ErrorMessage}");
        }
        if (document.ListAttachments().Count != 0)
            throw new InvalidDataException("The ordinary carrier already has an attachment.");
    }

    /// <summary>Requires the exact XML as the associated invoice and every expected term in the text of its page.</summary>
    internal static (EmbeddedInvoice Extracted, PdfConsistencyReport Consistency) RequireInvoice(
        byte[] hybrid, ReadOnlySpan<byte> xml, int sellerPage, int totalsPage)
    {
        var extracted = HybridPdf.Extract(hybrid);
        if (extracted is not { IsAssociatedFile: true, FileName: "factur-x.xml", Relationship: AttachmentRelationship.Alternative }
            || !extracted.Xml.Span.SequenceEqual(xml))
            throw new InvalidDataException("The associated invoice attachment differs from the original CII fixture.");

        var expectedPages = new Dictionary<string, int>();
        foreach (var term in SellerTerms) expectedPages[term] = sellerPage;
        foreach (var term in TotalTerms) expectedPages[term] = totalsPage;
        var consistency = HybridPdf.CheckConsistency(hybrid);
        foreach (var check in consistency.Checks)
        {
            if (!expectedPages.Remove(check.Term, out int page))
                throw new InvalidDataException($"Unexpected visible-field check for {check.Term}.");
            if (check.Outcome != PdfConsistencyOutcome.Found)
                throw new InvalidDataException($"{check.Term} ({check.XmlValue}): {check.Outcome}. {check.Message}");
            if (check.Page != page)
                throw new InvalidDataException($"{check.Term} ({check.XmlValue}) expected on page {page}, found on page {check.Page}.");
        }
        if (!consistency.IsConsistent || expectedPages.Count != 0)
            throw new InvalidDataException($"Visible comparison {consistency.Status}. Missing checks: {string.Join(", ", expectedPages.Keys)}.");
        return (extracted, consistency);
    }
}
