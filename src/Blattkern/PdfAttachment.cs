namespace Blattkern;

[Flags]
public enum PdfAttachmentSources
{
    None = 0,
    EmbeddedFiles = 1,
    CatalogAf = 2,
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
