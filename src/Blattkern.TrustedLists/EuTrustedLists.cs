using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml;

namespace Blattkern.TrustedLists;

/// <summary>The verified EU trusted lists. They name the services that issue qualified certificates in each country.</summary>
/// <remarks>An instance never uses the network by itself. Open the lists again after new ones are published.
/// Several threads can use one instance.</remarks>
public sealed class EuTrustedLists
{
    /// <summary>The European Commission's publication that names the <see cref="OfficialJournalCertificates"/>.</summary>
    public const string OfficialJournalLocation = "https://eur-lex.europa.eu/eli/C/2026/1944/oj";

    private const int MaximumIssuers = 32;
    private const int MaximumChains = 16;
    private const int MaximumPathSteps = 1000;
    private const int MaximumPathLength = 10;

    private static readonly Lazy<IReadOnlyList<ReadOnlyMemory<byte>>> SharedCertificates = new(ReadOfficialJournal);

    private List<EuTrustedListInfo> infos = [];
    private readonly EuTrustedListInfo listOfLists;
    private readonly Dictionary<string, EuTrustedListInfo> countries = new(StringComparer.Ordinal);
    // Services by the name of their certificate.
    private readonly Dictionary<string, List<ListedService>> services = new(StringComparer.Ordinal);

    // Countries with a service that this platform cannot recognize.
    private readonly HashSet<string> incomplete = new(StringComparer.Ordinal);
    private readonly HashSet<string> incompleteTimestamps = new(StringComparer.Ordinal);

    private sealed record ListedService(EuTrustedListInfo List, TrustedService Service, ServiceIdentity Identity);

    private readonly bool acceptsExpired;
    // Without a fixed time, a list can expire while the application uses it.
    private TimeProvider? clock;

    private EuTrustedLists(EuTrustedListInfo listOfLists, EuTrustedListOptions options)
    {
        this.listOfLists = listOfLists;
        acceptsExpired = options.AcceptExpiredLists;
        clock = options.Time is null ? TimeProvider.System : null;
    }

    /// <summary>The DER-encoded certificates from the Official Journal of the European Union, C/2026/1944 of 15 April 2026. One of them signs the
    /// list of trusted lists.</summary>
    public static IReadOnlyList<ReadOnlyMemory<byte>> OfficialJournalCertificates => SharedCertificates.Value;

    /// <summary>The list of trusted lists first, then every country that it names. A country with a problem stays in this list and does not
    /// affect the others. Unless <see cref="EuTrustedListOptions.Time"/> was set, a list that expired in the meantime is shown as expired.</summary>
    public IReadOnlyList<EuTrustedListInfo> Lists => infos.Select(Refresh).ToList().AsReadOnly();

    /// <summary>The names of the files that were not used, each with the reason. For a file that <see cref="Lists"/> names, its status there
    /// gives the reason instead.</summary>
    public IReadOnlyDictionary<string, string> UnusedFiles { get; private init; } = new Dictionary<string, string>();

    /// <summary>Verifies the lists and reads the services in them.</summary>
    /// <param name="files">The list of trusted lists and any number of country lists, in any order. After the certificates in the Official
    /// Journal changed, older issues of the list of trusted lists (pivot lists) can be needed too.</param>
    /// <param name="options">How to verify the lists.</param>
    /// <param name="cancellationToken">Cancels the work before the next list.</param>
    /// <remarks>A list with a problem does not raise an exception. <see cref="Lists"/> gives the reason.</remarks>
    public static EuTrustedLists Open(IEnumerable<EuTrustedListFile> files, EuTrustedListOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        options ??= new EuTrustedListOptions();
        var time = options.Time ?? DateTimeOffset.UtcNow;
        // Two files can have the same name.
        var unused = new Dictionary<EuTrustedListFile, string>(ReferenceEqualityComparer.Instance);
        var unusedNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var countryFiles = new Dictionary<string, List<EuTrustedListFile>>(StringComparer.Ordinal);
        var listsOfLists = new List<TrustedListDocument>();
        foreach (var file in files.Select(file => file with { }))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Keep only one parsed country list in memory at a time.
            if (TryRead(file, out var document, out string? problem))
            {
                if (document!.IsListOfLists) listsOfLists.Add(document);
                else if (countryFiles.TryGetValue(document.Territory, out var known)) known.Add(file);
                else countryFiles[document.Territory] = [file];
            }
            else unused[file] = problem!;
        }

