using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml;

namespace Blattkern.TrustedLists;

/// <summary>Checks the signature of a trusted list: one enveloped signature over the whole document, as ETSI TS 119 612 requires.</summary>
internal static class XmlSignatureVerifier
{
    private const string Dsig = "http://www.w3.org/2000/09/xmldsig#";
    private const string ExclusiveCanonicalization = "http://www.w3.org/2001/10/xml-exc-c14n#";

    // The list and the properties of the signature. Real lists have exactly these two.
    private const int MaximumReferences = 4;

    /// <summary>Returns null if the document is signed by one of the certificates, otherwise the problem.</summary>
    /// <param name="document">The list.</param>
    /// <param name="signers">The certificates that may sign it.</param>
    /// <param name="signer">The certificate that signed it.</param>
    internal static (EuTrustedListStatus Status, string Message)? Verify(XmlDocument document, IReadOnlyList<ReadOnlyMemory<byte>> signers,
        out ReadOnlyMemory<byte> signer)
    {
        signer = default;
        var signatures = document.GetElementsByTagName("Signature", Dsig);
        if (signatures.Count != 1 || signatures[0] is not XmlElement signature || signature.ParentNode != document.DocumentElement)
            return (EuTrustedListStatus.InvalidSignature, "The list does not have exactly one signature.");
        if (Child(signature, "SignedInfo") is not { } signedInfo || Child(signature, "SignatureValue") is not { } signatureValue)
            return (EuTrustedListStatus.InvalidSignature, "The signature is incomplete.");

        try
        {
            // The list names its signer, but only an announced certificate counts.
            var named = Child(signature, "KeyInfo") is { } keyInfo
                ? keyInfo.GetElementsByTagName("X509Certificate", Dsig).OfType<XmlElement>().Select(element => Convert.FromBase64String(element.InnerText)).ToList()
                : [];
            if (named.Count == 0) return (EuTrustedListStatus.UnsupportedSignature, "The signature does not contain the certificate of its signer.");
            var possible = signers.Where(known => named.Any(certificate => known.Span.SequenceEqual(certificate))).ToList();
            if (possible.Count == 0) return (EuTrustedListStatus.UnknownSigner, "The list is signed with a certificate that is not announced for it.");

            if (Algorithm(Child(signedInfo, "CanonicalizationMethod")) != ExclusiveCanonicalization || HasPrefixList(signedInfo))
                return Unsupported("canonicalization");
            var references = signedInfo.ChildNodes.OfType<XmlElement>().Where(element => Is(element, "Reference")).ToList();
            // The first covers the list. The other protects the properties of the signature itself.
            if (references.Count(reference => reference.GetAttribute("URI").Length == 0 && reference.HasAttribute("URI")) != 1)
                return (EuTrustedListStatus.InvalidSignature, "The signature does not cover the whole list.");
            if (references.Count > MaximumReferences) return (EuTrustedListStatus.InvalidSignature, "The signature has too many references.");

            // Check first that the signer wrote the references, because following them takes the most time.
            using var canonical = new MemoryStream();
            XmlCanonicalizer.Write(signedInfo, null, canonical);
            string? method = Algorithm(Child(signedInfo, "SignatureMethod"));
            byte[] value = Convert.FromBase64String(signatureValue.InnerText);
            bool? isRight = false;
            // The signature can name other certificates too, such as the one of the issuer.
            foreach (var known in possible)
            {
                signer = known;
                using var certificate = X509CertificateLoader.LoadCertificate(known.Span);
                var answer = CheckValue(certificate, method, canonical.ToArray(), value);
                if (answer != false) isRight = answer;
                if (answer == true) break;
            }
            if (isRight is null) return Unsupported(method ?? "signature");
            if (isRight == false) return (EuTrustedListStatus.InvalidSignature, "The signature is wrong.");
            foreach (var reference in references)
                if (CheckReference(document, signature, reference) is { } problem) return problem;
            return null;
        }
        catch (FormatException)
        {
            return (EuTrustedListStatus.InvalidSignature, "The signature is damaged.");
        }
        catch (CryptographicException)
        {
            return (EuTrustedListStatus.InvalidSignature, "The signature is damaged.");
        }
        catch (PlatformNotSupportedException)
        {
            return (EuTrustedListStatus.UnsupportedSignature, "This platform does not support the key of the signature.");
        }
    }

