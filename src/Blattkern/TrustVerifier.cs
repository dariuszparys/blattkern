using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Blattkern;

/// <summary>Follows the certificate chain of one signer or timestamping service with the platform's chain engine.</summary>
internal sealed class TrustVerifier : IDisposable
{
    private const string TimestampUsage = "1.3.6.1.5.5.7.3.8";
    private const X509ChainStatusFlags EndOfChain = X509ChainStatusFlags.PartialChain | X509ChainStatusFlags.UntrustedRoot;
    private const X509ChainStatusFlags NoRevocationAnswer = X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation;

    // Web servers, their clients, program code, timestamps and OCSP answers.
    private static readonly string[] OtherUsages =
        ["1.3.6.1.5.5.7.3.1", "1.3.6.1.5.5.7.3.2", "1.3.6.1.5.5.7.3.3", TimestampUsage, "1.3.6.1.5.5.7.3.9"];

    private const int MaxIssuerAttempts = 8;

    private readonly PdfTrustOptions options;
    private readonly CancellationToken cancellationToken;
    private readonly DateTimeOffset now = DateTimeOffset.UtcNow;
    private readonly X509Certificate2Collection trustedSigners = [];
    private readonly X509Certificate2Collection trustedServices = [];
    private readonly X509Certificate2Collection intermediates = [];

    private TrustVerifier(PdfTrustOptions options, CancellationToken cancellationToken)
    {
        this.options = options;
        this.cancellationToken = cancellationToken;
        if (options.TrustedCertificates.Count == 0 && options.TimestampCertificates is not { Count: > 0 } && !options.UseSystemStore)
            throw new ArgumentException("Name at least one trusted certificate, or choose the system store.", nameof(options));
        if (options.RevocationTimeout <= TimeSpan.Zero)
            throw new ArgumentException("The timeout for the revocation check must be positive.", nameof(options));
        try
        {
            foreach (var certificate in options.TrustedCertificates) trustedSigners.Add(X509CertificateLoader.LoadCertificate(certificate.Span));
            foreach (var certificate in options.TimestampCertificates ?? options.TrustedCertificates)
                trustedServices.Add(X509CertificateLoader.LoadCertificate(certificate.Span));
            foreach (var certificate in options.IntermediateCertificates) intermediates.Add(X509CertificateLoader.LoadCertificate(certificate.Span));
        }
        catch (CryptographicException error)
        {
            Dispose();
            throw new ArgumentException("A certificate in the options cannot be read.", nameof(options), error);
        }
    }

    public void Dispose()
    {
        foreach (var certificate in trustedSigners) certificate.Dispose();
        foreach (var certificate in trustedServices) certificate.Dispose();
        foreach (var certificate in intermediates) certificate.Dispose();
    }

    private X509Certificate2Collection Trusted(bool isTimestamp) => isTimestamp ? trustedServices : trustedSigners;

    internal static PdfSignatureTrust Check(PdfSignature signature, PdfTrustOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        using var verifier = new TrustVerifier(options, cancellationToken);
        var (time, source) = options.Time is { } given ? (given, PdfTrustTimeSource.Caller) : (verifier.now, PdfTrustTimeSource.CurrentTime);
        bool isTimestamp = signature.Kind == PdfSignatureKind.DocumentTimestamp;
        PdfSignatureTrust? timestampTrust = null;
        if (!isTimestamp && signature.Timestamp is { } timestamp)
        {
            timestampTrust = verifier.Check(timestamp.SignerCertificate, timestamp.Certificates, timestamp.Integrity, true, time, source);
            if (options.Time is null && timestampTrust.Status == PdfTrustStatus.Trusted && timestamp.Time is { } confirmed)
                (time, source) = (confirmed, PdfTrustTimeSource.Timestamp);
        }
        return verifier.Check(signature.SignerCertificate, signature.Certificates, signature.Integrity, isTimestamp, time, source) with
        {
            Timestamp = timestampTrust
        };
    }

