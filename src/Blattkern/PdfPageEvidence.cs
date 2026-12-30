namespace Blattkern;

/// <summary>A point measured in PDF points in displayed page coordinates.</summary>
public readonly record struct PdfPagePoint(double X, double Y);

/// <summary>A rectangle in displayed page coordinates, after crop-box translation and page rotation.</summary>
public readonly record struct PdfPageBounds(double Left, double Bottom, double Right, double Top);

/// <summary>Orientation of the baseline in displayed page coordinates.</summary>
public enum PdfGlyphOrientation { Horizontal, Rotate90, Rotate180, Rotate270, Other }

/// <summary>The PDF text rendering modes (the operand of Tr).</summary>
public enum PdfTextRenderingMode { Fill, Stroke, FillStroke, Neither, FillClip, StrokeClip, FillStrokeClip, NeitherClip }

/// <summary>A glyph in painting order. Unicode can contain several characters, for instance a ligature,
/// or be empty for an explicit empty ToUnicode mapping. Both retain their position and advance.</summary>
public readonly record struct PdfPageGlyph(string Unicode, PdfPagePoint Start, PdfPagePoint End, double PointSize,
    PdfTextRenderingMode RenderingMode, PdfGlyphOrientation Orientation, int Sequence)
{
    /// <summary>True for an explicit mapping, including an empty one.
    /// False when the reader substitutes U+FFFD for a missing or invalid mapping.</summary>
    public bool HasUnicodeMapping { get; init; } = true;
}

/// <summary>Owned page evidence. Check Error before using the page. A failed page has a diagnostic,
/// default geometry, an empty glyph list and an image count of zero.</summary>
public sealed record PdfPageEvidence(int Number, PdfPageBounds CropBox, int Rotation, IReadOnlyList<PdfPageGlyph> Glyphs,
    int ImageCount, PdfErrorCode? Error, string? ErrorMessage = null)
{
    /// <summary>True if any returned glyph lacks a usable Unicode mapping. Check Error first,
    /// since a failed page returns no glyphs.</summary>
    public bool HasUnresolvedGlyphs => Glyphs.Any(glyph => !glyph.HasUnicodeMapping);
}

public sealed partial class PdfDocument
{
    /// <summary>Reads page evidence with strict ToUnicode validation.</summary>
    public IReadOnlyList<PdfPageEvidence> ReadPageEvidence(CancellationToken cancellationToken) =>
        ReadPageEvidence(cancellationToken, allowInvalidToUnicodeText: false);

    /// <summary>Reads glyphs and image occurrences in painting order without rasterizing images or performing OCR.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="allowInvalidToUnicodeText">Keep glyphs with invalid UTF-16 surrogate sequences as
    /// U+FFFD with HasUnicodeMapping set to false. Check PdfPageEvidence.HasUnresolvedGlyphs before
    /// relying on the text. By default even an unused invalid destination fails the page.</param>
    /// <remarks>Page properties inherit through literal and indirect nulls. A supplied rotation must be an
    /// integer multiple of 90 and page resources must be a dictionary. Invalid values produce a MalformedPdf
    /// diagnostic on the affected page, even when it uses no named resources.</remarks>
    public IReadOnlyList<PdfPageEvidence> ReadPageEvidence(CancellationToken cancellationToken = default,
        bool allowInvalidToUnicodeText = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (index.Security is { AllowsExtraction: false })
            throw new PdfException(PdfErrorCode.ProtectedDocument, "The document does not permit copying its text.")
            {
                ProtectionReason = PdfProtectionReason.ExtractionNotPermitted
            };
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = CreateSyntax(cancellationToken);
        return new PdfPageInterpreter(index, syntax, allowInvalidToUnicodeText).Read(index.Root);
    }
}

// Row-vector convention: p * local * parent. Keep the text and line matrices out of the q/Q stack.
internal readonly record struct PdfTextMatrix(double A, double B, double C, double D, double E, double F)
{
    public static PdfTextMatrix Identity => new(1, 0, 0, 1, 0, 0);
    public PdfPagePoint Point(double x, double y) => new(A * x + C * y + E, B * x + D * y + F);
    public PdfTextMatrix Translate(double x, double y) => this with { E = E + A * x + C * y, F = F + B * x + D * y };
    public PdfTextMatrix Then(PdfTextMatrix m) => new(A * m.A + B * m.C, A * m.B + B * m.D, C * m.A + D * m.C, C * m.B + D * m.D,
        E * m.A + F * m.C + m.E, E * m.B + F * m.D + m.F);
}
