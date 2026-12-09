using System.Text;

namespace Blattkern;

/// <summary>A static TrueType font registered with one document builder.</summary>
public sealed class PdfFontHandle
{
    private const int MaxRunScalars = 4096;
    internal TrueTypeFont Font { get; }

    internal PdfFontHandle(TrueTypeFont font) => Font = font;

    // Both measurement and the PDF's /W array use these thousandths of an em.
    internal decimal Width(ushort glyph) =>
        decimal.Round(1000m * Font.AdvanceWidth(glyph) / Font.UnitsPerEm, 6, MidpointRounding.ToEven);

    internal PdfTextMetrics Measure(decimal pointSize, string text)
    {
        decimal widthSum = 0;
        int index = 0;
        for (int count = 0; index < text.Length; count++)
            widthSum += Width(ReadGlyph(text, ref index, count));
        return new PdfTextMetrics(
            (double)decimal.Round(widthSum * pointSize / 1000m, 6, MidpointRounding.ToEven),
            (double)decimal.Round(Font.Ascent * pointSize / Font.UnitsPerEm, 6, MidpointRounding.ToEven),
            (double)decimal.Round(Font.Descent * pointSize / Font.UnitsPerEm, 6, MidpointRounding.ToEven));
    }

    internal int ValidateRun(string text)
    {
        int count = 0;
        int index = 0;
        while (index < text.Length)
            ReadGlyph(text, ref index, count++);
        return count;
    }

    private ushort ReadGlyph(string text, ref int index, int count)
    {
        if (count == MaxRunScalars)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"A text run can contain at most {MaxRunScalars} Unicode scalars.");
        if (!Rune.TryGetRuneAt(text, index, out Rune rune))
            throw new PdfTextException(PdfTextError.MalformedUtf16, index, text[index]);
        if (!SupportsScalar(rune.Value))
            throw new PdfTextException(PdfTextError.UnsupportedScalar, index, rune.Value);
        ushort glyph = Font.GlyphId(rune.Value);
        if (glyph == 0)
            throw new PdfTextException(PdfTextError.MissingGlyph, index, rune.Value);
        index += rune.Utf16SequenceLength;
        return glyph;
    }

    private static bool SupportsScalar(int scalar) => scalar is
        (>= 0x0020 and <= 0x007E) or (>= 0x00A0 and <= 0x00AC) or (>= 0x00AE and <= 0x00FF) or
        0x1E9E or (>= 0x2013 and <= 0x2014) or (>= 0x2018 and <= 0x201A) or
        (>= 0x201C and <= 0x201E) or 0x2026 or 0x20AC;
}

/// <summary>Horizontal baseline displacement and signed vertical metrics in PDF points.</summary>
public readonly record struct PdfTextMetrics(double Advance, double Ascent, double Descent);

/// <summary>The reason a text run could not be measured or drawn.</summary>
public enum PdfTextError { UnsupportedScalar, MissingGlyph, MalformedUtf16 }

/// <summary>Identifies the first invalid scalar or malformed UTF-16 code unit in a text run.</summary>
public sealed class PdfTextException : ArgumentException
{
    internal PdfTextException(PdfTextError reason, int utf16Index, int value)
        : base(reason switch
        {
            PdfTextError.MalformedUtf16 => $"Unpaired surrogate 0x{value:X4} at UTF-16 index {utf16Index}.",
            PdfTextError.MissingGlyph => $"The font has no glyph for U+{value:X4} at UTF-16 index {utf16Index}.",
            _ => $"Unsupported Unicode scalar U+{value:X4} at UTF-16 index {utf16Index}."
        }, "text")
    {
        Reason = reason;
        Utf16Index = utf16Index;
        Value = value;
    }

    public PdfTextError Reason { get; }
    public int Utf16Index { get; }
    public int Value { get; }
}
