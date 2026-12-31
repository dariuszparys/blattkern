using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;

namespace Blattkern.TrustedLists;

/// <summary>A pointer to another list, and the certificates that may sign it.</summary>
internal sealed record ListPointer(string Territory, string Location, List<ReadOnlyMemory<byte>> Signers);

/// <summary>A certificate that identifies a service. Another certificate with the same name and key identifies it too.</summary>
internal sealed record ServiceIdentity(ReadOnlyMemory<byte> Certificate, string Key, string Issuer);

/// <summary>What a list says about a service from a time on. The status is null if the service had another type then.</summary>
internal sealed record ServiceState(string? Status, DateTimeOffset Start, FrozenSet<string> Purposes, List<QualificationRule> Rules);

/// <summary>Qualifiers for the certificates that match. A null criterion is one that this package does not know.</summary>
internal sealed record QualificationRule(Criterion Criterion, FrozenSet<string> Qualifiers, bool IsCritical);

internal abstract record Criterion;
internal sealed record CriteriaGroup(string Assert, List<Criterion> Members) : Criterion;
internal sealed record KeyUsageCriterion(List<(string Name, bool Value)> Bits) : Criterion;
internal sealed record PolicyCriterion(List<string> Policies) : Criterion;
internal sealed record ExtendedUsageCriterion(List<string> Usages) : Criterion;
internal sealed record SubjectCriterion(List<string> Attributes) : Criterion;
internal sealed record UnknownCriterion : Criterion;

internal sealed record TrustedService(bool IsTimestampService, string? Provider, string? Name, List<ServiceIdentity> Identities, bool IsComplete,
    List<ServiceState> States);

/// <summary>Reads the parts of a trusted list (ETSI TS 119 612, version 6) that matter for signatures.</summary>
internal sealed class TrustedListDocument
{
    internal const string InfoPrefix = "http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/";
    private const string Tsl = "http://uri.etsi.org/02231/v2#";
    private const string Additional = "http://uri.etsi.org/02231/v2/additionaltypes#";
    private const string Qualifications = "http://uri.etsi.org/TrstSvc/SvcInfoExt/eSigDir-1999-93-EC-TrustedList/#";
    private const string ServiceTypes = "http://uri.etsi.org/TrstSvc/Svctype/";
    private const string ListMimeType = "application/vnd.etsi.tsl+xml";

    // Germany's list has 6.5 MB and 13 levels at the end of 2026.
    internal const int MaximumLength = 64 * 1024 * 1024;
    private const int MaximumDepth = 100;
    // Real lists have up to eight on one element.
    private const int MaximumAttributes = 100;

    internal required EuTrustedListFile File { get; init; }
    internal required XmlDocument Xml { get; init; }
    internal required string Territory { get; init; }
    internal required bool IsListOfLists { get; init; }
    internal required string Version { get; init; }
    internal long? SequenceNumber { get; private init; }
    internal DateTimeOffset? IssueDate { get; private init; }
    internal DateTimeOffset? NextUpdate { get; private init; }
    /// <summary>What is wrong with the head of the list. This matters only after its signature was verified.</summary>
    internal string? Problem { get; private init; }
    internal List<string> SchemeInformation { get; private init; } = [];

