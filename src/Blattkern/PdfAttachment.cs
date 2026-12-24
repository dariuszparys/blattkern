namespace Blattkern;

[Flags]
public enum PdfAttachmentSources
{
    None = 0,
    EmbeddedFiles = 1,
    CatalogAf = 2,
    /// <summary>The /AF array of at least one page. Only ListPageAttachments reports it.</summary>
    PageAf = 4,
}

/// <summary>A name-tree key, its original string bytes and its zero-based position in tree order.</summary>
public sealed record PdfAttachmentKey(ReadOnlyMemory<byte> Bytes, string? Text, int Position);

public sealed record PdfAttachment(PdfAttachmentHandle Handle, string DisplayName)
{
    public PdfAttachmentSources Sources { get; internal init; }
    public IReadOnlyList<PdfAttachmentKey> NameTreeKeys { get; internal init; } = [];
    public string? FileName { get; internal init; }
    public string? UnicodeFileName { get; internal init; }
    public string? Relationship { get; internal init; }
    public string? MediaType { get; internal init; }
    public long? DeclaredSize { get; internal init; }
}

/// <summary>The embedded files in one page's /AF array, in array order. Number starts at 1 and
/// matches PdfPageEvidence.Number.</summary>
public sealed record PdfPageAttachments(int Number, IReadOnlyList<PdfAttachment> Attachments);
