using System.Formats.Asn1;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Blattkern;

/// <summary>Checks one CMS signature (RFC 5652) or timestamp token (RFC 3161) against the content that it was made for.</summary>
internal sealed class CmsVerifier
{
    private const string SignedDataType = "1.2.840.113549.1.7.2";
    private const string DataType = "1.2.840.113549.1.7.1";
    private const string TimestampType = "1.2.840.113549.1.9.16.1.4";
    private const string ContentTypeAttribute = "1.2.840.113549.1.9.3";
    private const string DigestAttribute = "1.2.840.113549.1.9.4";
    private const string SigningTimeAttribute = "1.2.840.113549.1.9.5";
    private const string TimestampAttribute = "1.2.840.113549.1.9.16.2.14";
    private const string OldCertificateAttribute = "1.2.840.113549.1.9.16.2.12";
    private const string CertificateAttribute = "1.2.840.113549.1.9.16.2.47";
    private const string RsaKey = "1.2.840.113549.1.1.1";
    private const string RsaPss = "1.2.840.113549.1.1.10";
    private const string EcKey = "1.2.840.10045.2.1";
    private const string Sha1 = "1.3.14.3.2.26";
    // RSA and ECDSA with SHA-256, SHA-384 and SHA-512, Ed25519 and Ed448.
    private static readonly string[] StrongSignatures =
        ["1.2.840.113549.1.1.11", "1.2.840.113549.1.1.12", "1.2.840.113549.1.1.13",
         "1.2.840.10045.4.3.2", "1.2.840.10045.4.3.3", "1.2.840.10045.4.3.4", "1.3.101.112", "1.3.101.113"];
    private const int MaxCandidates = 16;
    private const int MinRsaBits = 1024;
    private const int MaxCertificates = 256;
    private static readonly Asn1Tag Tag0 = new(TagClass.ContextSpecific, 0);
    private static readonly Asn1Tag Tag1 = new(TagClass.ContextSpecific, 1);
    private static readonly Asn1Tag Tag2 = new(TagClass.ContextSpecific, 2);

    private sealed class UnsupportedException(string message) : Exception(message);
    private sealed class InvalidException(string message) : Exception(message);

    internal PdfSignatureIntegrity Integrity { get; private set; }
    internal string? Message { get; private set; }
    internal ReadOnlyMemory<byte>? Signer { get; private set; }
    internal List<ReadOnlyMemory<byte>> Certificates { get; } = [];
    internal DateTimeOffset? SigningTime { get; private set; }
    internal DateTimeOffset? TimestampTime { get; private set; }
    internal PdfSignatureTimestamp? SignatureTimestamp { get; private set; }

    /// <param name="encoded">The CMS data. Bytes after it are padding and are ignored.</param>
    /// <param name="hashContent">Hashes the external content.</param>
    /// <param name="timestamp">Whether to expect a timestamp token, whose own content holds the hash.</param>
    internal static CmsVerifier Verify(ReadOnlyMemory<byte> encoded, Func<HashAlgorithmName, byte[]> hashContent, bool timestamp)
    {
        var result = new CmsVerifier();
        try
        {
            result.Read(encoded, hashContent, timestamp);
            result.Integrity = PdfSignatureIntegrity.Intact;
        }
        catch (InvalidException error) { result.Fail(PdfSignatureIntegrity.Invalid, error.Message); }
        catch (AsnContentException) { result.Fail(PdfSignatureIntegrity.Invalid, "The signature data is damaged."); }
        catch (UnsupportedException error) { result.Fail(PdfSignatureIntegrity.NotChecked, error.Message); }
        // The platform may lack a curve or a key size.
        catch (Exception error) when (error is CryptographicException or PlatformNotSupportedException)
        {
            result.Fail(PdfSignatureIntegrity.NotChecked, "This platform cannot use the signer's key or algorithm.");
        }
        return result;
    }