    private PdfSignatureTrust Check(ReadOnlyMemory<byte>? signer, IReadOnlyList<ReadOnlyMemory<byte>> embedded,
        PdfSignatureIntegrity integrity, bool isTimestamp, DateTimeOffset time, PdfTrustTimeSource source)
    {
        var result = new PdfSignatureTrust { Time = time, TimeSource = source };
        if (integrity != PdfSignatureIntegrity.Intact || signer is not { } encoded)
            return result with { Message = "The signature is not known to be intact, so its certificate does not say who signed." };

        var extra = new X509Certificate2Collection();
        X509Certificate2? leaf = null;
        try
        {
            leaf = X509CertificateLoader.LoadCertificate(encoded.Span);
            foreach (var certificate in embedded)
                try { extra.Add(X509CertificateLoader.LoadCertificate(certificate.Span)); }
                // Someone else's unreadable certificate does not matter.
                catch (CryptographicException) { }

            PdfSignatureTrust? outcome = null;
            if (Trusted(isTimestamp).Count > 0 || !options.UseSystemStore) outcome = FindChain(leaf, extra, isTimestamp, result, X509ChainTrustMode.CustomRootTrust);
            // A second pass could lose the answer that a certificate was revoked.
            if (options.UseSystemStore && outcome?.Status != PdfTrustStatus.Trusted && outcome?.Problem != PdfTrustProblem.Revoked)
            {
                var system = FindChain(leaf, extra, isTimestamp, result, X509ChainTrustMode.System);
                // Prefer the chain that got further.
                if (outcome is null || system.Status == PdfTrustStatus.Trusted || (outcome.Chain.Count == 0 && system.Chain.Count > 0)) outcome = system;
            }
            return outcome!;
        }
        catch (Exception error) when (error is CryptographicException or PlatformNotSupportedException)
        {
            return result with { Message = "This platform cannot check the certificate chain." };
        }
        finally
        {
            leaf?.Dispose();
            foreach (var certificate in extra) certificate.Dispose();
        }
    }

    /// <summary>The platform can choose an issuer by its name alone. After a renewal, two issuers can share a name.</summary>
    private PdfSignatureTrust FindChain(X509Certificate2 leaf, X509Certificate2Collection extra, bool isTimestamp,
        PdfSignatureTrust result, X509ChainTrustMode mode)
    {
        PdfSignatureTrust? first = null;
        var wrong = new List<byte[]>();
        while (true)
        {
            var outcome = Follow(leaf, extra, isTimestamp, result, mode, wrong, out byte[]? wrongIssuer);
            first ??= outcome;
            if (wrongIssuer is null || wrong.Count == MaxIssuerAttempts || wrong.Any(known => known.AsSpan().SequenceEqual(wrongIssuer)))
                return outcome.Problem is PdfTrustProblem.UnknownAuthority or PdfTrustProblem.IncompleteChain or PdfTrustProblem.InvalidChain ? first : outcome;
            wrong.Add(wrongIssuer);
        }
    }

