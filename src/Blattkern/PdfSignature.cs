namespace Blattkern;

/// <summary>What a signature in a PDF is for.</summary>
public enum PdfSignatureKind
{
    /// <summary>A signature by a person or an organization.</summary>
    Signature,
    /// <summary>A timestamp over the document. It shows that the content existed at a time, not who approved it.</summary>
    DocumentTimestamp
}

/// <summary>The changes that a certifying author permits after signing. Blattkern reports the level and does not check
/// whether later changes keep to it.</summary>
public enum PdfCertificationLevel
{
    /// <summary>No changes.</summary>
    NoChanges = 1,
    /// <summary>Filling in forms and signing.</summary>
    FormFilling = 2,
    /// <summary>Filling in forms, signing and annotations.</summary>
    FormFillingAndAnnotations = 3
}

/// <summary>Whether the signed content still matches a signature. This says nothing about who signed: anyone can create a
/// certificate in any name.</summary>
public enum PdfSignatureIntegrity
{
    /// <summary>No statement is possible, for example because of an unsupported algorithm.</summary>
    NotChecked,
    /// <summary>The covered bytes are the ones that the holder of the certificate's key signed.</summary>
    Intact,
    /// <summary>The covered bytes or the signature were changed, or the signature is damaged or leaves out content.</summary>
    Invalid
}

/// <summary>A timestamp by a timestamping service.</summary>
public sealed record PdfSignatureTimestamp
{
    internal PdfSignatureTimestamp() { }

    /// <summary>The time in the timestamp, or null if it cannot be read. Rely on it only if <see cref="Integrity"/> is
    /// <see cref="PdfSignatureIntegrity.Intact"/> and you trust the service's certificate.</summary>
    public DateTimeOffset? Time { get; internal init; }

    /// <summary>Whether the timestamp matches what it was made for.</summary>
    public PdfSignatureIntegrity Integrity { get; internal init; }

    /// <summary>Why <see cref="Integrity"/> is not <see cref="PdfSignatureIntegrity.Intact"/>, otherwise null.</summary>
    public string? IntegrityMessage { get; internal init; }

    /// <summary>The DER-encoded certificate of the service, or null if the timestamp does not contain it.</summary>
    public ReadOnlyMemory<byte>? SignerCertificate { get; internal init; }

    /// <summary>All DER-encoded certificates in the timestamp, in stored order.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> Certificates { get; internal init; } = [];
}

/// <summary>A signature or document timestamp in the current revision of a PDF.</summary>
public sealed record PdfSignature
{
    internal PdfSignature() { }

    /// <summary>The full name of the form field, with the names of its parents separated by periods. A later
    /// revision can change it. Null for a certification without a field and for a name of
    /// more than 32,767 characters.</summary>
    public string? FieldName { get; internal init; }

    /// <summary>Whether this is a signature or a document timestamp.</summary>
    public PdfSignatureKind Kind { get; internal init; }

    /// <summary>The signature format from /SubFilter, such as <c>ETSI.CAdES.detached</c>.</summary>
    public string? Format { get; internal init; }

    /// <summary>The changes that the author permits, or null if this signature does not certify the document.
    /// A level that is unusable or cannot be read counts as <see cref="PdfCertificationLevel.NoChanges"/>.</summary>
    public PdfCertificationLevel? Certification { get; internal init; }

    /// <summary>The signer's name as the signing software wrote it. It is not taken from the certificate.</summary>
    public string? Name { get; internal init; }

    /// <summary>The stated reason for signing.</summary>
    public string? Reason { get; internal init; }

    /// <summary>The stated place of signing.</summary>
    public string? Location { get; internal init; }

    /// <summary>The signer's stated contact details.</summary>
    public string? ContactInfo { get; internal init; }

    /// <summary>The time that the signer's computer claimed. Only <see cref="Timestamp"/> can confirm a time.</summary>
    public DateTimeOffset? ClaimedSigningTime { get; internal init; }

    /// <summary>Whether the content that the signature covers is unchanged. Check <see cref="CoversWholeDocument"/> too.</summary>
    public PdfSignatureIntegrity Integrity { get; internal init; }

    /// <summary>Why <see cref="Integrity"/> is not <see cref="PdfSignatureIntegrity.Intact"/>, otherwise null.</summary>
    public string? IntegrityMessage { get; internal init; }

    /// <summary>The number of bytes that the signature covers, counted from the start of the file. Zero if the signature
    /// does not state a usable range. The signed document is exactly this part of the file. It opens as a PDF of its own if the
    /// signer covered a complete revision.</summary>
    public long CoveredLength { get; internal init; }

    /// <summary>False if the file has content after the covered bytes. That content can change what the document shows and
    /// contains, even though the signature is intact. Also false if <see cref="CoveredLength"/> is zero.</summary>
    public bool CoversWholeDocument { get; internal init; }

    /// <summary>The DER-encoded certificate of the signer, or null if the signature does not contain it. Use
    /// <see cref="CheckTrust"/> to find out whether to trust it.</summary>
    public ReadOnlyMemory<byte>? SignerCertificate { get; internal init; }

    /// <summary>All DER-encoded certificates in the signature, in stored order.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> Certificates { get; internal init; } = [];

    /// <summary>The timestamp for this signature. For a document timestamp, its own time and result.</summary>
    public PdfSignatureTimestamp? Timestamp { get; internal init; }

    /// <summary>Checks whether the signer's certificate leads to one that the application trusts.</summary>
    /// <param name="options">Whom to trust, and how to check it.</param>
    /// <param name="cancellationToken">Cancels the check before the next certificate chain. A running request to an issuer ends at
    /// <see cref="PdfTrustOptions.RevocationTimeout"/>.</param>
    /// <remarks><para>The operating system or OpenSSL checks the chain. Blattkern uses the network only if
    /// <see cref="PdfTrustOptions.CheckRevocation"/> is set.</para>
    /// <para>The result does not cover content that was added after the signature. See <see cref="CoversWholeDocument"/>.</para></remarks>
    /// <exception cref="ArgumentException">The options name nobody to trust, or a certificate that cannot be read.</exception>
    public PdfSignatureTrust CheckTrust(PdfTrustOptions options, CancellationToken cancellationToken = default) =>
        TrustVerifier.Check(this, options, cancellationToken);
}