    internal PdfSignatureTimestamp ToTimestamp() => new()
    {
        Time = TimestampTime, Integrity = Integrity, IntegrityMessage = Message, SignerCertificate = Signer, Certificates = Certificates.AsReadOnly()
    };

    private void Fail(PdfSignatureIntegrity integrity, string message) => (Integrity, Message) = (integrity, message);

    private void Read(ReadOnlyMemory<byte> encoded, Func<HashAlgorithmName, byte[]> hashContent, bool timestamp)
    {
        AsnDecoder.ReadEncodedValue(encoded.Span, AsnEncodingRules.BER, out _, out _, out int length);
        var content = new AsnReader(encoded[..length], AsnEncodingRules.BER).ReadSequence();
        if (content.ReadObjectIdentifier() != SignedDataType) throw new InvalidException("The signature data has the wrong type.");
        var signedData = content.ReadSequence(Tag0).ReadSequence();
        signedData.ReadInteger();
        signedData.ReadSetOf();

        var encapsulated = signedData.ReadSequence();
        string contentType = encapsulated.ReadObjectIdentifier();
        byte[]? embedded = encapsulated.HasData ? encapsulated.ReadSequence(Tag0).ReadOctetString() : null;

        if (signedData.HasData && signedData.PeekTag().HasSameClassAndValue(Tag0))
        {
            var certificates = signedData.ReadSetOf(skipSortOrderValidation: true, Tag0);
            while (certificates.HasData)
            {
                // Other certificate formats have context-specific tags.
                bool x509 = certificates.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence);
                var certificate = certificates.ReadEncodedValue();
                if (!x509) continue;
                if (Certificates.Count == MaxCertificates) throw new UnsupportedException("The signature contains too many certificates.");
                Certificates.Add(certificate);
            }
        }
        if (signedData.HasData && signedData.PeekTag().HasSameClassAndValue(Tag1)) signedData.ReadEncodedValue();

        var signers = signedData.ReadSetOf(skipSortOrderValidation: true);
        var signer = signers.ReadSequence();
        if (signers.HasData) throw new UnsupportedException("The signature has more than one signer.");
        signer.ReadInteger();
        var candidates = FindSigners(signer);
        if (candidates.Count == 1) Signer = candidates[0];
        string digestAlgorithm = ReadAlgorithm(signer, out _);
        ReadOnlyMemory<byte>? signedAttributes = signer.PeekTag().HasSameClassAndValue(Tag0) ? signer.ReadEncodedValue() : (ReadOnlyMemory<byte>?)null;
        string signatureAlgorithm = ReadAlgorithm(signer, out var parameters);
        byte[] signature = signer.ReadOctetString();
        var attributes = signedAttributes is { } raw ? ReadAttributes(raw, Tag0) : null;
        if (attributes?.GetValueOrDefault(SigningTimeAttribute) is { } claimed) SigningTime = ReadTime(claimed);
        if (candidates.Count > 1) Signer = FindNamed();
        if (timestamp && contentType == TimestampType && embedded is not null) ReadTimestampTime(embedded);
        if (!timestamp && signer.HasData) ReadSignatureTimestamp(signer, signature);

        var digestHash = Hash(digestAlgorithm);
        byte[] digest;
        if (timestamp)
        {
            if (contentType != TimestampType || embedded is null) throw new InvalidException("The timestamp has no timestamp content.");
            CheckImprint(embedded, hashContent);
            digest = CryptographicOperations.HashData(digestHash, embedded);
        }
        else
        {
            if (contentType != DataType || embedded is not null)
                throw new UnsupportedException("The signature contains its own content instead of covering the document.");
            digest = hashContent(digestHash);
        }

