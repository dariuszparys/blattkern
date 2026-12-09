using Blattkern;

internal static class TextDrawingFixture
{
    internal static byte[] Create(string fixturesDirectory)
    {
        var document = new PdfDocumentBuilder();
        var font = document.RegisterFont(File.ReadAllBytes(Path.Combine(fixturesDirectory, "fonts", "Lato-Regular.ttf")));
        var first = document.AddPage(595.28, 841.89);
        first.DrawText(font, 16, @"Rechnung für Müller, Bäcker & Söhne (ß) \ #1", 42, 790);
        var second = document.AddPage(595.28, 841.89);
        first.DrawLine(42, 770, 540, 770, 1);
        first.DrawText(font, 11, "Wi  \u00a0iW", 42, 750);

        const double right = 540;
        const string tax = "9,00\u00a0€";
        second.DrawText(font, 11, "Tax", 42, 775);
        second.DrawText(font, 11, tax, right - document.MeasureText(font, 11, tax).Advance, 775);
        const string amount = "1.234,56\u00a0€";
        second.DrawText(font, 11, "Total", 42, 735);
        second.DrawText(font, 11, amount, right - document.MeasureText(font, 11, amount).Advance, 735);
        string longRun = string.Concat(Enumerable.Repeat("Wi", 512));
        const double size = 0.75;
        second.DrawText(font, size, longRun, right - document.MeasureText(font, size, longRun).Advance, 650.25);
        return document.Finish();
    }
}
