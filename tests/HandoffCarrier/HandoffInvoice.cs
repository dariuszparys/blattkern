using Blattkern;

/// <summary>The two-page invoice carrier shared by the Raitung handoff check and the page-writing benchmark.</summary>
internal static class HandoffInvoice
{
    internal const double Width = 595.28, Height = 841.89, Left = 42, Right = 540; // A4 in points

    /// <summary>Draws the visible values of the EN 16931 invoice in pilot/fixtures/factur-x.xml on two pages.</summary>
    internal static byte[] CreatePages(ReadOnlySpan<byte> fontBytes)
    {
        var document = new PdfDocumentBuilder();
        var font = document.RegisterFont(fontBytes);
        DrawSellerPage(document.AddPage(Width, Height), font);
        var second = document.AddPage(Width, Height);
        second.DrawText(font, 16, "Invoice totals", Left, 790);
        second.DrawLine(Left, 778, Right, 778, 0.75);
        DrawTotals(document, second, font, 750);
        return document.Finish();
    }

    /// <summary>Draws the invoice number, parties, dates, VAT ID and IBAN.</summary>
    internal static void DrawSellerPage(PdfPageBuilder page, PdfFontHandle font)
    {
        page.DrawText(font, 16, "Rechnung RE-2026-0001", Left, 790);
        page.DrawLine(Left, 778, Right, 778, 0.75);
        page.DrawText(font, 11, "Muster Software GmbH an Beispiel AG", Left, 750);
        page.DrawText(font, 11, "Rechnungsdatum 03.12.2026", Left, 725);
        page.DrawText(font, 11, "Fällig am 02.01.2027", Left, 705);
        page.DrawText(font, 11, "USt-IdNr. DE123456789", Left, 685);
        page.DrawText(font, 11, "IBAN DE02120300000000202051", Left, 665);
    }

    /// <summary>Draws the net amount, VAT and gross total in three rows 25 pt apart, right-aligned at the margin.</summary>
    internal static void DrawTotals(PdfDocumentBuilder document, PdfPageBuilder page, PdfFontHandle font, double baseline)
    {
        DrawAmount("Net", "1.000,00 €", baseline);
        DrawAmount("VAT (19 %)", "190,00 €", baseline - 25);
        DrawAmount("Total", "1.190,00 €", baseline - 50);

        void DrawAmount(string label, string amount, double y)
        {
            const double size = 11;
            page.DrawText(font, size, label, Left, y);
            page.DrawText(font, size, amount, Right - document.MeasureText(font, size, amount).Advance, y);
        }
    }
}