        if (attributes is null)
        {
            // RFC 5652, 5.3 requires the attributes for a timestamp.
            if (timestamp) throw new InvalidException("The timestamp has no signed attributes.");
            ChooseSigner(candidates, certificate => VerifyHash(certificate, signatureAlgorithm, parameters, digestHash, null, digest, signature));
            return;
        }
        if (attributes.GetValueOrDefault(ContentTypeAttribute) is not { } type ||
            new AsnReader(type, AsnEncodingRules.BER).ReadObjectIdentifier() != contentType ||
            attributes.GetValueOrDefault(DigestAttribute) is not { } expected)
            throw new InvalidException("The signature lacks a required attribute.");
        if (!new AsnReader(expected, AsnEncodingRules.BER).ReadOctetString().AsSpan().SequenceEqual(digest))
            throw new InvalidException(timestamp ? "The content of the timestamp was changed." : "The signed content was changed.");
        // A different hash is conclusive even if the signature itself cannot be checked.
        // Certificates that share a key can have the same identifier. The signed attribute says which one is meant.
        var named = candidates.FindAll(IsNamed);
        if (candidates.Count > 0 && named.Count == 0) throw new InvalidException("The signature names a different certificate.");

        // The signature covers the attributes as an ordinary set in DER order. Some signers keep their own order.
        byte[] stored = signedAttributes!.Value.ToArray();
        stored[0] = 0x31;
        ChooseSigner(named, certificate =>
            VerifyHash(certificate, signatureAlgorithm, parameters, digestHash, stored, null, signature) ||
            VerifyHash(certificate, signatureAlgorithm, parameters, digestHash, Sort(stored), null, signature));

        // A check that fails early should not show someone else's certificate.
        ReadOnlyMemory<byte>? FindNamed()
        {
            try { return candidates.FindAll(IsNamed) is [var only] ? only : (ReadOnlyMemory<byte>?)null; }
            catch (Exception error) when (error is AsnContentException or UnsupportedException) { return null; }
        }

