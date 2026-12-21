namespace Blattkern;

/// <summary>Changes to apply in an incremental revision.</summary>
[Flags]
public enum PdfCarrierRepairs
{
    None = 0,
    ImageInterpolation = 1,
    AnnotationPrintFlag = 2,
    Actions = 4,
    EmbedTrueTypeFonts = 8,
    /// <summary>Permits EmbedTrueTypeFonts to replace widths that disagree with the supplied program and to
    /// rewrite the content streams that draw with the font, so that every glyph keeps its origin.
    /// Requires EmbedTrueTypeFonts.</summary>
    CorrectTrueTypeWidths = 16,
}

/// <summary>Opt-in changes for a carrier that will receive an archival attachment.</summary>
public sealed record PdfCarrierRepairOptions
{
    public PdfCarrierRepairs Repairs { get; init; }

    /// <summary>Supplies a full static TrueType program by its PDF BaseFont name, or null if unavailable.</summary>
    public Func<string, ReadOnlyMemory<byte>?>? FontResolver { get; init; }
}

/// <summary>An updated indirect object. Page is the first observed one-based page, when known.</summary>
public sealed record PdfAppliedRepair(PdfCarrierRepairs Kind, int ObjectNumber, int Generation, int? Page);

/// <summary>Carrier bytes and the preflight of the effective revision, including remaining problems.</summary>
public sealed record PdfCarrierRepairResult(ReadOnlyMemory<byte> Pdf, IReadOnlyList<PdfAppliedRepair> AppliedRepairs,
    PdfA3Inspection Inspection)
{
    public IReadOnlyList<PdfFontEmbeddingResult> Fonts { get; init; } = [];
}

public enum PdfFontEmbeddingStatus
{
    Embedded, Unavailable, EmbeddingForbidden, UnsupportedFont, IncompatibleMapping, IncompatibleMetrics,
    /// <summary>The supplied program does not establish the requested font name and style.</summary>
    NameMismatch,
    /// <summary>The PDF encoding is missing, unsupported or contains unverifiable Differences.</summary>
    UnsupportedEncoding,
    /// <summary>CorrectTrueTypeWidths was selected and the widths disagree, but text drawn with the font
    /// cannot be repositioned safely. The font and its content stay unchanged.</summary>
    UnsupportedWidthCorrection
}

/// <summary>Embedding result for one font. BaseFont is the original carrier name, including any style suffix.</summary>
public sealed record PdfFontEmbeddingResult(string BaseFont, int ObjectNumber, int Generation, int Page,
    PdfFontEmbeddingStatus Status)
{
    /// <summary>One-based pages, in ascending order, on which text was repositioned because widths of this
    /// font were corrected. Empty when the widths were left unchanged.</summary>
    public IReadOnlyList<int> WidthCorrectedPages { get; init; } = [];
}

internal enum PdfPageObjectKind { Page, Annotation, Image, Font }
