namespace Blattkern;

public enum PdfErrorCode
{
    MalformedPdf,
    UnsupportedFeature,
    LimitExceeded,
    ProtectedDocument,
    DuplicateAttachment
}

public sealed class PdfException(PdfErrorCode code, string message) : Exception(message)
{
    public PdfErrorCode Code { get; } = code;
}