        bool IsNamed(ReadOnlyMemory<byte> certificate) =>
            (attributes?.GetValueOrDefault(CertificateAttribute) is not { } current || NamesCertificate(current, certificate.Span, HashAlgorithmName.SHA256)) &&
            (attributes?.GetValueOrDefault(OldCertificateAttribute) is not { } old || NamesCertificate(old, certificate.Span, HashAlgorithmName.SHA1));
    }

    /// <summary>The timestamp is outside the signature, so damage around it says nothing about the signature.</summary>
    private void ReadSignatureTimestamp(AsnReader signer, byte[] signature)
    {
        try
        {
            if (signer.PeekTag().HasSameClassAndValue(Tag1) &&
                ReadAttributes(signer.ReadEncodedValue(), Tag1).GetValueOrDefault(TimestampAttribute) is { } token)
                SignatureTimestamp = Verify(token, hash => CryptographicOperations.HashData(hash, signature), timestamp: true).ToTimestamp();
        }
        catch (Exception error) when (error is AsnContentException or InvalidException)
        {
            SignatureTimestamp = new PdfSignatureTimestamp
            {
                Integrity = PdfSignatureIntegrity.Invalid, IntegrityMessage = "The unsigned part of the signature, where a timestamp is stored, is damaged."
            };
        }
    }

    /// <summary>Sets the signer to the first certificate whose key verifies the signature. Certificates for different keys can
    /// have the same issuer and serial number, so one that fails is not conclusive.</summary>
    private void ChooseSigner(List<ReadOnlyMemory<byte>> candidates, Func<ReadOnlyMemory<byte>, bool> verify)
    {
        if (candidates.Count == 0) throw new UnsupportedException("The signature does not contain the signer's certificate.");
        if (candidates.Count > MaxCandidates) throw new UnsupportedException("Too many certificates match the signer.");
        Exception? invalid = null, undecided = null;
        foreach (var candidate in candidates)
        {
            try
            {
                if (!verify(candidate)) continue;
                Signer = candidate;
                return;
            }
            catch (InvalidException error) { invalid ??= error; }
            catch (Exception error) when (error is UnsupportedException or CryptographicException or PlatformNotSupportedException) { undecided ??= error; }
        }
        ExceptionDispatchInfo.Throw(undecided ?? invalid ?? Mismatch());
    }

    private static InvalidException Mismatch() => new("The signature does not match the signer's certificate.");

    private static string ReadAlgorithm(AsnReader reader, out ReadOnlyMemory<byte>? parameters)
    {
        var sequence = reader.ReadSequence();
        string algorithm = sequence.ReadObjectIdentifier();
        parameters = sequence.HasData ? sequence.ReadEncodedValue() : (ReadOnlyMemory<byte>?)null;
        return algorithm;
    }

    private static HashAlgorithmName Hash(string algorithm) => algorithm switch
    {
        "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
        "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
        "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
        // An attacker can prepare two documents with the same SHA-1 or MD5 hash.
        Sha1 or "1.2.840.113549.2.5" => throw new UnsupportedException("The signature uses SHA-1 or MD5, which no longer protect against changes."),
        _ => throw new UnsupportedException($"Hash algorithm {algorithm} is not supported.")
    };

    private static DateTimeOffset? ReadTime(ReadOnlyMemory<byte> value)
    {
        var reader = new AsnReader(value, AsnEncodingRules.BER);
        try
        {
            return reader.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime) ? reader.ReadUtcTime() : reader.ReadGeneralizedTime();
        }
        // The time is only a claim. A damaged one does not affect the check.
        catch (AsnContentException) { return null; }
    }

    /// <summary>Reads the single value of each attribute. A repeated attribute is ambiguous.</summary>
    private static Dictionary<string, ReadOnlyMemory<byte>?> ReadAttributes(ReadOnlyMemory<byte> encoded, Asn1Tag tag)
    {
        var result = new Dictionary<string, ReadOnlyMemory<byte>?>(StringComparer.Ordinal);
        var set = new AsnReader(encoded, AsnEncodingRules.BER).ReadSetOf(skipSortOrderValidation: true, tag);
        while (set.HasData)
        {
            var attribute = set.ReadSequence();
            string name = attribute.ReadObjectIdentifier();
            var values = attribute.ReadSetOf(skipSortOrderValidation: true);
            if (!values.HasData) continue;
            var value = values.ReadEncodedValue();
            bool repeated = !result.TryAdd(name, value) || values.HasData;
            if (repeated && (name is ContentTypeAttribute or DigestAttribute or CertificateAttribute or OldCertificateAttribute))
                throw new InvalidException("The signature repeats an attribute that must be unique.");
        }
        return result;
    }

    private static byte[] Sort(byte[] attributes)
    {
        var set = new AsnReader(attributes, AsnEncodingRules.BER).ReadSetOf(skipSortOrderValidation: true);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSetOf())
            while (set.HasData)
                try { writer.WriteEncodedValue(set.ReadEncodedValue().Span); }
                // RFC 5652, 5.3 requires DER, and the attributes as stored did not match either.
                catch (ArgumentException) { throw Mismatch(); }
        return writer.Encode();
    }

    private List<ReadOnlyMemory<byte>> FindSigners(AsnReader signer)
    {
        if (signer.PeekTag().HasSameClassAndValue(Tag0))
        {
            byte[] keyId = signer.ReadOctetString(Tag0);
            return Find(certificate =>
            {
                using var loaded = X509CertificateLoader.LoadCertificate(certificate.Span);
                return loaded.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault() is { } id &&
                       id.SubjectKeyIdentifierBytes.Span.SequenceEqual(keyId);
            });
        }
        var identifier = signer.ReadSequence();
        var issuer = identifier.ReadEncodedValue();
        var serial = identifier.ReadIntegerBytes();
        return Find(certificate =>
        {
            var fields = new AsnReader(certificate, AsnEncodingRules.BER).ReadSequence().ReadSequence();
            if (fields.PeekTag().HasSameClassAndValue(Tag0)) fields.ReadEncodedValue();
            if (!fields.ReadIntegerBytes().Span.SequenceEqual(serial.Span)) return false;
            fields.ReadEncodedValue();
            return fields.ReadEncodedValue().Span.SequenceEqual(issuer.Span);
        });

        // An unreadable certificate of someone else must not prevent the check.
        List<ReadOnlyMemory<byte>> Find(Func<ReadOnlyMemory<byte>, bool> matches)
        {
            var found = new List<ReadOnlyMemory<byte>>();
            foreach (var certificate in Certificates)
                try { if (matches(certificate)) found.Add(certificate); }
                catch (Exception error) when (error is AsnContentException or CryptographicException) { }
            return found;
        }
    }

    private static bool NamesCertificate(ReadOnlyMemory<byte> attribute, ReadOnlySpan<byte> certificate, HashAlgorithmName hash)
    {
        // ESSCertID and ESSCertIDv2, RFC 5035. The first entry names the signer's certificate. The old form fixes SHA-1.
        // That is still enough here: another certificate would need the same hash as an existing one.
        var id = new AsnReader(attribute, AsnEncodingRules.BER).ReadSequence().ReadSequence().ReadSequence();
        if (id.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence)) hash = ReadAlgorithm(id, out _) is var algorithm && algorithm == Sha1 ? HashAlgorithmName.SHA1 : Hash(algorithm);
        return id.ReadOctetString().AsSpan().SequenceEqual(CryptographicOperations.HashData(hash, certificate));
    }

    private static AsnReader OpenTimestamp(byte[] content, out AsnReader imprint)
    {
        var info = new AsnReader(content, AsnEncodingRules.BER).ReadSequence();
        info.ReadInteger();
        info.ReadObjectIdentifier();
        imprint = info.ReadSequence();
        return info;
    }

    private void ReadTimestampTime(byte[] content)
    {
        var info = OpenTimestamp(content, out _);
        info.ReadInteger();
        TimestampTime = info.ReadGeneralizedTime();
    }

    private static void CheckImprint(byte[] content, Func<HashAlgorithmName, byte[]> hashContent)
    {
        OpenTimestamp(content, out var imprint);
        var hash = Hash(ReadAlgorithm(imprint, out _));
        if (!imprint.ReadOctetString().AsSpan().SequenceEqual(hashContent(hash)))
            throw new InvalidException("The timestamp was made for different content.");
    }

    /// <summary>Verifies the signature over <paramref name="data"/>, or over a finished <paramref name="digest"/>.</summary>
    private static bool VerifyHash(ReadOnlyMemory<byte> certificate, string algorithm, ReadOnlyMemory<byte>? parameters,
        HashAlgorithmName digestHash, byte[]? data, byte[]? digest, byte[] signature)
    {
        using var loaded = X509CertificateLoader.LoadCertificate(certificate.Span);
        var hash = algorithm switch
        {
            "1.2.840.113549.1.1.11" or "1.2.840.10045.4.3.2" => HashAlgorithmName.SHA256,
            "1.2.840.113549.1.1.12" or "1.2.840.10045.4.3.3" => HashAlgorithmName.SHA384,
            "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.4" => HashAlgorithmName.SHA512,
            RsaPss => ReadPssHash(parameters),
            RsaKey or EcKey => digestHash,
            _ => throw new UnsupportedException($"Signature algorithm {algorithm} is not supported.")
        };
        if (digest is not null && hash != digestHash) throw new InvalidException("The signature names two different hash algorithms.");
        byte[] signedHash = digest ?? CryptographicOperations.HashData(hash, data!);

        if (algorithm.StartsWith("1.2.840.10045.", StringComparison.Ordinal))
        {
            if (loaded.PublicKey.Oid.Value != EcKey) throw Mismatch();
            using var ec = loaded.GetECDsaPublicKey() ?? throw new CryptographicException();
            return ec.VerifyHash(signedHash, signature, DSASignatureFormat.Rfc3279DerSequence);
        }
        // A certificate can restrict its RSA key to PSS. .NET returns no key object for that identifier.
        if (loaded.PublicKey.Oid.Value != RsaKey && (loaded.PublicKey.Oid.Value != RsaPss || algorithm != RsaPss)) throw Mismatch();
        using var rsa = ImportRsa(loaded);
        if (rsa.KeySize is < MinRsaBits or > 16384) throw new UnsupportedException($"An RSA key of {rsa.KeySize} bits is not supported.");
        return rsa.VerifyHash(signedHash, signature, hash, algorithm == RsaPss ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);
    }

    private static RSA ImportRsa(X509Certificate2 certificate)
    {
        var rsa = RSA.Create();
        try { rsa.ImportRSAPublicKey(certificate.PublicKey.EncodedKeyValue.RawData, out _); }
        catch { rsa.Dispose(); throw; }
        return rsa;
    }

    /// <summary>Whether the certificate has an RSA or elliptic curve key that is short enough to be broken.</summary>
    internal static bool HasShortKey(X509Certificate2 certificate)
    {
        if (certificate.PublicKey.Oid.Value == EcKey)
        {
            using var ec = certificate.GetECDsaPublicKey() ?? throw new CryptographicException();
            return ec.KeySize < 224;
        }
        if (certificate.PublicKey.Oid.Value is not (RsaKey or RsaPss)) return false;
        using var rsa = ImportRsa(certificate);
        return rsa.KeySize < MinRsaBits;
    }

    private static HashAlgorithmName ReadPssHash(ReadOnlyMemory<byte>? parameters)
    {
        var (hash, mask, salt) = ReadPss(parameters);
        var name = Hash(hash);
        int size = name == HashAlgorithmName.SHA256 ? 32 : name == HashAlgorithmName.SHA384 ? 48 : 64;
        // .NET verifies only this combination.
        if (mask != hash || salt != size) throw new UnsupportedException("The RSA-PSS settings are not supported.");
        return name;
    }

    /// <summary>Whether a certificate is signed with an algorithm that still protects against forgery.</summary>
    internal static bool IsStronglySigned(ReadOnlyMemory<byte> certificate)
    {
        try
        {
            var fields = new AsnReader(certificate, AsnEncodingRules.BER).ReadSequence();
            fields.ReadEncodedValue();
            string algorithm = ReadAlgorithm(fields, out var parameters);
            if (algorithm != RsaPss) return StrongSignatures.Contains(algorithm);
            var (hash, mask, _) = ReadPss(parameters);
            Hash(hash);
            Hash(mask);
            return true;
        }
        catch (Exception error) when (error is AsnContentException or UnsupportedException) { return false; }
    }

    private static (string Hash, string Mask, BigInteger Salt) ReadPss(ReadOnlyMemory<byte>? parameters)
    {
        // RFC 4055, 3.1. An omitted entry means SHA-1 or a salt of 20 bytes.
        var values = new AsnReader(parameters ?? throw new AsnContentException(), AsnEncodingRules.BER).ReadSequence();
        string hash = Next(Tag0) is { } first ? ReadAlgorithm(first, out _) : Sha1;
        string mask = Sha1;
        if (Next(Tag1) is { } second)
        {
            if (ReadAlgorithm(second, out var inner) != "1.2.840.113549.1.1.8" || inner is not { } maskHash)
                throw new UnsupportedException("The RSA-PSS mask function is not supported.");
            mask = new AsnReader(maskHash, AsnEncodingRules.BER).ReadSequence().ReadObjectIdentifier();
        }
        return (hash, mask, Next(Tag2) is { } third ? third.ReadInteger() : 20);

        AsnReader? Next(Asn1Tag tag) => values.HasData && values.PeekTag().HasSameClassAndValue(tag) ? values.ReadSequence(tag) : null;
    }
}
