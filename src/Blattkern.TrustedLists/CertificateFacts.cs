using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Blattkern.TrustedLists;

/// <summary>What a certificate says about itself.</summary>
internal sealed class CertificateFacts
{
    // ETSI EN 319 412-5.
    private const string Statement = "0.4.0.1862.1.";

    internal bool IsStatedQualified { get; }
    internal bool IsStatedOnDevice { get; }
    /// <summary>1 for signatures, 2 for seals and 3 for websites. Only 0 if the certificate states other types.</summary>
    internal HashSet<int> Types { get; } = [];
    internal HashSet<string> Policies { get; } = [];
    internal HashSet<string>? ExtendedUsages { get; }
    internal HashSet<string> SubjectAttributes { get; } = [];
    internal X509KeyUsageFlags? KeyUsage { get; }
    internal DateTimeOffset NotBefore { get; }

    /// <summary>Reads the extensions. Throws <see cref="AsnContentException"/> or
    /// <see cref="System.Security.Cryptography.CryptographicException"/> if one is damaged.</summary>
    internal CertificateFacts(X509Certificate2 certificate)
    {
        bool isForeign = false;
        NotBefore = certificate.NotBefore.ToUniversalTime();
        foreach (var part in certificate.SubjectName.EnumerateRelativeDistinguishedNames())
        {
            var attributes = new AsnReader(part.RawData, AsnEncodingRules.DER).ReadSetOf();
            while (attributes.HasData) SubjectAttributes.Add(attributes.ReadSequence().ReadObjectIdentifier());
        }
        foreach (var extension in certificate.Extensions)
            switch (extension)
            {
                case X509KeyUsageExtension usage:
                    KeyUsage = usage.KeyUsages;
                    break;
                case X509EnhancedKeyUsageExtension usage:
                    ExtendedUsages = [.. usage.EnhancedKeyUsages.Cast<Oid>().Select(entry => entry.Value!)];
                    break;
                case { Oid.Value: "2.5.29.32" }:
                    var policies = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
                    while (policies.HasData) Policies.Add(policies.ReadSequence().ReadObjectIdentifier());
                    break;
                case { Oid.Value: "1.3.6.1.5.5.7.1.3" }:
                    var statements = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
                    while (statements.HasData)
                    {
                        var statement = statements.ReadSequence();
                        switch (statement.ReadObjectIdentifier())
                        {
                            case Statement + "1":
                                IsStatedQualified = true;
                                break;
                            case Statement + "4":
                                IsStatedOnDevice = true;
                                break;
                            // The certificate is qualified under the law of certain countries instead of the EU regulation.
                            case Statement + "7":
                                isForeign = true;
                                break;
                            case Statement + "6" when statement.HasData:
                                var types = statement.ReadSequence();
                                while (types.HasData)
                                    if (types.ReadObjectIdentifier() is { } type && type.StartsWith(Statement + "6.", StringComparison.Ordinal) &&
                                        type[^1] is >= '1' and <= '3' && type.Length == Statement.Length + 3)
                                        Types.Add(type[^1] - '0');
                                if (Types.Count == 0) Types.Add(0);
                                break;
                        }
                    }
                    break;
            }
        if (isForeign) IsStatedQualified = false;
    }

    /// <summary>Returns null if a criterion that this package does not know decides.</summary>
    internal bool? Matches(Criterion criterion)
    {
        switch (criterion)
        {
            case KeyUsageCriterion usage:
                if (KeyUsage is not { } flags) return false;
                bool isKnown = true;
                foreach (var (name, value) in usage.Bits)
                    if (Flag(name) is not { } flag) isKnown = false;
                    else if ((flags & flag) != 0 != value) return false;
                return isKnown ? true : null;
            case PolicyCriterion policies:
                return policies.Policies.All(Policies.Contains);
            case ExtendedUsageCriterion usages:
                return ExtendedUsages is not null && usages.Usages.All(ExtendedUsages.Contains);
            case SubjectCriterion subject:
                return subject.Attributes.All(SubjectAttributes.Contains);
            case CriteriaGroup group:
                var results = group.Members.Select(Matches).ToList();
                return group.Assert switch
                {
                    "all" => results.Contains(false) ? false : results.Contains(null) ? null : true,
                    "atLeastOne" => results.Contains(true) ? true : results.Contains(null) ? null : false,
                    "none" => results.Contains(true) ? false : results.Contains(null) ? null : true,
                    _ => null
                };
            default:
                return null;
        }
    }

    private static X509KeyUsageFlags? Flag(string name) => name switch
    {
        "digitalSignature" => X509KeyUsageFlags.DigitalSignature,
        "nonRepudiation" => X509KeyUsageFlags.NonRepudiation,
        "keyEncipherment" => X509KeyUsageFlags.KeyEncipherment,
        "dataEncipherment" => X509KeyUsageFlags.DataEncipherment,
        "keyAgreement" => X509KeyUsageFlags.KeyAgreement,
        "keyCertSign" => X509KeyUsageFlags.KeyCertSign,
        "crlSign" => X509KeyUsageFlags.CrlSign,
        "encipherOnly" => X509KeyUsageFlags.EncipherOnly,
        "decipherOnly" => X509KeyUsageFlags.DecipherOnly,
        _ => null
    };
}
