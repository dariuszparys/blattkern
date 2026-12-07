namespace Blattkern;

/// <summary>One embedded file. Content stays open and is read from its current position.</summary>
public sealed record PdfAttachmentRequest(string FileName, string MediaType, Stream Content, long ContentLength)
{
    public string? Relationship { get; init; }
    public DateTimeOffset? ModificationTime { get; init; }
}

public sealed record PdfWriteOptions
{
    public static PdfWriteOptions Default { get; } = new();
    /// <summary>Use the PDF/A-3 associated-file registration on a prevalidated PDF 1.7 carrier.</summary>
    public bool IsPdfA3 { get; init; }
    /// <summary>A complete replacement catalog XMP packet. Null preserves existing metadata.</summary>
    public ReadOnlyMemory<byte>? ReplacementXmp { get; init; }
}

internal sealed record PdfWriteObject(PdfRef Reference, PdfValue Value, ReadOnlyMemory<byte>? Data = null);
