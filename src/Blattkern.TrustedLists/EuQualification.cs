namespace Blattkern.TrustedLists;

/// <summary>Whether the EU trusted lists show a certificate as qualified.</summary>
public enum EuQualificationStatus
{
    /// <summary>No statement is possible, for example because the list of the country is missing.
    /// <see cref="EuQualification.Message"/> gives the reason.</summary>
    NotChecked,
    /// <summary>The certificate is a qualified one for electronic signatures or seals.</summary>
    Qualified,
    /// <summary>The certificate is not a qualified one for electronic signatures or seals.</summary>
    NotQualified
}

/// <summary>Why a certificate does not count as qualified.</summary>
public enum EuQualificationProblem
{
    /// <summary>The signature is not known to be intact, so its certificate does not say who signed.</summary>
    SignatureNotIntact,
    /// <summary>The list that could answer is missing, expired or cannot be verified.</summary>
    ListUnavailable,
    /// <summary>No list names the service that issued the certificate.</summary>
    ServiceNotListed,
    /// <summary>The service did not have the qualified status at the time of the check.</summary>
    ServiceNotQualified,
    /// <summary>The service is qualified, but this certificate is not, or it is for websites.</summary>
    CertificateNotQualified,
    /// <summary>The certificate would count as qualified at the time of the check, but did not when it was issued.</summary>
    NotQualifiedWhenIssued,
    /// <summary>The list and the certificate contradict each other or say too little.</summary>
    Unclear
}

/// <summary>What a qualified certificate is for.</summary>
public enum EuCertificatePurpose
{
    /// <summary>Electronic signatures by a person.</summary>
    Signature,
    /// <summary>Electronic seals by an organization.</summary>
    Seal
}

/// <summary>What the EU trusted lists say about a certificate at a time. This does not include whether the certificate had expired or was
/// revoked, or whether a document is unchanged.</summary>
public sealed record EuQualification
{
    internal EuQualification() { }

    /// <summary>Whether the certificate is qualified.</summary>
    public EuQualificationStatus Status { get; internal init; }

    /// <summary>The reason if <see cref="Status"/> is not <see cref="EuQualificationStatus.Qualified"/>, otherwise null.</summary>
    public EuQualificationProblem? Problem { get; internal init; }

    /// <summary>The reason in words, otherwise null.</summary>
    public string? Message { get; internal init; }

    /// <summary>What the certificate is for, or null if it is not qualified.</summary>
    public EuCertificatePurpose? Purpose { get; internal init; }

    /// <summary>Whether the private key is in a qualified device (QSCD). Only then can a signature count as a <i>qualified</i> electronic
    /// signature. Null if the certificate is not qualified or the lists do not say.</summary>
    public bool? HasQualifiedDevice { get; internal init; }

    /// <summary>The time that the answer is for.</summary>
    public DateTimeOffset Time { get; internal init; }

    /// <summary>The list that the answer comes from, or the one that would be needed. Null if there is none.</summary>
    public EuTrustedListInfo? List { get; internal init; }

    /// <summary>The company that runs the service, as the list names it, preferably in English. Null if no service was
    /// found or the time of the signature is unknown.</summary>
    public string? ProviderName { get; internal init; }

    /// <summary>The service that issued the certificate, as the list names it, preferably in English. Null if no service was
    /// found or the time of the signature is unknown.</summary>
    public string? ServiceName { get; internal init; }

    /// <summary>The status of the service at <see cref="Time"/> as the list gives it, such as <c>granted</c> or <c>withdrawn</c>. Null if
    /// no service was found, it was not listed yet or the time of the signature is unknown.</summary>
    public string? ServiceStatus { get; internal init; }
}

/// <summary>Two separate answers about a signature. <see cref="PdfSignature.Integrity"/> is the third.</summary>
public sealed record EuSignatureCheck
{
    internal EuSignatureCheck() { }

    /// <summary>Whether the signer's certificate leads to a service in the lists, was valid and, if requested, not revoked. A service that lost
    /// its qualified status still counts here. Null if the options name nobody to trust and a
    /// list that could name the service of the signer, or of a timestamp that matters, cannot be used. <see cref="Qualification"/> gives the reason.</summary>
    public PdfSignatureTrust? Trust { get; internal init; }

    /// <summary>Whether the lists show the signer's certificate as qualified. Null for a document timestamp.</summary>
    public EuQualification? Qualification { get; internal init; }
}
