namespace Blattkern;

/// <summary>One embedded file. Content stays open and is read from its current position.</summary>
public sealed record PdfAttachmentRequest(string FileName, string MediaType, Stream Content, long ContentLength)
{
    public string? Relationship { get; init; }
    public DateTimeOffset? ModificationTime { get; init; }
    /// <summary>Optional human-readable Filespec description.</summary>
    public string? Description { get; init; }
}

public sealed record PdfWriteOptions
{
    public static PdfWriteOptions Default { get; } = new();
    /// <summary>Use the PDF/A-3 associated-file registration on a prevalidated PDF 1.7 carrier.</summary>
    public bool IsPdfA3 { get; init; }
    /// <summary>A complete replacement catalog XMP packet. Null preserves existing metadata.</summary>
    public ReadOnlyMemory<byte>? ReplacementXmp { get; init; }
    /// <summary>Prepare archival attachment registrations and a PDF/A output intent on a caller-checked carrier.</summary>
    /// <remarks>Supply the complete archival XMP, file relationship and modification time. The writer preserves
    /// an existing PDF/A intent or shares a carrier's existing ICC profile before using the fallback.</remarks>
    public PdfA3ConversionOptions? Conversion { get; init; }
}

/// <summary>Colour profile to embed when an archival update needs a new RGB output intent.</summary>
/// <param name="FallbackSrgbProfile">Complete sRGB ICC profile to use if the carrier supplies no output intent
/// with a profile. Omit it to require reuse of the carrier's profile.</param>
public sealed record PdfA3ConversionOptions(ReadOnlyMemory<byte> FallbackSrgbProfile = default);

internal sealed record PdfWriteObject(PdfRef Reference, PdfValue Value, ReadOnlyMemory<byte>? Data = null);
