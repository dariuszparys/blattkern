namespace Blattkern.TrustedLists;

/// <summary>Decides whether a certificate is qualified, following clauses 4.4 and 4.5 of ETSI TS 119 615 V1.2.1.</summary>
internal static class QualificationRules
{
    // The eIDAS regulation replaced the signature directive on this date. Before, there were only signatures.
    private static readonly DateTimeOffset Regulation = new(2016, 6, 30, 22, 0, 0, TimeSpan.Zero);

    private enum Answer { No, Yes, Unclear }

    /// <summary>What the lists say at one time.</summary>
    internal sealed record Result(EuQualificationStatus Status, EuQualificationProblem? Problem, string? Message, EuCertificatePurpose? Purpose = null,
        bool? HasQualifiedDevice = null);

    /// <param name="certificate">The certificate to classify.</param>
    /// <param name="services">The listed services that issued it.</param>
    /// <param name="servicesWhenIssued">The same for the time of issue. A list that was closed since then can name others.</param>
    /// <param name="time">The time to check. The certificate must also have been qualified when it was issued.</param>
    internal static Result Decide(CertificateFacts certificate, IReadOnlyList<TrustedService> services,
        IReadOnlyList<TrustedService> servicesWhenIssued, DateTimeOffset time)
    {
        var then = DecideAt(certificate, services, time);
        if (then.Status != EuQualificationStatus.Qualified) return then;
        var issued = DecideAt(certificate, servicesWhenIssued, certificate.NotBefore);
        if (issued.Status == EuQualificationStatus.NotChecked) return issued;
        if (issued.Status == EuQualificationStatus.NotQualified)
            return new Result(EuQualificationStatus.NotQualified, EuQualificationProblem.NotQualifiedWhenIssued,
                "The certificate was not qualified when it was issued. " + issued.Message);
        return issued.Purpose == then.Purpose ? then : Unclear("The certificate had another purpose when it was issued.");
    }

    internal static ServiceState? StateAt(TrustedService service, DateTimeOffset time) =>
        service.States.FirstOrDefault(state => state.Start <= time) is { Status: not null } state ? state : null;

    private static Result DecideAt(CertificateFacts certificate, IReadOnlyList<TrustedService> services, DateTimeOffset time)
    {
        var states = services.Select(service => StateAt(service, time)).OfType<ServiceState>().ToList();
        if (states.Count == 0)
            return new Result(EuQualificationStatus.NotQualified, EuQualificationProblem.ServiceNotQualified, "The service was not listed for this at that time.");
        if (time < Regulation || certificate.NotBefore < Regulation) return DecideUnderDirective(certificate, states, time);

        var (signature, signatureQualifiers) = Check(certificate, states, "ForeSignatures", "QCForESig", 1, ["QCForESeal", "QCForWSA", "QCForLegalPerson"]);
        var (seal, sealQualifiers) = Check(certificate, states, "ForeSeals", "QCForESeal", 2, ["QCForESig", "QCForWSA"]);
        var (website, _) = Check(certificate, states, "ForWebSiteAuthentication", "QCForWSA", 3, ["QCForESig", "QCForESeal"]);
        if ((signature == Answer.Yes ? 1 : 0) + (seal == Answer.Yes ? 1 : 0) + (website == Answer.Yes ? 1 : 0) > 1)
            return Unclear("The list shows the certificate as qualified for more than one purpose.");
        if (signature == Answer.Yes) return Qualified(EuCertificatePurpose.Signature, CheckDevice(certificate, signatureQualifiers, time));
        if (seal == Answer.Yes) return Qualified(EuCertificatePurpose.Seal, CheckDevice(certificate, sealQualifiers, time));
        if (website == Answer.Yes)
            return new Result(EuQualificationStatus.NotQualified, EuQualificationProblem.CertificateNotQualified, "The certificate is a qualified one for websites, not for signatures or seals.");
        if (signature == Answer.Unclear || seal == Answer.Unclear)
            return Unclear("The list and the certificate contradict each other, or do not say what the certificate is for.");
        return NotQualified(states);
    }

    /// <summary>Checks one purpose (tables 1, 2 and 3).</summary>
    private static (Answer, HashSet<string>?) Check(CertificateFacts certificate, List<ServiceState> all, string service, string qualifier, int type,
        string[] contradictions)
    {
        // A withdrawn entry without a purpose counts for each one. Otherwise, a listed root above the service could decide alone.
        var states = all.Where(state => state.Purposes.Contains(service) || (state.Status == "withdrawn" && state.Purposes.Count == 0)).ToList();
        if (states.Select(state => state.Status).Distinct(StringComparer.Ordinal).Count() > 1) return (Answer.Unclear, null);
        if (states.Count == 0 || states[0].Status == "withdrawn") return (Answer.No, null);
        if (states[0].Status != "granted" || ReadQualifiers(certificate, states) is not { } qualifiers) return (Answer.Unclear, null);

        bool isListed = qualifiers.Contains("QCStatement"), isNamed = qualifiers.Contains(qualifier), isExcluded = qualifiers.Contains("NotQualified");
        if (contradictions.Any(qualifiers.Contains) || (isExcluded && isListed)) return (Answer.Unclear, qualifiers);
        if (isExcluded) return (Answer.No, qualifiers);
        if (!certificate.IsStatedQualified && !isListed) return (Answer.No, qualifiers);
        if (isNamed) return (Answer.Yes, qualifiers);
        // A certificate without a type is for signatures, but only if it calls itself qualified.
        if (certificate.Types.Count == 0) return (!certificate.IsStatedQualified ? Answer.Unclear : type == 1 ? Answer.Yes : Answer.No, qualifiers);
        return (!certificate.Types.Contains(type) ? Answer.No : certificate.Types.Count == 1 ? Answer.Yes : Answer.Unclear, qualifiers);
    }