        var (current, information) = FindListOfLists(listsOfLists, options, time, unused);
        var infos = new List<EuTrustedListInfo> { information };
        var result = new EuTrustedLists(information, options) { infos = infos, UnusedFiles = unusedNames.AsReadOnly() };
        foreach (var pointers in current is null ? [] : current.ReadPointers().Where(pointer => pointer.Territory != "EU").GroupBy(pointer => pointer.Territory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            countryFiles.Remove(pointers.Key, out var candidates);
            candidates ??= [];
            var (list, info) = FindCountryList(pointers.Key, pointers.First().Location, [.. pointers.SelectMany(pointer => pointer.Signers)], candidates, options, time, unused);
            if (list is not null)
                try
                {
                    foreach (var service in list.ReadServices())
                    {
                        if (!service.IsComplete) (service.IsTimestampService ? result.incompleteTimestamps : result.incomplete).Add(info.Territory);
                        foreach (var identity in service.Identities)
                        {
                            string name = identity.Key[..identity.Key.LastIndexOf('\n')];
                            if (!result.services.TryGetValue(name, out var entries)) result.services[name] = entries = [];
                            entries.Add(new ListedService(info, service, identity));
                        }
                    }
                }
                catch (FormatException error)
                {
                    info = info with { Status = EuTrustedListStatus.Unreadable, Message = "The list is genuine but cannot be read: " + error.Message };
                }
            infos.Add(info);
            result.countries[info.Territory] = info;
        }
        foreach (var file in countryFiles.Values.SelectMany(left => left))
            unused[file] = current is null ? "Without the list of trusted lists, no other list can be verified." : "The list of trusted lists does not name this list.";
        foreach (var (file, reason) in unused) unusedNames[file.Name] = reason;
        return result;
    }

    /// <summary>Checks a signature against the lists.</summary>
    /// <param name="signature">The signature. Check its <see cref="PdfSignature.Integrity"/> and
    /// <see cref="PdfSignature.CoversWholeDocument"/> too.</param>
    /// <param name="options">How to check trust. The services in the lists are trusted in addition to the certificates that this names.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <remarks>If <see cref="PdfTrustOptions.Time"/> is not set, a trusted timestamp gives the time for both answers, also if only
    /// <paramref name="options"/> make its service trusted. This uses the network only if <see cref="PdfTrustOptions.CheckRevocation"/> is set.</remarks>
    public EuSignatureCheck CheckSignature(PdfSignature signature, PdfTrustOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signature);
        options ??= new PdfTrustOptions();
        IEnumerable<ReadOnlyMemory<byte>> all = [.. signature.Certificates, .. signature.Timestamp?.Certificates ?? [], .. options.IntermediateCertificates];
        // The platform needs long to handle thousands of certificates, so offer only those that can matter.
        var issuers = FindIssuers(all.Concat(signature.SignerCertificate is { } own ? [own] : []));
        var trusted = issuers.Where(listed => !listed.Service.IsTimestampService).Select(listed => listed.Identity.Certificate).ToList();
        // A service for certificates must not vouch for a time, and neither must a timestamping service without the status at that time.
        var timestamping = issuers.Where(listed => listed.Service.IsTimestampService && signature.Timestamp?.Time is { } stamped &&
                !IsClosed(listed.List, stamped) && IsActiveAt(listed.Service, stamped))
            .Select(listed => listed.Identity.Certificate).ToList();
        // A listed service above one that had lost its status must not vouch for it either.
        if (timestamping.Count > 0 && signature.Timestamp is { SignerCertificate: { } unit, Time: { } moment } &&
            IsWithdrawn(unit, [.. signature.Timestamp.Certificates, .. options.IntermediateCertificates], moment, cancellationToken)) timestamping.Clear();
        bool isTimestamp = signature.Kind == PdfSignatureKind.DocumentTimestamp;
        // An unrelated authority leads to the right answer, which is that the signer's is unknown. That is only true if its list can be used.
        if (trusted.Count == 0 && !IsListMissing(options.Time ?? signature.Timestamp?.Time ?? DateTimeOffset.UtcNow) && services.Values.SelectMany(entries => entries)
                .FirstOrDefault(listed => !listed.Service.IsTimestampService && CanUse(Refresh(listed.List))) is { } any)
            trusted.Add(any.Identity.Certificate);
        PdfSignatureTrust? trust = null;
        if (trusted.Count + timestamping.Count + options.TrustedCertificates.Count + (options.TimestampCertificates?.Count ?? 0) > 0 || options.UseSystemStore)
            trust = signature.CheckTrust(options with
            {
                TrustedCertificates = [.. options.TrustedCertificates, .. trusted],
                TimestampCertificates = [.. options.TimestampCertificates ?? options.TrustedCertificates, .. timestamping]
            }, cancellationToken);

        var time = trust?.Time ?? options.Time ?? DateTimeOffset.UtcNow;
        // The check of the timestamp gave the time, but nobody can say anything about the signer.
        bool hasOwnTrust = options.UseSystemStore || (isTimestamp ? options.TimestampCertificates ?? options.TrustedCertificates : options.TrustedCertificates).Count > 0;
        if (!hasOwnTrust && IsListMissing(isTimestamp ? signature.Timestamp?.Time ?? time : time)) trust = null;
        if (isTimestamp) return new EuSignatureCheck { Trust = trust };
        if (signature.Integrity != PdfSignatureIntegrity.Intact || signature.SignerCertificate is not { } signer)
            return new EuSignatureCheck
            {
                Trust = trust,
                Qualification = new EuQualification
                {
                    Time = time,
                    Problem = EuQualificationProblem.SignatureNotIntact,
                    Message = "The signature is not known to be intact, so its certificate does not say who signed."
                }
            };
        List<ReadOnlyMemory<byte>> intermediates = [.. signature.Certificates, .. options.IntermediateCertificates];
        var qualification = CheckCertificate(signer, intermediates, time, cancellationToken);

