namespace Blattkern;

[Flags]
public enum PdfAttachmentSources
{
    None = 0,
    EmbeddedFiles = 1,
    CatalogAf = 2,
    /// <summary>The /AF array of at least one page. Only ListPageAttachments reports it.</summary>
    PageAf = 4,
    /// <summary>At least one annotation on a page. Only ListFigureAttachments reports it.</summary>
    Annotation = 8,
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
    /// <summary>The Filespec description. Null if it is missing, not a text string or too large.</summary>
    public string? Description { get; internal init; }
    /// <summary>When the file was created, according to the PDF. Null if the date is missing, invalid or too large.</summary>
    /// <remarks>A date without a time zone has a zero offset. ListFileSpecifications does not read it.</remarks>
    public DateTimeOffset? CreationTime { get; internal init; }
    /// <summary>When the file was last modified, according to the PDF. Null if the date is missing, invalid or too large.</summary>
    /// <remarks>A date without a time zone has a zero offset. ListFileSpecifications does not read it.</remarks>
    public DateTimeOffset? ModificationTime { get; internal init; }
}

/// <summary>The embedded files in one page's /AF array, in array order. Number starts at 1 and
/// matches PdfPageEvidence.Number.</summary>
public sealed record PdfPageAttachments(int Number, IReadOnlyList<PdfAttachment> Attachments);

/// <summary>The embedded files that an annotation links to one area of a page, such as a chart or a table.</summary>
/// <param name="PageNumber">The page, starting at 1 as in PdfPageEvidence.Number.</param>
/// <param name="Bounds">The area in the displayed page coordinates of ReadPageEvidence. It can extend beyond the page.</param>
/// <param name="Title">The text the PDF records about the area, or null.</param>
/// <param name="Attachments">The file a viewer opens first, then the others in the order of the /AF array.</param>
public sealed record PdfFigureAttachments(int PageNumber, PdfPageBounds Bounds, string? Title, IReadOnlyList<PdfAttachment> Attachments);
