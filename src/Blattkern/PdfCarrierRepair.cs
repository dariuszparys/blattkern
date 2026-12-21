namespace Blattkern;

/// <summary>Dictionary changes to apply in an incremental revision.</summary>
[Flags]
public enum PdfCarrierRepairs
{
    None = 0,
    ImageInterpolation = 1,
    AnnotationPrintFlag = 2,
    Actions = 4,
    EmbedTrueTypeFonts = 8,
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
    UnsupportedEncoding
}

/// <summary>Embedding result for one font. BaseFont is the original carrier name, including any style suffix.</summary>
public sealed record PdfFontEmbeddingResult(string BaseFont, int ObjectNumber, int Generation, int Page,
    PdfFontEmbeddingStatus Status);

internal enum PdfPageObjectKind { Page, Annotation, Image, Font }
