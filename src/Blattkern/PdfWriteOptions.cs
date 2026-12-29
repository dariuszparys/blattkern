namespace Blattkern;

/// <summary>One embedded file. Content stays open and is read from its current position.</summary>
public sealed record PdfAttachmentRequest(string FileName, string MediaType, Stream Content, long ContentLength)
{
    public string? Relationship { get; init; }
    public DateTimeOffset? ModificationTime { get; init; }
    /// <summary>Optional human-readable Filespec description.</summary>
    public string? Description { get; init; }
    /// <summary>One-based numbers of the pages this file belongs to, as in <see cref="PdfPageAttachments.Number"/>.
    /// The file joins the /AF array of each page and keeps its registration in the document.</summary>
    /// <remarks>Requires a relationship, and an effective PDF 2.0 carrier or a PDF/A-3 mode. A repeated number adds
    /// one link. A number outside the document raises <see cref="ArgumentOutOfRangeException"/>.</remarks>
    public IReadOnlyList<int> PageNumbers { get; init; } = [];
    /// <summary>Charts, tables or other areas that show this file's data. Each area becomes an invisible file attachment
    /// annotation, and the file also joins the /AF array of the area's page, as with <see cref="PageNumbers"/>.</summary>
    /// <remarks>Has the requirements of <see cref="PageNumbers"/>. Equal figures on several requests share one annotation,
    /// which lists the files in request order. A viewer that supports the annotation opens the first one. An area outside
    /// the visible page raises <see cref="ArgumentOutOfRangeException"/>.</remarks>
    public IReadOnlyList<PdfFigure> Figures { get; init; } = [];
}

/// <summary>An area of a page to link to its data, such as a chart or a table.</summary>
/// <param name="PageNumber">One-based page number, as in <see cref="PdfPageAttachments.Number"/>.</param>
/// <param name="Bounds">The area in displayed page coordinates, as in <see cref="PdfFigureAttachments.Bounds"/>. It must
/// lie within the visible page. The writer rounds the coordinates to six decimal places.</param>
/// <param name="Title">Optional name of the figure. Null leaves it out.</param>
public sealed record PdfFigure(int PageNumber, PdfPageBounds Bounds, string? Title = null);

public sealed record PdfWriteOptions
{
    public static PdfWriteOptions Default { get; } = new();
    /// <summary>Use the PDF/A-3 associated-file registration on a prevalidated PDF 1.7 carrier.</summary>
    public bool IsPdfA3 { get; init; }
    /// <summary>A complete replacement catalog XMP packet. Mutually exclusive with generated metadata.</summary>
    public ReadOnlyMemory<byte>? ReplacementXmp { get; init; }
    /// <summary>Prepare archival attachment registrations and a PDF/A output intent on a caller-checked carrier.</summary>
    /// <remarks>Supply metadata or a complete archival packet, a file relationship and modification time. The writer preserves
    /// an existing PDF/A intent or shares a carrier's existing ICC profile before using the fallback.</remarks>
    public PdfA3ConversionOptions? Conversion { get; init; }
}

/// <summary>Colour profile to embed when an archival update needs a new RGB output intent.</summary>
/// <param name="FallbackSrgbProfile">Complete sRGB ICC profile to use if the carrier supplies no output intent
/// with a profile. Omit it to require reuse of the carrier's profile.</param>
public sealed record PdfA3ConversionOptions(ReadOnlyMemory<byte> FallbackSrgbProfile = default)
{
    /// <summary>Inspect new pages and generate standard PDF/A-3b XMP. Requires a carrier without catalog
    /// metadata or a document information dictionary. Validate the finished PDF independently.</summary>
    public PdfA3Metadata? Metadata { get; init; }
}

internal sealed record PdfWriteObject(PdfRef Reference, PdfValue Value, ReadOnlyMemory<byte>? Data = null);