    private PdfSignatureTrust Follow(X509Certificate2 leaf, X509Certificate2Collection extra, bool isTimestamp,
        PdfSignatureTrust result, X509ChainTrustMode mode, List<byte[]> wrong, out byte[]? wrongIssuer)
    {
        wrongIssuer = null;
        cancellationToken.ThrowIfCancellationRequested();
        using var chain = CreateChain([Trusted(isTimestamp), intermediates, extra], isTimestamp, mode, result.Time, certificate =>
            !wrong.Any(known => certificate.RawDataMemory.Span.SequenceEqual(known)));
        chain.Build(leaf);
        try
        {
            if (chain.ChainElements.Count == 0) return result with { Message = "This platform cannot check the certificate chain." };
            int anchor = FindAnchor(chain, isTimestamp, mode);
            // What is above the trusted certificate does not matter.
            int links = anchor < 0 ? chain.ChainElements.Count - 1 : anchor;
            for (int i = 0; wrongIssuer is null && i < links; i++)
                if (chain.ChainElements[i].ChainElementStatus.Any(status => (status.Status & X509ChainStatusFlags.NotSignatureValid) != 0))
                    wrongIssuer = chain.ChainElements[i + 1].Certificate.RawData;
            if (anchor < 0)
            {
                // The document can hold another certificate of a trusted authority, with the same key. Try again without it.
                if (wrongIssuer is null && mode == X509ChainTrustMode.CustomRootTrust)
                    wrongIssuer = chain.ChainElements.Skip(1).Select(element => element.Certificate).FirstOrDefault(certificate =>
                        Trusted(isTimestamp).Any(known => IsSameAuthority(known, certificate)))?.RawData;
                var last = chain.ChainElements[^1].Certificate;
                return last.SubjectName.RawData.AsSpan().SequenceEqual(last.IssuerName.RawData)
                    ? Refuse(PdfTrustProblem.UnknownAuthority, "The certificate does not lead to a trusted authority.")
                    : Refuse(PdfTrustProblem.IncompleteChain, "The certificate of an issuer is missing, so no trusted authority was reached.");
            }
            result = result with
            {
                Chain = Array.AsReadOnly(chain.ChainElements.Take(anchor + 1).Select(element => (ReadOnlyMemory<byte>)element.Certificate.RawData).ToArray())
            };

            var flags = Flags(chain, anchor, mode) & ~(EndOfChain | NoRevocationAnswer);
            const X509ChainStatusFlags unsupported = X509ChainStatusFlags.HasNotSupportedCriticalExtension | X509ChainStatusFlags.HasNotSupportedNameConstraint;
            const X509ChainStatusFlags time = X509ChainStatusFlags.NotTimeValid;
            const X509ChainStatusFlags usage = X509ChainStatusFlags.NotValidForUsage;
            const X509ChainStatusFlags weak = X509ChainStatusFlags.HasWeakSignature;
            if ((flags & ~(unsupported | time | usage | weak)) != 0)
                return Refuse(PdfTrustProblem.InvalidChain, $"The certificate chain is invalid ({flags}).");
            if ((flags & unsupported) != 0) return result with { Message = "The certificate chain uses a rule that this platform does not support." };
            // An authority can be limited to certificates for web servers too.
            if ((flags & usage) != 0 || !IsSuitable(leaf, isTimestamp) ||
                (!isTimestamp && chain.ChainElements.Take(anchor).Any(element => IsForOtherUsages(element.Certificate))))
                return Refuse(PdfTrustProblem.WrongUsage, isTimestamp ? "The certificate is not meant for timestamps." : "The certificate is not meant for signing documents.");
            if ((flags & time) != 0) return Refuse(PdfTrustProblem.NotValidAtTime, "A certificate had expired or was not yet valid at the time of the check.");

            // Only Windows reports this itself.
            if ((flags & weak) != 0 || chain.ChainElements.Take(anchor).Any(element => !CmsVerifier.IsStronglySigned(element.Certificate.RawDataMemory)))
                return result with { Message = "A certificate in the chain is signed with an old or unsupported algorithm, such as SHA-1, which does not protect against forgery." };
            if (chain.ChainElements.Take(anchor + 1).Any(element => CmsVerifier.HasShortKey(element.Certificate)))
                return result with { Message = "A certificate in the chain has a key that is too short to protect against forgery." };

            if (options.CheckRevocation && anchor > 0) result = result with { Revocation = ReadRevocation(leaf, chain, isTimestamp, mode) };
            return result.Revocation == PdfRevocationStatus.Revoked
                ? Refuse(PdfTrustProblem.Revoked, "An issuer revoked a certificate. The check does not tell whether that was before or after the signature.")
                : result with { Status = PdfTrustStatus.Trusted };
        }
        finally { Release(chain); }

        PdfSignatureTrust Refuse(PdfTrustProblem problem, string message) =>
            result with { Status = PdfTrustStatus.NotTrusted, Problem = problem, Message = message };
    }