        // Without a trusted timestamp, the time of the signature is unknown. That matters if the lists could name its service and it would change the answer.
        if (options.Time is null && trust?.TimeSource != PdfTrustTimeSource.Timestamp &&
            signature.Timestamp is { Integrity: PdfSignatureIntegrity.Intact, SignerCertificate: { } service, Time: { } claimed } timestamp)
        {
            List<ReadOnlyMemory<byte>> offered = [.. timestamp.Certificates, .. options.IntermediateCertificates];
            var missing = FindMissingList(service, offered, true, claimed, cancellationToken);
            if (missing is not null && trust?.Problem == PdfTrustProblem.NotValidAtTime && !hasOwnTrust) trust = null;
            if (trust?.Timestamp is { Problem: PdfTrustProblem.NotValidAtTime or PdfTrustProblem.Revoked } or { Status: PdfTrustStatus.NotChecked })
                missing ??= FindRefusedTimestamp(service, offered, claimed, cancellationToken);
            if (missing is null) return new EuSignatureCheck { Trust = trust, Qualification = qualification };
            var earlier = CheckCertificate(signer, intermediates, claimed, cancellationToken);
            if (qualification.Status != EuQualificationStatus.NotChecked && (earlier.Status, earlier.Purpose, earlier.HasQualifiedDevice) !=
                (qualification.Status, qualification.Purpose, qualification.HasQualifiedDevice))
                qualification = qualification with
                {
                    Status = EuQualificationStatus.NotChecked,
                    Problem = missing.Problem,
                    Purpose = null,
                    HasQualifiedDevice = null,
                    // These belong to the list of the signer.
                    ProviderName = null,
                    ServiceName = null,
                    ServiceStatus = null,
                    List = missing.List,
                    Message = "The time of the signature is unknown, because the service of its timestamp cannot be checked. " + missing.Message
                };
        }
        return new EuSignatureCheck { Trust = trust, Qualification = qualification };

