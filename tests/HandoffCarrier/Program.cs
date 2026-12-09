using Blattkern;

if (args is not [var fontPath, var outputPath])
    throw new ArgumentException("Supply the fixture TrueType font and the output PDF path.");

// These visible values correspond to the EN 16931 invoice in pilot/fixtures/factur-x.xml.
var document = new PdfDocumentBuilder();
var font = document.RegisterFont(File.ReadAllBytes(fontPath));
const double width = 595.28, height = 841.89, left = 42, right = 540;
var first = document.AddPage(width, height);
first.DrawText(font, 16, "Rechnung RE-2026-0001", left, 790);
first.DrawLine(left, 778, right, 778, 0.75);
first.DrawText(font, 11, "Muster Software GmbH an Beispiel AG", left, 750);
first.DrawText(font, 11, "Rechnungsdatum 03.12.2026", left, 725);
first.DrawText(font, 11, "Fällig am 02.01.2027", left, 705);
first.DrawText(font, 11, "USt-IdNr. DE123456789", left, 685);
first.DrawText(font, 11, "IBAN DE02120300000000202051", left, 665);

var second = document.AddPage(width, height);
second.DrawText(font, 16, "Invoice totals", left, 790);
second.DrawLine(left, 778, right, 778, 0.75);
DrawAmount("Net", "1.000,00\u00A0€", 750);
DrawAmount("VAT (19 %)", "190,00\u00A0€", 725);
DrawAmount("Total", "1.190,00\u00A0€", 700);
File.WriteAllBytes(outputPath, document.Finish());

void DrawAmount(string label, string amount, double baseline)
{
    const double size = 11;
    second.DrawText(font, size, label, left, baseline);
    second.DrawText(font, size, amount, right - document.MeasureText(font, size, amount).Advance, baseline);
}