    /// <summary>Certificates from before July 2016 (step PRO-4.4.4-33 and table 5). Its points d and g look at every entry of the service,
    /// also at those for seals and websites.</summary>
    private static Result DecideUnderDirective(CertificateFacts certificate, List<ServiceState> states, DateTimeOffset time)
    {
        if (states.Select(state => state.Status).Distinct(StringComparer.Ordinal).Count() > 1)
            return Unclear("The list has several entries for the service with different statuses.");
        string? status = states[0].Status;
        if (time < Regulation
            ? status is "supervisionceased" or "supervisionrevoked" or "accreditationceased" or "accreditationrevoked"
            : status == "withdrawn" || !states.Any(state => state.Purposes.Contains("ForeSignatures")))
            return NotQualified(states);
        if (time < Regulation ? status is not ("undersupervision" or "supervisionincessation" or "accredited") : status != "granted")
            return Unclear("The list gives the service an unknown status.");
        if (ReadQualifiers(certificate, states) is not { } qualifiers || qualifiers.Contains("QCForESeal") || qualifiers.Contains("QCForWSA") ||
            (qualifiers.Contains("NotQualified") && qualifiers.Contains("QCStatement")))
            return Unclear("The list contradicts itself about the certificate, or uses a rule that is not supported.");
        bool isStated = certificate.IsStatedQualified || certificate.Policies.Contains("0.4.0.1456.1.1") || certificate.Policies.Contains("0.4.0.1456.1.2");
        return qualifiers.Contains("NotQualified") || (!isStated && !qualifiers.Contains("QCStatement"))
            ? NotQualified(states)
            : Qualified(EuCertificatePurpose.Signature, CheckDevice(certificate, qualifiers, time));
    }

    /// <summary>Whether the key is in a qualified device (tables 6 and 7).</summary>
    private static bool? CheckDevice(CertificateFacts certificate, HashSet<string>? qualifiers, DateTimeOffset time)
    {
        if (qualifiers is null || qualifiers.Contains("")) return null;
        bool onOldDevice = qualifiers.Contains("QCWithSSCD"), notOnOldDevice = qualifiers.Contains("QCNoSSCD");
        if (time < Regulation)
        {
            if ((onOldDevice ? 1 : 0) + (notOnOldDevice ? 1 : 0) + (qualifiers.Contains("QCSSCDStatusAsInCert") ? 1 : 0) > 1) return null;
            return onOldDevice || (!notOnOldDevice && (certificate.IsStatedOnDevice || certificate.Policies.Contains("0.4.0.1456.1.1")));
        }
        bool isManaged = qualifiers.Contains("QCQSCDManagedOnBehalf"), isOnDevice = qualifiers.Contains("QCWithQSCD"), isNotOnDevice = qualifiers.Contains("QCNoQSCD");
        if ((onOldDevice && !isOnDevice) || (notOnOldDevice && !isNotOnDevice) || ((isOnDevice || isManaged) && isNotOnDevice) ||
            (qualifiers.Contains("QCQSCDStatusAsInCert") && (isOnDevice || isManaged || isNotOnDevice)))
            return null;
        return isOnDevice || isManaged || (!isNotOnDevice && certificate.IsStatedOnDevice);
    }

    /// <summary>Collects the qualifiers for the certificate. Returns null if a rule cannot be evaluated. The result contains an empty name if
    /// a rule that must be understood has an unknown qualifier.</summary>
    private static HashSet<string>? ReadQualifiers(CertificateFacts certificate, List<ServiceState> states)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in states.SelectMany(state => state.Rules))
            switch (certificate.Matches(rule.Criterion))
            {
                case null: return null;
                case true:
                    foreach (string qualifier in rule.Qualifiers)
                        if (Known.Contains(qualifier)) result.Add(qualifier);
                        else if (rule.IsCritical) result.Add("");
                    break;
            }
        return result;
    }

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "QCWithSSCD", "QCNoSSCD", "QCSSCDStatusAsInCert", "QCWithQSCD", "QCNoQSCD", "QCQSCDStatusAsInCert", "QCQSCDManagedOnBehalf",
        "QCForLegalPerson", "QCForESig", "QCForESeal", "QCForWSA", "NotQualified", "QCStatement"
    };

    private static Result Qualified(EuCertificatePurpose purpose, bool? hasQualifiedDevice) =>
        new(EuQualificationStatus.Qualified, null, null, purpose, hasQualifiedDevice);

    private static Result NotQualified(List<ServiceState> states) =>
        states.All(state => state.Status is "granted" or "undersupervision" or "supervisionincessation" or "accredited")
            ? new Result(EuQualificationStatus.NotQualified, EuQualificationProblem.CertificateNotQualified,
                "The service is listed, but the certificate is not a qualified one for signatures or seals.")
            : new Result(EuQualificationStatus.NotQualified, EuQualificationProblem.ServiceNotQualified,
                "The service did not have the qualified status at that time.");

    private static Result Unclear(string message) => new(EuQualificationStatus.NotChecked, EuQualificationProblem.Unclear, message);
}
