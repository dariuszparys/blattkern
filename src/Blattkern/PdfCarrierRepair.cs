namespace Blattkern;

/// <summary>Dictionary changes to apply in an incremental revision.</summary>
[Flags]
public enum PdfCarrierRepairs
{
    None = 0,
    ImageInterpolation = 1,
    AnnotationPrintFlag = 2,
    Actions = 4,
}

/// <summary>Opt-in changes for a carrier that will receive an archival attachment.</summary>
public sealed record PdfCarrierRepairOptions
{
    public PdfCarrierRepairs Repairs { get; init; }
}

/// <summary>An updated indirect object. Page is the first observed one-based page, when known.</summary>
public sealed record PdfAppliedRepair(PdfCarrierRepairs Kind, int ObjectNumber, int Generation, int? Page);

/// <summary>Carrier bytes and the preflight of the effective revision, including remaining problems.</summary>
public sealed record PdfCarrierRepairResult(ReadOnlyMemory<byte> Pdf, IReadOnlyList<PdfAppliedRepair> AppliedRepairs,
    PdfA3Inspection Inspection);

internal enum PdfPageObjectKind { Page, Annotation, Image }