    /// <summary>Reads the head of a list. Throws <see cref="XmlException"/> or <see cref="FormatException"/>.</summary>
    internal static TrustedListDocument Read(EuTrustedListFile file)
    {
        if (file.Content.Length > MaximumLength) throw new FormatException("The file is too large.");
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        // The standard requires UTF-8.
        string text;
        try { text = new UTF8Encoding(false, true).GetString(file.Content.Span); }
        catch (DecoderFallbackException) { throw new FormatException("The file is not in UTF-8."); }
        if (text.StartsWith('\uFEFF')) text = text[1..];
        // The platform needs quadratic time for the namespaces of one element. A tag cannot contain another "<".
        foreach (var part in text.AsSpan().Split('<'))
            if (text.AsSpan(part).Count("xmlns") > MaximumAttributes) throw new FormatException("The file declares too many namespaces.");
        using (var check = XmlReader.Create(new StringReader(text), settings))
            while (check.Read())
                if (check.Depth > MaximumDepth) throw new FormatException("The file is nested too deeply.");
                else if (check.AttributeCount > MaximumAttributes) throw new FormatException("The file has an element with too many attributes.");
        var xml = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        using (var reader = XmlReader.Create(new StringReader(text), settings)) xml.Load(reader);

        var root = xml.DocumentElement!;
        if (root.LocalName != "TrustServiceStatusList" || root.NamespaceURI != Tsl || Child(root, "SchemeInformation") is not { } scheme)
            throw new FormatException("The file is not a trusted list.");
        string? problem = null;
        long? sequence = long.TryParse(Text(scheme, "TSLSequenceNumber"), NumberStyles.None, CultureInfo.InvariantCulture, out long number) ? number : null;
        if (sequence is null) problem = "The list has no valid sequence number.";
        var issueDate = ReadDate(Text(scheme, "ListIssueDateTime"));
        if (issueDate is null) problem = "The list does not say when it was issued.";
        string? due = Child(scheme, "NextUpdate") is { } next ? Text(next, "dateTime") : null;
        var nextUpdate = ReadDate(due);
        if (due is not null && nextUpdate is null) problem = "The list has a wrong date for the next update.";
        return new TrustedListDocument
        {
            File = file,
            Xml = xml,
            Territory = Text(scheme, "SchemeTerritory") ?? "",
            IsListOfLists = Text(scheme, "TSLType")?.EndsWith("/EUlistofthelists", StringComparison.Ordinal) == true,
            Version = Text(scheme, "TSLVersionIdentifier") ?? "",
            SequenceNumber = sequence,
            IssueDate = issueDate,
            NextUpdate = nextUpdate,
            Problem = problem,
            SchemeInformation = Child(scheme, "SchemeInformationURI") is { } information ? [.. Children(information, "URI").Select(uri => uri.InnerText.Trim())] : []
        };

        static DateTimeOffset? ReadDate(string? date)
        {
            try { return date is null ? null : ReadTime(date); }
            catch (FormatException) { return null; }
        }
    }

    internal List<ListPointer> ReadPointers()
    {
        var result = new List<ListPointer>();
        if (Child(Xml.DocumentElement!, "SchemeInformation") is not { } scheme || Child(scheme, "PointersToOtherTSL") is not { } pointers) return result;
        foreach (var pointer in Children(pointers, "OtherTSLPointer"))
        {
            var information = Child(pointer, "AdditionalInformation");
            if (information is null || Text(pointer, "TSLLocation") is not { } location) continue;
            var entries = Children(information, "OtherInformation").SelectMany(other => other.ChildNodes.OfType<XmlElement>()).ToList();
            string? territory = entries.FirstOrDefault(entry => Is(entry, "SchemeTerritory", Tsl))?.InnerText.Trim();
            string? type = entries.FirstOrDefault(entry => Is(entry, "MimeType", Additional))?.InnerText.Trim();
            if (territory is null || type != ListMimeType) continue;
            var signers = Child(pointer, "ServiceDigitalIdentities") is { } identities
                ? identities.GetElementsByTagName("X509Certificate", Tsl).OfType<XmlElement>()
                    .Select(certificate => ReadBase64(certificate.InnerText)).Where(certificate => !certificate.IsEmpty).ToList()
                : [];
            result.Add(new ListPointer(territory, location, signers));
        }
        return result;
    }

    /// <summary>Reads the services that issue qualified certificates or qualified timestamps. One that is not complete has a certificate that
    /// this platform cannot read.</summary>
    internal List<TrustedService> ReadServices()
    {
        var result = new List<TrustedService>();
        if (Child(Xml.DocumentElement!, "TrustServiceProviderList") is not { } providers) return result;
        foreach (var provider in Children(providers, "TrustServiceProvider"))
        {
            string? name = Child(provider, "TSPInformation") is { } company ? ReadName(company, "TSPName") : null;
            if (Child(provider, "TSPServices") is not { } services) continue;
            foreach (var service in Children(services, "TSPService"))
            {
                if (Child(service, "ServiceInformation") is not { } information) continue;
                var read = Child(information, "ServiceDigitalIdentity") is { } identity
                    ? identity.GetElementsByTagName("X509Certificate", Tsl).OfType<XmlElement>().Select(ReadIdentity).ToList()
                    : [];
                var identities = read.OfType<ServiceIdentity>().ToList();
                List<XmlElement> elements = [information, .. Child(service, "ServiceHistory") is { } history ? Children(history, "ServiceHistoryInstance") : []];
                // A service can have had another type before.
                foreach (string type in new[] { "CA/QC", "TSA/QTST" })
                {
                    if (!elements.Any(element => HasType(element, type))) continue;
                    var states = elements.Select(element => HasType(element, type) ? ReadState(element)
                        : new ServiceState(null, ReadTime(Text(element, "StatusStartingTime") ?? ""), FrozenSet<string>.Empty, []));
                    result.Add(new TrustedService(type == "TSA/QTST", name, ReadName(information, "ServiceName"), identities, identities.Count > 0 && identities.Count == read.Count,
                        // If two states start at the same time, the first one in the list is the newer one.
                        [.. states.OrderByDescending(state => state.Start)]));
                }
            }
        }
        return result;

        static bool HasType(XmlElement element, string type) => Text(element, "ServiceTypeIdentifier") == ServiceTypes + type;
    }