    /// <summary>Issuers publish the current state, so ask about today even if the certificates are checked for an earlier time.</summary>
    private PdfRevocationStatus ReadRevocation(X509Certificate2 leaf, X509Chain accepted, bool isTimestamp, X509ChainTrustMode mode)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Offer only the certificates that were accepted. Today the platform could otherwise prefer a renewed issuer of the same name.
        var certificates = new X509Certificate2Collection();
        foreach (var element in accepted.ChainElements) certificates.Add(element.Certificate);
        using var chain = CreateChain([certificates], isTimestamp, mode, now, certificate =>
            certificates.Any(known => known.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span)));
        chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
        chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        chain.ChainPolicy.UrlRetrievalTimeout = options.RevocationTimeout;
        chain.Build(leaf);
        try
        {
            int anchor = FindAnchor(chain, isTimestamp, mode);
            if (anchor < 0) return PdfRevocationStatus.Unknown;
            var flags = Flags(chain, anchor, mode);
            if ((flags & X509ChainStatusFlags.Revoked) != 0) return PdfRevocationStatus.Revoked;
            // A platform can skip the check for a chain with any other problem. An issuer can also drop an expired certificate from its list.
            return chain.ChainStatus.Length == 0 && flags == 0 ? PdfRevocationStatus.NotRevoked : PdfRevocationStatus.Unknown;
        }
        finally { Release(chain); }
    }

    private X509Chain CreateChain(X509Certificate2Collection[] stores, bool isTimestamp, X509ChainTrustMode mode, DateTimeOffset time,
        Func<X509Certificate2, bool> isOffered)
    {
        var chain = new X509Chain();
        var policy = chain.ChainPolicy;
        policy.TrustMode = mode;
        policy.RevocationMode = X509RevocationMode.NoCheck;
        // Certificates can name an address for their issuer's certificate. Do not follow it.
        policy.DisableCertificateDownloads = true;
        policy.VerificationTimeIgnored = false;
        policy.VerificationTime = time.UtcDateTime;
        if (isTimestamp) policy.ApplicationPolicy.Add(new Oid(TimestampUsage));
        if (mode == X509ChainTrustMode.CustomRootTrust) Add(policy.CustomTrustStore, Trusted(isTimestamp));
        foreach (var certificates in stores) Add(policy.ExtraStore, certificates);
        return chain;

        void Add(X509Certificate2Collection store, X509Certificate2Collection certificates)
        {
            foreach (var certificate in certificates)
                if (isOffered(certificate)) store.Add(certificate);
        }
    }

    /// <summary>The names can differ in their text encoding, and the key is what matters.</summary>
    private static bool IsSameAuthority(X509Certificate2 one, X509Certificate2 other) =>
        one.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(other.PublicKey.ExportSubjectPublicKeyInfo());

    /// <summary>The platform accepts only a root as the end of a chain. An application can also trust a certificate below it.</summary>
    private int FindAnchor(X509Chain chain, bool isTimestamp, X509ChainTrustMode mode)
    {
        if (mode == X509ChainTrustMode.System)
            return chain.ChainStatus.Any(status => (status.Status & EndOfChain) != 0) ? -1 : chain.ChainElements.Count - 1;
        for (int i = 0; i < chain.ChainElements.Count; i++)
            if (Trusted(isTimestamp).Any(certificate => certificate.RawDataMemory.Span.SequenceEqual(chain.ChainElements[i].Certificate.RawDataMemory.Span))) return i;
        return -1;
    }

    /// <summary>The problems up to the trusted certificate. What is above it does not matter.</summary>
    private static X509ChainStatusFlags Flags(X509Chain chain, int anchor, X509ChainTrustMode mode)
    {
        var flags = X509ChainStatusFlags.NoError;
        for (int i = 0; i < anchor; i++)
            foreach (var status in chain.ChainElements[i].ChainElementStatus) flags |= status.Status;
        // The application trusts this certificate itself, so it does not matter how it is signed.
        var ownSignature = mode == X509ChainTrustMode.System ? X509ChainStatusFlags.NoError
            : X509ChainStatusFlags.HasWeakSignature | X509ChainStatusFlags.NotSignatureValid;
        var own = X509ChainStatusFlags.NoError;
        foreach (var status in chain.ChainElements[anchor].ChainElementStatus) own |= status.Status;
        flags |= own & ~ownSignature;
        if (anchor == chain.ChainElements.Count - 1)
            foreach (var status in chain.ChainStatus) flags |= status.Status & ~(own & ownSignature);
        return flags;
    }

    private static bool IsSuitable(X509Certificate2 certificate, bool isTimestamp)
    {
        // RFC 3161, 2.3 requires the usage. For documents there are several, and many certificates name none.
        if (isTimestamp) return Usages(certificate).Contains(TimestampUsage);
        const X509KeyUsageFlags signing = X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation;
        return certificate.Extensions.OfType<X509KeyUsageExtension>().All(extension => (extension.KeyUsages & signing) != 0) &&
               !IsForOtherUsages(certificate);
    }

    private static bool IsForOtherUsages(X509Certificate2 certificate) =>
        Usages(certificate) is { Count: > 0 } usages && usages.All(usage => OtherUsages.Contains(usage));

    private static List<string?> Usages(X509Certificate2 certificate) => certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>()
        .SelectMany(extension => extension.EnhancedKeyUsages.Cast<Oid>()).Select(usage => usage.Value).ToList();

    private static void Release(X509Chain chain)
    {
        foreach (var element in chain.ChainElements) element.Certificate.Dispose();
    }
}
