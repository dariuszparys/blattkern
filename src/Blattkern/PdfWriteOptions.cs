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
}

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