    private static (EuTrustedListStatus, string)? CheckReference(XmlDocument document, XmlElement signature, XmlElement reference)
    {
        var transforms = Child(reference, "Transforms")?.ChildNodes.OfType<XmlElement>().Select(Algorithm).ToList() ?? [];
        string uri = reference.GetAttribute("URI");
        XmlNode target;
        if (uri.Length == 0)
        {
            if (transforms is not [Dsig + "enveloped-signature", ExclusiveCanonicalization]) return Unsupported("transform");
            target = document;
        }
        else
        {
            if (transforms is not [ExclusiveCanonicalization]) return Unsupported("transform");
            var targets = signature.GetElementsByTagName("*").OfType<XmlElement>().Where(element => uri == "#" + element.GetAttribute("Id")).ToList();
            if (targets.Count != 1) return (EuTrustedListStatus.InvalidSignature, "The signature refers to a part that is missing or not unique.");
            target = targets[0];
        }
        if (HasPrefixList(reference)) return Unsupported("transform");
        string? method = Algorithm(Child(reference, "DigestMethod"));
        using HashAlgorithm? hash = method switch
        {
            "http://www.w3.org/2001/04/xmlenc#sha256" => SHA256.Create(),
            "http://www.w3.org/2001/04/xmldsig-more#sha384" => SHA384.Create(),
            "http://www.w3.org/2001/04/xmlenc#sha512" => SHA512.Create(),
            _ => null
        };
        if (hash is null) return Unsupported(method ?? "digest");
        using (var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
            XmlCanonicalizer.Write(target, target == document ? signature : null, stream);
        return Child(reference, "DigestValue") is { } expected && Convert.FromBase64String(expected.InnerText).AsSpan().SequenceEqual(hash.Hash)
            ? null
            : (EuTrustedListStatus.InvalidSignature, "The list was changed after it was signed.");
    }

    /// <summary>Returns null for an algorithm or a key that is unsupported or too weak.</summary>
    private static bool? CheckValue(X509Certificate2 certificate, string? method, byte[] data, byte[] value)
    {
        const string more = "http://www.w3.org/2001/04/xmldsig-more#", more2007 = "http://www.w3.org/2007/05/xmldsig-more#";
        (string Kind, HashAlgorithmName Hash)? algorithm = method switch
        {
            more + "rsa-sha256" => ("RSA", HashAlgorithmName.SHA256),
            more + "rsa-sha384" => ("RSA", HashAlgorithmName.SHA384),
            more + "rsa-sha512" => ("RSA", HashAlgorithmName.SHA512),
            more2007 + "sha256-rsa-MGF1" => ("PSS", HashAlgorithmName.SHA256),
            more2007 + "sha384-rsa-MGF1" => ("PSS", HashAlgorithmName.SHA384),
            more2007 + "sha512-rsa-MGF1" => ("PSS", HashAlgorithmName.SHA512),
            more + "ecdsa-sha256" => ("EC", HashAlgorithmName.SHA256),
            more + "ecdsa-sha384" => ("EC", HashAlgorithmName.SHA384),
            more + "ecdsa-sha512" => ("EC", HashAlgorithmName.SHA512),
            _ => null
        };
        if (algorithm is not var (kind, hash)) return null;
        if (kind == "EC")
        {
            using var ec = GetEcKey(certificate);
            return ec is { KeySize: >= 256 } ? ec.VerifyData(data, value, hash, DSASignatureFormat.IeeeP1363FixedFieldConcatenation) : null;
        }
        using var rsa = GetRsaKey(certificate, kind == "PSS");
        return rsa is { KeySize: >= 2048 } ? rsa.VerifyData(data, value, hash, kind == "PSS" ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1) : null;
    }

    private static ECDsa? GetEcKey(X509Certificate2 certificate)
    {
        try { return certificate.GetECDsaPublicKey(); }
        // The platform does not know the curve.
        catch (CryptographicException) { return null; }
    }

    /// <summary>.NET does not return a key that is only for RSA-PSS, such as the one of Germany's list.</summary>
    private static RSA? GetRsaKey(X509Certificate2 certificate, bool isPss)
    {
        if (certificate.PublicKey.Oid.Value != "1.2.840.113549.1.1.10") return certificate.GetRSAPublicKey();
        if (!isPss) return null;
        var rsa = RSA.Create();
        rsa.ImportRSAPublicKey(certificate.PublicKey.EncodedKeyValue.RawData, out _);
        return rsa;
    }

    private static (EuTrustedListStatus, string) Unsupported(string what) =>
        (EuTrustedListStatus.UnsupportedSignature, $"The signature uses something that is not supported: {what}.");

    private static bool HasPrefixList(XmlElement element) => element.GetElementsByTagName("InclusiveNamespaces", ExclusiveCanonicalization).Count > 0;

    private static bool Is(XmlElement element, string name) => element.LocalName == name && element.NamespaceURI == Dsig;

    private static XmlElement? Child(XmlElement parent, string name) => parent.ChildNodes.OfType<XmlElement>().FirstOrDefault(element => Is(element, name));

    private static string? Algorithm(XmlElement? element) => element?.GetAttribute("Algorithm");
}
