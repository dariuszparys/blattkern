namespace Blattkern;

public enum PdfErrorCode
{
    MalformedPdf,
    UnsupportedFeature,
    LimitExceeded,
    ProtectedDocument,
    DuplicateAttachment
}

/// <summary>Why an encrypted PDF could not be opened, or why an operation on it was refused.</summary>
public enum PdfProtectionReason
{
    /// <summary>The PDF is encrypted, and <see cref="O:Blattkern.PdfDocument.Open"/> does not read encrypted files.
    /// <see cref="O:Blattkern.PdfDocument.OpenReadOnly"/> may read it.</summary>
    Encrypted,
    /// <summary>The password is neither the user password nor the owner password. With an empty password, the PDF
    /// needs one to open.</summary>
    IncorrectPassword,
    /// <summary>The kind of encryption is not supported, or its settings are damaged or contradict each other.
    /// Another password does not help.</summary>
    UnsupportedEncryption,
    /// <summary>The document does not permit copying its text. The owner password lifts this restriction.</summary>
    ExtractionNotPermitted
}

public sealed class PdfException(PdfErrorCode code, string message) : Exception(message)
{
    public PdfErrorCode Code { get; } = code;

    /// <summary>The reason for a <see cref="PdfErrorCode.ProtectedDocument"/> error that concerns encryption.
    /// Null for other errors, such as the refusal to change a signed document.</summary>
    public PdfProtectionReason? ProtectionReason { get; internal init; }

    /// <summary>The final startxref pointer does not identify a readable cross-reference section.</summary>
    public bool IsInvalidFinalCrossReference { get; internal set; }
}