        // Whether the answer about the signer could be in a list that cannot be used.
        bool IsListMissing(DateTimeOffset at) => signature is { Integrity: PdfSignatureIntegrity.Intact, SignerCertificate: { } certificate } &&
            FindMissingList(certificate, [.. signature.Certificates, .. options.IntermediateCertificates], isTimestamp, at, cancellationToken) is not null;
    }

    /// <summary>Returns the reason if no list names an issuer of the certificate, but one that cannot be used could do so.</summary>
    private EuQualification? FindMissingList(ReadOnlyMemory<byte> certificate, List<ReadOnlyMemory<byte>> intermediates, bool isTimestamp, DateTimeOffset time,
        CancellationToken cancellationToken)
    {
        List<string> damaged = [];
        try
        {
            using var leaf = X509CertificateLoader.LoadCertificate(certificate.Span);
            if (isTimestamp && incompleteTimestamps.Count > 0)
            {
                string? country = ReadCountry(leaf.IssuerName);
                damaged = [.. incompleteTimestamps.Where(territory => country is null || !countries.ContainsKey(country) || territory == country).Order(StringComparer.Ordinal)];
            }
            var issuers = FindIssuers([certificate, .. intermediates], leaf).Where(listed => listed.Service.IsTimestampService == isTimestamp).ToList();
            var open = issuers.Where(listed => !isTimestamp || !IsClosed(listed.List, time)).ToList();
            if (open.Count == 0 && issuers.Count > 0) return Closed(new EuQualification { Time = time }, issuers[0].List);
            // If a service with a damaged certificate could be meant, the name alone does not tell.
            if (open.Count > 0 && (damaged.Count == 0 || FindIssuer(leaf, open, intermediates, cancellationToken) is not null)) return null;
        }
        catch (Exception error) when (error is CryptographicException or AsnContentException)
        {
            return new EuQualification { Time = time, Problem = EuQualificationProblem.Unclear, Message = "A part of the certificate is damaged." };
        }
        var answer = CheckCertificate(certificate, intermediates, time, cancellationToken);
        if (answer.Problem is EuQualificationProblem.ListUnavailable or EuQualificationProblem.Unclear) return answer;
        return damaged.Count == 0 ? null : new EuQualification
        {
            Time = time,
            Problem = EuQualificationProblem.Unclear,
            List = damaged.Count == 1 ? countries[damaged[0]] : null,
            Message = $"These lists name a timestamping service whose certificate this platform cannot read: {string.Join(", ", damaged)}."
        };
    }

    /// <summary>Whether a listed timestamping service behind the certificate had no active status at this time. If the list names the certificate
    /// itself, only that entry counts.</summary>
    private bool IsWithdrawn(ReadOnlyMemory<byte> certificate, List<ReadOnlyMemory<byte>> intermediates, DateTimeOffset time, CancellationToken cancellationToken)
    {
        try
        {
            using var leaf = X509CertificateLoader.LoadCertificate(certificate.Span);
            string key = TrustedListDocument.IdentityKey(leaf);
            var groups = FindIssuers([certificate, .. intermediates], leaf).Where(listed => listed.Service.IsTimestampService).GroupBy(listed => listed.Identity.Key).ToList();
            var own = groups.Where(group => group.Key == key).ToList();
            return (own.Count > 0 ? own : groups).Any(group => !group.Any(listed => !IsClosed(listed.List, time) && IsActiveAt(listed.Service, time)) &&
                IsIssuer(leaf, group, intermediates, cancellationToken) != false);
        }
        catch (Exception error) when (error is CryptographicException or AsnContentException) { return true; }
    }

    /// <summary>Returns a reason if the timestamp comes from a listed service, although nobody trusts it now. Its certificate can have expired.</summary>
    private EuQualification? FindRefusedTimestamp(ReadOnlyMemory<byte> certificate, List<ReadOnlyMemory<byte>> intermediates, DateTimeOffset time,
        CancellationToken cancellationToken)
    {
        try
        {
            using var leaf = X509CertificateLoader.LoadCertificate(certificate.Span);
            var active = FindIssuers([certificate, .. intermediates], leaf)
                .Where(listed => listed.Service.IsTimestampService && !IsClosed(listed.List, time) && IsActiveAt(listed.Service, time)).ToList();
            return leaf.NotBefore <= time && time <= leaf.NotAfter && FindIssuer(leaf, active, intermediates, cancellationToken) is { } issuer
                ? new EuQualification
                {
                    Time = time,
                    Problem = EuQualificationProblem.Unclear,
                    List = issuer.List,
                    Message = "It is in the list, but its certificate is not trusted anymore."
                }
                : null;
        }
        catch (Exception error) when (error is CryptographicException or AsnContentException) { return null; }
    }

    private static ListedService? FindIssuer(X509Certificate2 leaf, List<ListedService> services, List<ReadOnlyMemory<byte>> intermediates, CancellationToken cancellationToken) =>
        services.GroupBy(listed => listed.Identity.Key).Take(MaximumIssuers).FirstOrDefault(group => IsIssuer(leaf, group, intermediates, cancellationToken) == true)?.First();

    /// <summary>Finds out whether the lists show a certificate as qualified. This does not check whether it had expired or was revoked.</summary>
    /// <param name="certificate">The DER-encoded certificate of a signer.</param>
    /// <param name="intermediateCertificates">DER-encoded certificates that can lead from this one to a listed service.</param>
    /// <param name="time">The time that matters, usually when the document was signed.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="ArgumentException">The certificate cannot be read.</exception>
    public EuQualification CheckCertificate(ReadOnlyMemory<byte> certificate, IEnumerable<ReadOnlyMemory<byte>> intermediateCertificates, DateTimeOffset time,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intermediateCertificates);
        var result = new EuQualification { Time = time };
        X509Certificate2 leaf;
        try
        {
            leaf = X509CertificateLoader.LoadCertificate(certificate.Span);
        }
        catch (CryptographicException error)
        {
            throw new ArgumentException("The certificate cannot be read.", nameof(certificate), error);
        }
        // The platform reads most of a certificate only when it is needed.
        using (leaf)
            try { return CheckCertificate(leaf, [.. intermediateCertificates], result, cancellationToken); }
            catch (Exception error) when (error is CryptographicException or AsnContentException)
            {
                return result with { Problem = EuQualificationProblem.Unclear, Message = "A part of the certificate is damaged." };
            }
    }

    private EuQualification CheckCertificate(X509Certificate2 leaf, List<ReadOnlyMemory<byte>> intermediates, EuQualification result,
        CancellationToken cancellationToken)
    {
        var time = result.Time;
        string? country = ReadCountry(leaf.IssuerName);
        var matches = FindServices(leaf, intermediates, cancellationToken, out bool isUnclear);
        // A closed list says nothing about later times, but another country can have taken over the service.
        var open = SelectAt(time);
        if (open.Count == 0 && matches.Count > 0) return Closed(result, matches[0].List);
        // Another country's list does not replace the one of the issuer's own country.
        if (country is not null && open.All(match => match.List.Territory != country) && countries.TryGetValue(country, out var own) && !CanUse(Refresh(own)))
            return ExplainNoMatch(result, country);
        if (matches.Count == 0)
            return isUnclear
                ? result with { Problem = EuQualificationProblem.Unclear, Message = "It is not clear whether a listed service issued the certificate, because this platform cannot check every possible issuer." }
                : ExplainNoMatch(result, country);

        // The closed list still counts for the time when the certificate was issued.
        var issued = SelectAt(leaf.NotBefore);
        matches = open;
        // Name a service that was in the list at this time.
        var listed = matches.FirstOrDefault(match => QualificationRules.StateAt(match.Service, time) is not null) ?? matches[0];
        var state = QualificationRules.StateAt(listed.Service, time);
        result = result with
        {
            List = listed.List,
            ProviderName = listed.Service.Provider,
            ServiceName = listed.Service.Name,
            ServiceStatus = state?.Status
        };
        var decision = QualificationRules.Decide(new CertificateFacts(leaf), [.. matches.Select(match => match.Service).Distinct()],
            [.. issued.Select(match => match.Service).Distinct()], time);
        return result with
        {
            Status = decision.Status,
            Problem = decision.Problem,
            Message = decision.Message,
            Purpose = decision.Purpose,
            HasQualifiedDevice = decision.HasQualifiedDevice
        };

        // An authority can be in the lists of two countries. Its own country decides.
        List<ListedService> SelectAt(DateTimeOffset at)
        {
            var usable = matches.Where(match => !IsClosed(match.List, at)).ToList();
            var home = usable.Where(match => match.List.Territory == country).ToList();
            return home.Count > 0 ? home : usable;
        }
    }

    private EuQualification ExplainNoMatch(EuQualification result, string? country)
    {
        var main = Refresh(listOfLists);
        if (!CanUse(main))
            return result with { List = main, Problem = EuQualificationProblem.ListUnavailable, Message = "The list of trusted lists cannot be used. " + main.Message };
        string gaps = string.Join(", ", countries.Values.Where(info => !CanUse(Refresh(info))).Select(info => info.Territory));
        // The standard asks only the list of the issuer's country. In practice a few services are in the list of another one.
        if (country is not null && countries.TryGetValue(country, out var known))
        {
            var list = Refresh(known);
            if (CanUse(list) && IsClosed(list, result.Time)) return Closed(result, list);
            if (CanUse(list) && incomplete.Contains(list.Territory))
                return result with
                {
                    List = list,
                    Problem = EuQualificationProblem.Unclear,
                    Message = $"The list for {country} names a service whose certificate this platform cannot read."
                };
            return CanUse(list)
                ? result with
                {
                    List = list,
                    Status = EuQualificationStatus.NotQualified,
                    Problem = EuQualificationProblem.ServiceNotListed,
                    Message = $"The list for {country} does not name the service that issued the certificate." +
                              " If there are authorities in between, their certificates are needed too." +
                              (gaps.Length > 0 ? $" These lists cannot be used: {gaps}." : "")
                }
                : result with { List = list, Problem = EuQualificationProblem.ListUnavailable, Message = $"The list for {country} cannot be used. {list.Message}" };
        }
        // Any list could be the right one.
        if (gaps.Length > 0)
            return result with
            {
                Problem = EuQualificationProblem.ListUnavailable,
                Message = $"The issuer does not name a country with a list, and these lists cannot be used: {gaps}."
            };
        if (incomplete.Count > 0)
            return result with
            {
                Problem = EuQualificationProblem.Unclear,
                Message = $"These lists name a service whose certificate this platform cannot read: {string.Join(", ", incomplete.Order(StringComparer.Ordinal))}."
            };
        return result with
        {
            Status = EuQualificationStatus.NotQualified,
            Problem = EuQualificationProblem.ServiceNotListed,
            Message = "No list names the service that issued the certificate."
        };
    }

    private static EuQualification Closed(EuQualification result, EuTrustedListInfo list) => result with
    {
        List = list,
        Problem = EuQualificationProblem.ListUnavailable,
        Message = $"The list for {list.Territory} was closed and says nothing about this time."
    };

    /// <summary>The state of the list now.</summary>
    private EuTrustedListInfo Refresh(EuTrustedListInfo info) =>
        info.Status == EuTrustedListStatus.Verified && clock is not null && info.NextUpdate < clock.GetUtcNow() ? Expire(info) : info;

    private static EuTrustedListInfo Expire(EuTrustedListInfo info) =>
        info with { Status = EuTrustedListStatus.Expired, Message = $"The list expired on {info.NextUpdate!.Value.UtcDateTime:yyyy-MM-dd}." };

    private bool CanUse(EuTrustedListInfo info) => CanUse(info, acceptsExpired);

    internal static bool CanUse(EuTrustedListInfo info, bool acceptsExpired) =>
        info.Status == EuTrustedListStatus.Verified || (info.Status == EuTrustedListStatus.Expired && acceptsExpired);

    /// <summary>Finds the listed services whose key leads to the certificate.</summary>
    private List<ListedService> FindServices(X509Certificate2 leaf, List<ReadOnlyMemory<byte>> intermediates, CancellationToken cancellationToken,
        out bool isUnclear)
    {
        isUnclear = false;
        var result = new List<ListedService>();
        // Every listed service on the way counts, also a root above another one (TS 119 615, step PRO-4.3.4-03). So that this does not depend on the
        // document, the listed certificates count as intermediate ones.
        var issuers = FindIssuers([leaf.RawDataMemory, .. intermediates], leaf).Where(listed => !listed.Service.IsTimestampService).ToList();
        intermediates = [.. intermediates, .. issuers.Where(listed => !listed.Identity.Key.StartsWith(listed.Identity.Issuer + "\n", StringComparison.Ordinal))
            .Select(listed => listed.Identity.Certificate)];
        var groups = issuers.GroupBy(listed => listed.Identity.Key).ToList();
        if (groups.Count > MaximumIssuers) isUnclear = true;
        foreach (var group in groups.Take(MaximumIssuers))
        {
            bool? isIssuer = IsIssuer(leaf, group, intermediates, cancellationToken);
            if (isIssuer == true) result.AddRange(group);
            else if (isIssuer is null) isUnclear = true;
        }
        return result;
    }

    /// <summary>Whether the services with one key issued the certificate. Null means that this could not be found out.</summary>
    private static bool? IsIssuer(X509Certificate2 leaf, IGrouping<string, ListedService> group, List<ReadOnlyMemory<byte>> intermediates,
        CancellationToken cancellationToken) =>
        // The list can name the certificate itself. Another certificate with its name and key could be a forgery.
        group.Key == TrustedListDocument.IdentityKey(leaf) ? group.Any(listed => listed.Identity.Certificate.Span.SequenceEqual(leaf.RawData))
            : LeadsTo(leaf, intermediates, group.First().Identity, cancellationToken);

    /// <summary>Follows issuer names from the certificates, or from only one of them, to listed services.</summary>
    private List<ListedService> FindIssuers(IEnumerable<ReadOnlyMemory<byte>> certificates, X509Certificate2? start = null)
    {
        var issuers = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var encoded in certificates)
            try
            {
                using var certificate = X509CertificateLoader.LoadCertificate(encoded.Span);
                string subject = TrustedListDocument.NameKey(certificate.SubjectName);
                if (!issuers.TryGetValue(subject, out var known)) issuers[subject] = known = new HashSet<string>(StringComparer.Ordinal);
                known.Add(TrustedListDocument.NameKey(certificate.IssuerName));
            }
            // Someone else's unreadable certificate does not matter.
            catch (CryptographicException) { }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var next = new Queue<string>(start is null ? issuers.Keys : [TrustedListDocument.NameKey(start.SubjectName)]);
        while (next.TryDequeue(out string? name))
            if (names.Add(name))
            {
                if (issuers.TryGetValue(name, out var above))
                    foreach (string issuer in above) next.Enqueue(issuer);
                if (start is not null && services.TryGetValue(name, out var listed))
                    foreach (var service in listed) next.Enqueue(service.Identity.Issuer);
            }
        if (!CanUse(Refresh(listOfLists))) return [];
        return [.. names.SelectMany(name => services.GetValueOrDefault(name) ?? [])
            .Select(listed => listed with { List = Refresh(listed.List) }).Where(listed => CanUse(listed.List))];
    }

    /// <summary>Whether a chain of correct signatures leads from the certificate to the service. Expiry is a matter of trust, not of the lists.
    /// Null means that this could not be found out.</summary>
    private static bool? LeadsTo(X509Certificate2 leaf, List<ReadOnlyMemory<byte>> intermediates, ServiceIdentity service,
        CancellationToken cancellationToken)
    {
        var offered = new List<(X509Certificate2 Certificate, string Name, string Issuer, string Key)>();
        try
        {
            Offer(service.Certificate);
            foreach (var encoded in intermediates)
                try { Offer(encoded); }
                // Someone else's unreadable certificate does not matter.
                catch (CryptographicException) { }

            // Several certificates can have the same name, for example after a renewal or from two issuers. The platform would follow only one of
            // them, so try every path.
            int steps = 0, chains = 0;
            bool isUnclear = false;
            var path = new List<X509Certificate2>();
            bool isFound = Follow(TrustedListDocument.NameKey(leaf.IssuerName), [TrustedListDocument.IdentityKey(leaf)]);
            return isFound ? true : isUnclear ? null : false;

            bool Follow(string issuer, HashSet<string> visited)
            {
                foreach (var next in offered)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (next.Name != issuer || visited.Contains(next.Key)) continue;
                    if (++steps > MaximumPathSteps || chains == MaximumChains)
                    {
                        isUnclear = true;
                        return false;
                    }
                    path.Add(next.Certificate);
                    if (next.Key == service.Key)
                    {
                        chains++;
                        bool? isIssuer = IsChain(leaf, path, service.Key);
                        if (isIssuer == true) return true;
                        if (isIssuer is null) isUnclear = true;
                    }
                    else if (path.Count >= MaximumPathLength) isUnclear = true;
                    else if (Follow(next.Issuer, [.. visited, next.Key])) return true;
                    path.RemoveAt(path.Count - 1);
                }
                return false;
            }
        }
        finally
        {
            foreach (var entry in offered) entry.Certificate.Dispose();
        }

        void Offer(ReadOnlyMemory<byte> encoded)
        {
            if (offered.Any(known => known.Certificate.RawDataMemory.Span.SequenceEqual(encoded.Span))) return;
            var certificate = X509CertificateLoader.LoadCertificate(encoded.Span);
            try
            {
                offered.Add((certificate, TrustedListDocument.NameKey(certificate.SubjectName), TrustedListDocument.NameKey(certificate.IssuerName),
                    TrustedListDocument.IdentityKey(certificate)));
            }
            catch
            {
                certificate.Dispose();
                throw;
            }
        }
    }

    /// <summary>Whether the platform accepts this path from the certificate to the service at its end. Null means that it cannot tell.</summary>
    private static bool? IsChain(X509Certificate2 leaf, List<X509Certificate2> path, string serviceKey)
    {
        const X509ChainStatusFlags tolerated = X509ChainStatusFlags.NotTimeValid | X509ChainStatusFlags.PartialChain | X509ChainStatusFlags.UntrustedRoot |
            X509ChainStatusFlags.HasWeakSignature;
        // An unknown critical extension of the signer's certificate does not change who issued it. One above can limit what the issuer may do.
        const X509ChainStatusFlags unsupported = X509ChainStatusFlags.HasNotSupportedCriticalExtension | X509ChainStatusFlags.HasNotSupportedNameConstraint;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.VerificationTimeIgnored = false;
        chain.ChainPolicy.VerificationTime = leaf.NotBefore;
        chain.ChainPolicy.CustomTrustStore.Add(path[^1]);
        foreach (var certificate in path) chain.ChainPolicy.ExtraStore.Add(certificate);
        try
        {
            chain.Build(leaf);
            for (int i = 0; i < chain.ChainElements.Count; i++)
            {
                if (i > 0 && TrustedListDocument.IdentityKey(chain.ChainElements[i].Certificate) == serviceKey) return true;
                var flags = chain.ChainElements[i].ChainElementStatus.Aggregate(X509ChainStatusFlags.NoError, (all, status) => all | status.Status) & ~tolerated;
                // Windows also calls an unknown extension invalid.
                if ((flags & X509ChainStatusFlags.HasNotSupportedCriticalExtension) != 0) flags &= ~X509ChainStatusFlags.InvalidExtension;
                if (i == 0) flags &= ~X509ChainStatusFlags.HasNotSupportedCriticalExtension;
                if (flags != X509ChainStatusFlags.NoError) return (flags & ~unsupported) == X509ChainStatusFlags.NoError ? null : false;
            }
            return false;
        }
        catch (PlatformNotSupportedException) { return null; }
        finally
        {
            foreach (var element in chain.ChainElements) element.Certificate.Dispose();
        }
    }

    /// <summary>A closed list, such as that of the United Kingdom, still shows its services as granted, but gets no updates.</summary>
    private static bool IsClosed(EuTrustedListInfo list, DateTimeOffset time) => list.NextUpdate is null && list.IssueDate < time;

    private static bool IsActiveAt(TrustedService service, DateTimeOffset time) =>
        QualificationRules.StateAt(service, time) is { } state && !state.Rules.Any(rule => rule.Criterion is UnknownCriterion) && state.Status is "granted" or "undersupervision" or "supervisionincessation" or "accredited";

    private static string? ReadCountry(X500DistinguishedName name)
    {
        string? country = name.EnumerateRelativeDistinguishedNames().Where(part => !part.HasMultipleElements && part.GetSingleElementType().Value == "2.5.4.6")
            .Select(part => part.GetSingleElementValue()).FirstOrDefault()?.Trim().ToUpperInvariant();
        return country is null ? null : ToTerritory(country);
    }

    /// <summary>The lists use their own codes for two countries.</summary>
    internal static string ToTerritory(string country) => country.ToUpperInvariant() switch { "GR" => "EL", "GB" => "UK", var other => other };

    /// <summary>Follows the changes of the Commission's certificates from the trusted ones to the newest list of trusted lists.</summary>
    private static (TrustedListDocument?, EuTrustedListInfo) FindListOfLists(List<TrustedListDocument> documents, EuTrustedListOptions options, DateTimeOffset time,
        Dictionary<EuTrustedListFile, string> unused)
    {
        if (documents.Count == 0)
            return (null, new EuTrustedListInfo
            {
                Territory = "EU",
                Message = "The list of trusted lists is missing." + (unused.Count > 0 ? " Some files cannot be read." : "")
            });
        documents = [.. documents.OrderBy(document => document.SequenceNumber ?? long.MaxValue)];
        IReadOnlyList<ReadOnlyMemory<byte>> signers = options.ListOfListsCertificates;
        var announcedBefore = new List<ReadOnlyMemory<byte>>();
        (TrustedListDocument Document, EuTrustedListInfo Info)? best = null;
        EuTrustedListInfo? failure = null, unreadable = null;
        foreach (var document in documents)
        {
            var info = Check(document, "EU", null, signers, options, time, out _, out var signer);
            // A newer publication in the Official Journal starts a new row of issues.
            // A certificate that an earlier issue announced and a later one dropped does not count anymore.
            if (info.Status == EuTrustedListStatus.UnknownSigner)
                info = Check(document, "EU", null, [.. options.ListOfListsCertificates.Where(certificate => !Contains(announcedBefore, certificate))], options, time, out _, out signer);
            if (info.Status is EuTrustedListStatus.Verified or EuTrustedListStatus.Expired)
            {
                List<ListPointer> announced;
                try { announced = [.. document.ReadPointers().Where(pointer => pointer.Territory == "EU")]; }
                catch (FormatException error)
                {
                    failure = info with { Status = EuTrustedListStatus.Unreadable, Message = "The list is genuine but cannot be read: " + error.Message };
                    unreadable = failure;
                    unused[document.File] = failure.Message;
                    continue;
                }
                var own = announced.SelectMany(pointer => pointer.Signers).ToList();
                // TS 119 615 requires this of every issue (step PRO-4.1.4-11 g).
                if (Contains(own, signer))
                {
                    announcedBefore.AddRange(own);
                    signers = own;
                    best = (document, info with { Location = announced[0].Location });
                    unreadable = null;
                    continue;
                }
                info = info with { Status = EuTrustedListStatus.UnknownSigner, Message = "The list does not announce the certificate that signed it." };
                if (info.SequenceNumber != best?.Info.SequenceNumber) unreadable = info;
            }
            failure = info;
            if (IsGenuine(info) && info.SequenceNumber != best?.Info.SequenceNumber) unreadable = info;
            unused[document.File] = info.Message!;
        }
        if (best is not var (newest, result)) return (null, failure!);
        // An older issue could name signers and lists that the newer one dropped.
        if (unreadable is not null)
        {
            unused[newest.File] = "There is a newer issue of this list.";
            return (null, unreadable);
        }
        if (result.Status == EuTrustedListStatus.Verified || options.AcceptExpiredLists) return (newest, result);
        // The reason for the newest issue helps more than the expiry of an old one.
        if (!(failure?.SequenceNumber > result.SequenceNumber)) return (null, result);
        unused[newest.File] = result.Message!;
        return (null, failure);
    }

    private static bool Contains(List<ReadOnlyMemory<byte>> certificates, ReadOnlyMemory<byte> wanted) =>
        certificates.Any(certificate => certificate.Span.SequenceEqual(wanted.Span));

    private static (TrustedListDocument?, EuTrustedListInfo) FindCountryList(string territory, string location, List<ReadOnlyMemory<byte>> signers,
        List<EuTrustedListFile> files, EuTrustedListOptions options, DateTimeOffset time, Dictionary<EuTrustedListFile, string> unused)
    {
        (EuTrustedListFile File, TrustedListDocument? Document, EuTrustedListInfo Info)? best = null;
        foreach (var file in files)
        {
            if (!TryRead(file, out var document, out _)) continue;
            var info = Check(document!, territory, location, signers, options, time, out bool canUse, out _);
            var candidate = (file, canUse ? document : null, info);
            if (best is not { } known)
            {
                best = candidate;
                continue;
            }
            // The newest genuine issue counts, also if it has expired or cannot be read. An older one could name a service that the newer one withdrew.
            bool isGenuine = IsGenuine(info);
            int order = (info.SequenceNumber ?? long.MaxValue).CompareTo(known.Info.SequenceNumber ?? long.MaxValue);
            bool isBetter = isGenuine != IsGenuine(known.Info) ? isGenuine : order > 0 || (order == 0 && (canUse || known.Document is null));
            unused[isBetter ? known.File : file] = (isBetter ? known.Info : info).Message ?? "There is a newer issue of this list.";
            if (isBetter) best = candidate;
        }
        return best is var (_, chosen, result) ? (chosen, result)
            : (null, new EuTrustedListInfo { Territory = territory, Location = location, Message = "There is no file for this list." });
    }

    /// <summary>Whether an announced signer signed the list. The other states come from a look at the content, which happens later.</summary>
    private static bool IsGenuine(EuTrustedListInfo info) =>
        info.Status is EuTrustedListStatus.Verified or EuTrustedListStatus.Expired or EuTrustedListStatus.UnsupportedVersion or EuTrustedListStatus.Unreadable;

    private static EuTrustedListInfo Check(TrustedListDocument document, string territory, string? location, IReadOnlyList<ReadOnlyMemory<byte>> signers,
        EuTrustedListOptions options, DateTimeOffset time, out bool canUse, out ReadOnlyMemory<byte> signer)
    {
        var info = new EuTrustedListInfo
        {
            Territory = territory,
            Location = location,
            FileName = document.File.Name,
            IssueDate = document.IssueDate,
            NextUpdate = document.NextUpdate,
            SequenceNumber = document.SequenceNumber,
            Status = EuTrustedListStatus.Verified
        };
        if (XmlSignatureVerifier.Verify(document.Xml, signers, out signer) is var (status, message)) info = info with { Status = status, Message = message };
        else if (document.Version != "6")
            info = info with { Status = EuTrustedListStatus.UnsupportedVersion, Message = $"The list uses version {document.Version} of the format. Only version 6 is supported." };
        else if (document.Problem is { } problem) info = info with { Status = EuTrustedListStatus.Unreadable, Message = problem };
        else if (document.NextUpdate < time) info = Expire(info);
        canUse = info.Status == EuTrustedListStatus.Verified || (info.Status == EuTrustedListStatus.Expired && options.AcceptExpiredLists);
        return info;
    }

    internal static bool TryRead(EuTrustedListFile file, out TrustedListDocument? document, out string? problem)
    {
        try
        {
            document = TrustedListDocument.Read(file);
            problem = null;
            return true;
        }
        catch (Exception error) when (error is XmlException or FormatException)
        {
            document = null;
            problem = "The file cannot be read: " + error.Message;
            return false;
        }
    }

    private static IReadOnlyList<ReadOnlyMemory<byte>> ReadOfficialJournal()
    {
        using var stream = typeof(EuTrustedLists).Assembly.GetManifestResourceStream("Blattkern.TrustedLists.official-journal.pem")!;
        using var reader = new StreamReader(stream);
        var certificates = new X509Certificate2Collection();
        certificates.ImportFromPem(reader.ReadToEnd());
        var result = new List<ReadOnlyMemory<byte>>();
        foreach (var certificate in certificates)
        {
            result.Add(certificate.RawData);
            certificate.Dispose();
        }
        return result.AsReadOnly();
    }
}