    /// <summary>Identifies a certificate by its subject and key.</summary>
    internal static string IdentityKey(X509Certificate2 certificate) =>
        NameKey(certificate.SubjectName) + "\n" + Convert.ToHexString(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));

    /// <summary>A name without differences in case, spaces and text encoding, which RFC 5280 ignores too.</summary>
    internal static string NameKey(X500DistinguishedName name) =>
        string.Join(' ', name.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <summary>Returns nothing for a damaged value, so that it affects only one country.</summary>
    private static ReadOnlyMemory<byte> ReadBase64(string text)
    {
        try { return Convert.FromBase64String(text); }
        catch (FormatException) { return default; }
    }

    private static ServiceIdentity? ReadIdentity(XmlElement element)
    {
        try
        {
            byte[] encoded = Convert.FromBase64String(element.InnerText);
            using var certificate = X509CertificateLoader.LoadCertificate(encoded);
            return new ServiceIdentity(encoded, IdentityKey(certificate), NameKey(certificate.IssuerName));
        }
        // One certificate that the platform cannot read must not hide the others.
        catch (Exception error) when (error is CryptographicException or FormatException) { return null; }
    }

    private static ServiceState ReadState(XmlElement element)
    {
        var purposes = new HashSet<string>(StringComparer.Ordinal);
        var rules = new List<QualificationRule>();
        if (Child(element, "ServiceInformationExtensions") is { } extensions)
            foreach (var extension in Children(extensions, "Extension"))
            {
                bool isCritical = extension.GetAttribute("Critical") is "true" or "1";
                foreach (var content in extension.ChildNodes.OfType<XmlElement>())
                    if (Is(content, "AdditionalServiceInformation", Tsl))
                    {
                        if (Text(content, "URI") is { } uri && uri.StartsWith(InfoPrefix, StringComparison.Ordinal)) purposes.Add(uri[InfoPrefix.Length..]);
                    }
                    else if (Is(content, "Qualifications", Qualifications))
                        foreach (var rule in Children(content, "QualificationElement", Qualifications)) rules.Add(ReadRule(rule, isCritical));
                    // These two do not limit the service. Any other critical extension must be understood, so the answer is unclear.
                    else if (isCritical && !Is(content, "ExpiredCertsRevocationInfo", Tsl) && content.LocalName != "TakenOverBy")
                        rules.Add(new QualificationRule(new UnknownCriterion(), FrozenSet<string>.Empty, true));
            }
        string status = Text(element, "ServiceStatus") ?? "";
        return new ServiceState(status[(status.LastIndexOf('/') + 1)..], ReadTime(Text(element, "StatusStartingTime") ?? ""), purposes.ToFrozenSet(), rules);
    }

    private static QualificationRule ReadRule(XmlElement element, bool isCritical)
    {
        var qualifiers = Child(element, "Qualifiers", Qualifications) is { } list
            ? Children(list, "Qualifier", Qualifications).Select(qualifier => qualifier.GetAttribute("uri").Trim())
                .Select(uri => uri.StartsWith(InfoPrefix, StringComparison.Ordinal) ? uri[InfoPrefix.Length..] : uri)
            : [];
        return new QualificationRule(Child(element, "CriteriaList", Qualifications) is { } criteria ? ReadCriteria(criteria) : new UnknownCriterion(),
            qualifiers.ToFrozenSet(), isCritical);
    }

    private static CriteriaGroup ReadCriteria(XmlElement element)
    {
        var members = new List<Criterion>();
        foreach (var member in element.ChildNodes.OfType<XmlElement>())
            switch (member.LocalName)
            {
                case "Description":
                    break;
                case "KeyUsage" when Holds(member, "KeyUsageBit", Qualifications):
                    members.Add(new KeyUsageCriterion([.. Children(member, "KeyUsageBit", Qualifications)
                        .Select(bit => (bit.GetAttribute("name"), bit.InnerText.Trim() is "true" or "1"))]));
                    break;
                case "PolicySet" when Holds(member, "PolicyIdentifier", Qualifications):
                    members.Add(new PolicyCriterion([.. Children(member, "PolicyIdentifier", Qualifications).Select(ReadIdentifier)]));
                    break;
                case "CriteriaList":
                    members.Add(ReadCriteria(member));
                    break;
                case "otherCriteriaList" when member.ChildNodes.OfType<XmlElement>().Any():
                    foreach (var other in member.ChildNodes.OfType<XmlElement>())
                        members.Add(other.LocalName switch
                        {
                            "ExtendedKeyUsage" when Holds(other, "KeyPurposeId", Additional) => new ExtendedUsageCriterion([.. Children(other, "KeyPurposeId", Additional).Select(ReadIdentifier)]),
                            "CertSubjectDNAttribute" when Holds(other, "AttributeOID", Additional) => new SubjectCriterion([.. Children(other, "AttributeOID", Additional).Select(ReadIdentifier)]),
                            _ => new UnknownCriterion()
                        });
                    break;
                default:
                    members.Add(new UnknownCriterion());
                    break;
            }
        // A rule without a condition would apply to every certificate, so do not guess.
        if (members.Count == 0) members.Add(new UnknownCriterion());
        return new CriteriaGroup(element.GetAttribute("assert"), members);
    }

    /// <summary>Reads an object identifier. The standard has urn:oid:1.2.3, and lists use 1.2.3 and oid:1.2.3 too.</summary>
    private static string ReadIdentifier(XmlElement element)
    {
        string value = (element.ChildNodes.OfType<XmlElement>().FirstOrDefault(child => child.LocalName == "Identifier") ?? element).InnerText.Trim();
        if (value.StartsWith("urn:", StringComparison.OrdinalIgnoreCase)) value = value[4..];
        return value.StartsWith("oid:", StringComparison.OrdinalIgnoreCase) ? value[4..].Trim() : value;
    }

    private static string? ReadName(XmlElement parent, string name)
    {
        var names = Child(parent, name) is { } list ? Children(list, "Name").ToList() : [];
        return (names.FirstOrDefault(entry => entry.GetAttribute("xml:lang").Equals("en", StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault())?.InnerText.Trim();
    }

    /// <summary>Reads a time. Without an offset it is in UTC, as the standard requires, and not in the time zone of this computer.</summary>
    private static DateTimeOffset ReadTime(string value)
    {
        bool hasOffset = value.EndsWith('Z') || (value.Length > 6 && value[^6] is '+' or '-' && value[^3] == ':');
        if (!hasOffset) value += "Z";
        // XML Schema has 24:00:00 for the end of a day, also with a fraction of zeros. .NET 11 reads it, .NET 10 refuses it.
        bool endOfDay = value.IndexOf("T24:00:00", StringComparison.Ordinal) == 10 &&
            (value[19] != '.' || value.AsSpan(20).TrimStart('0') is ['Z' or '+' or '-', ..]);
        if (endOfDay) value = value.Replace("T24:", "T00:", StringComparison.Ordinal);
        else if (value.StartsWith("24:", StringComparison.Ordinal)) throw new FormatException("A time has no date.");
        try { return XmlConvert.ToDateTimeOffset(value).AddDays(endOfDay ? 1 : 0); }
        catch (ArgumentOutOfRangeException error) { throw new FormatException("A time is out of range.", error); }
    }

    /// <summary>Whether the element has children, and all of them have this name.</summary>
    private static bool Holds(XmlElement parent, string name, string space) =>
        parent.ChildNodes.OfType<XmlElement>().Any() && parent.ChildNodes.OfType<XmlElement>().All(element => Is(element, name, space));

    private static bool Is(XmlElement element, string name, string space) => element.LocalName == name && element.NamespaceURI == space;

    private static IEnumerable<XmlElement> Children(XmlElement parent, string name, string space = Tsl) =>
        parent.ChildNodes.OfType<XmlElement>().Where(element => Is(element, name, space));

    private static XmlElement? Child(XmlElement parent, string name, string space = Tsl) => Children(parent, name, space).FirstOrDefault();

    private static string? Text(XmlElement parent, string name) => Child(parent, name)?.InnerText.Trim();
}
