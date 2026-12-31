namespace Blattkern;

/// <summary>Whether a certificate leads to an authority that the application trusts.</summary>
public enum PdfTrustStatus
{
    /// <summary>No statement is possible. <see cref="PdfSignatureTrust.Message"/> gives the reason.</summary>
    NotChecked,
    /// <summary>The certificate leads to a trusted one and was valid at <see cref="PdfSignatureTrust.Time"/>.</summary>
    Trusted,
    /// <summary>The certificate does not lead to a trusted one, or must not be relied on.
    /// <see cref="PdfSignatureTrust.Problem"/> gives the reason.</summary>
    NotTrusted
}

/// <summary>Why a certificate is not trusted.</summary>
public enum PdfTrustProblem
{
    /// <summary>The chain ends at an authority that the application does not trust.</summary>
    UnknownAuthority,
    /// <summary>The certificate of an issuer is missing, so the chain cannot be followed to its end.</summary>
    IncompleteChain,
    /// <summary>A certificate in the chain had expired or was not yet valid at the time of the check.</summary>
    NotValidAtTime,
    /// <summary>The issuer revoked a certificate in the chain.</summary>
    Revoked,
    /// <summary>The certificate is meant for something else, such as a web server.</summary>
    WrongUsage,
    /// <summary>The chain breaks a rule, for example because a signature in it is wrong.</summary>
    InvalidChain
}

/// <summary>Where the time of a trust check comes from.</summary>
public enum PdfTrustTimeSource
{
    /// <summary>The clock of this computer.</summary>
    CurrentTime,
    /// <summary><see cref="PdfTrustOptions.Time"/>.</summary>
    Caller,
    /// <summary>An intact timestamp from a trusted service.</summary>
    Timestamp
}

/// <summary>Whether an issuer revoked a certificate.</summary>
public enum PdfRevocationStatus
{
    /// <summary>The check was not requested, was not reached, or does not apply because the certificate is itself trusted.</summary>
    NotChecked,
    /// <summary>The issuers do not list any certificate in the chain as revoked.</summary>
    NotRevoked,
    /// <summary>An issuer revoked a certificate in the chain.</summary>
    Revoked,
    /// <summary>The check was requested but gave no answer, because a server did not respond, a certificate has
    /// expired since the signature, or the platform cannot check this chain.</summary>
    Unknown
}

/// <summary>Whom to trust, and how to check it. Blattkern has no list of authorities of its own.</summary>
public sealed record PdfTrustOptions
{
    /// <summary>DER-encoded certificates that the application trusts. They can belong to a root authority, to an authority
    /// below it, or to a single signer.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> TrustedCertificates { get; init; } = [];

    /// <summary>DER-encoded certificates that the application trusts for timestamps, instead of <see cref="TrustedCertificates"/>. By
    /// default this is null, and those count for timestamps too.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>>? TimestampCertificates { get; init; }

    /// <summary>Whether to trust the authorities in the operating system's store too. Most of them issue certificates for web
    /// servers, and few of them for signing documents. Windows can update this store over the network by itself.</summary>
    public bool UseSystemStore { get; init; }

    /// <summary>DER-encoded certificates that may be needed to complete a chain. They are not trusted by themselves.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> IntermediateCertificates { get; init; } = [];

    /// <summary>The time at which the certificates have to be valid. By default this is the time in a trusted timestamp, or
    /// else the current time. <see cref="PdfSignature.ClaimedSigningTime"/> is only a claim: with it, a signature made after
    /// the certificate expired can pass.</summary>
    public DateTimeOffset? Time { get; init; }

    /// <summary>Whether to ask the issuers for revoked certificates. This is the only setting with which Blattkern uses the network. The
    /// addresses come from the certificates in the PDF.</summary>
    public bool CheckRevocation { get; init; }

    /// <summary>How long to wait for one answer from an issuer. A check can need several, about one for each certificate.</summary>
    public TimeSpan RevocationTimeout { get; init; } = TimeSpan.FromSeconds(15);
}

/// <summary>The result of a trust check. It is separate from <see cref="PdfSignature.Integrity"/>.</summary>
public sealed record PdfSignatureTrust
{
    internal PdfSignatureTrust() { }

    /// <summary>Whether the certificate leads to a trusted one.</summary>
    public PdfTrustStatus Status { get; internal init; }

    /// <summary>The reason if <see cref="Status"/> is <see cref="PdfTrustStatus.NotTrusted"/>, otherwise null.</summary>
    public PdfTrustProblem? Problem { get; internal init; }

    /// <summary>Why <see cref="Status"/> is not <see cref="PdfTrustStatus.Trusted"/>, otherwise null.</summary>
    public string? Message { get; internal init; }

    /// <summary>The time at which the certificates had to be valid.</summary>
    public DateTimeOffset Time { get; internal init; }

    /// <summary>Where <see cref="Time"/> comes from.</summary>
    public PdfTrustTimeSource TimeSource { get; internal init; }

    /// <summary>The result of the check for revoked certificates. A status of <see cref="PdfTrustStatus.Trusted"/> can come
    /// with <see cref="PdfRevocationStatus.NotChecked"/> or <see cref="PdfRevocationStatus.Unknown"/>.</summary>
    public PdfRevocationStatus Revocation { get; internal init; }

    /// <summary>The DER-encoded certificates from the signer's to the trusted one. Empty if no trusted one was found.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> Chain { get; internal init; } = [];

    /// <summary>The result for the timestamp of this signature, or null if there is none.</summary>
    public PdfSignatureTrust? Timestamp { get; internal init; }
}
