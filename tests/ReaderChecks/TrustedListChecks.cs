using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Blattkern;
using Blattkern.TrustedLists;
using static Blattkern.TrustedLists.EuQualificationProblem;

/// <summary>Checks the invented lists in fixtures/trusted-lists. Nothing here uses the network.</summary>
internal static class TrustedListChecks
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Withdrawal = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    internal static void Run(string fixtures)
    {
        byte[] Load(string name) => File.ReadAllBytes(Path.Combine(fixtures, "trusted-lists", name));
        EuTrustedListFile Read(string name) => new(name, Load(name));
        EuTrustedListFile[] all = [.. "EU-next.xml XH.xml XF.xml XE.xml XD.xml XC.xml XB.xml XA.xml EU.xml".Split(' ').Select(Read)];
        EuTrustedListFile[] Without(string name) => [.. all.Where(file => file.Name != name)];
        var options = new EuTrustedListOptions { ListOfListsCertificates = [Load("commission.cer")], Time = Now };
        EuTrustedLists Open(params IEnumerable<EuTrustedListFile> files) => EuTrustedLists.Open(files, options);
        var certificates = File.ReadLines(Path.Combine(fixtures, "trusted-lists", "certificates.txt")).Select(line => line.Split('\t'))
            .ToDictionary(parts => parts[0], parts => (ReadOnlyMemory<byte>)Convert.FromBase64String(parts[1]));
        var lists = Open(all);

        CheckLists();
        CheckListOfLists();
        CompareWithDss();
        CheckTimes();
        CheckSignatures();
        CheckFiles();
        CheckOfficialJournal();
        CheckDownload().GetAwaiter().GetResult();

        void CheckLists()
        {
            string statuses = string.Join(' ', lists.Lists.Select(list => $"{list.Territory}:{list.Status}"));
            Require(statuses == "EU:Verified XA:Verified XB:UnsupportedVersion XC:UnknownSigner XD:UnsupportedSignature XE:Verified XF:Unreadable XG:Missing XH:Expired", statuses);
            Require(lists.UnusedFiles.Count == 0 && lists.Lists.All(list => (list.Message is null) == (list.Status == EuTrustedListStatus.Verified)), "messages");
            Require(lists.Lists[0] is { FileName: "EU-next.xml", SequenceNumber: 2 } && lists.Lists[1] is
            {
                FileName: "XA.xml", SequenceNumber: 7, Location: "https://example.invalid/XA.xml"
            } && lists.Lists[1].IssueDate == new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero) &&
                lists.Lists[1].NextUpdate == new DateTimeOffset(2027, 5, 1, 0, 0, 0, TimeSpan.Zero), "XA");

            // One problem in one country does not affect the others.
            foreach (string country in new[] { "XB", "XC", "XD", "XF", "XG", "XH" })
            {
                var answer = Check(lists, $"list {country}");
                Require(answer is { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable, Purpose: null, Message: not null } &&
                        answer.List!.Territory == country, $"{country}: {answer}");
            }
            var expired = EuTrustedLists.Open(all, options with { AcceptExpiredLists = true });
            Require(Check(expired, "list XH") is { Status: EuQualificationStatus.Qualified, List.Status: EuTrustedListStatus.Expired }, "accept an expired list");
            Require(Check(EuTrustedLists.Open(all, options with { Time = Withdrawal }), "list XH").Status == EuQualificationStatus.Qualified, "time of the check");

            // Any change breaks the signature: in the list, in the signed properties, and in what the signature says about itself.
            string text = Encoding.UTF8.GetString(Load("XA.xml"));
            foreach (var (old, changed) in new[]
                     {
                         ("Svcstatus/withdrawn", "Svcstatus/granted"), ("2026-11-01T00:00:00Z</x:SigningTime>", "2026-11-02T00:00:00Z</x:SigningTime>"),
                         ("Id=\"document\"", "Id=\"other\""), ("<ds:SignatureValue>", "<ds:SignatureValue>AAAA"), ("Söhne", "Sohne"), ("&amp;", "&amp;amp;")
                     })
            {
                Require(text.Contains(old), old);
                var broken = Open([.. Without("XA.xml"), new("changed", Encoding.UTF8.GetBytes(text.Replace(old, changed)))]);
                Require(broken.Lists[1] is { Status: EuTrustedListStatus.InvalidSignature, FileName: "changed" } && broken.Lists[0].Status == EuTrustedListStatus.Verified &&
                        Check(broken, "none stated 1") is { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable }, $"changed {old}: {broken.Lists[1]}");
            }
            // The canonical form leaves out comments and the order of attributes, so this is still the signed list.
            string same = text.Replace(" Invented for tests ", " Something else ").Replace("TSLTag=\"http://uri.etsi.org/19612/TSLTag\" Id=\"list-XA\"",
                "Id='list-XA'   TSLTag='http://uri.etsi.org/19612/TSLTag'");
            Require(same != text && Open([.. Without("XA.xml"), new("same", Encoding.UTF8.GetBytes(same))]).Lists[1].Status == EuTrustedListStatus.Verified, "same content");
            // A time without an offset is in UTC on every computer.
            const string issued = "2026-11-01T00:00:00Z</ListIssueDateTime>";
            Require(Open([.. Without("XA.xml"), new("local", Encoding.UTF8.GetBytes(text.Replace(issued, issued.Replace("Z<", "<"))))]).Lists[1].IssueDate ==
                    new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), "time without an offset");
            // The end of a day is the start of the next one, on every .NET version.
            foreach (string time in new[] { "2026-10-31T24:00:00Z", "2026-10-31T24:00:00", "2026-10-31T24:00:00+00:00",
                         "2026-10-31T24:00:00.0", "2026-10-31T24:00:00.000Z", "2026-10-31T24:00:00.000-00:00" })
                Require(Open([.. Without("XA.xml"), new("midnight", Encoding.UTF8.GetBytes(text.Replace(issued, time + "</ListIssueDateTime>")))]).Lists[1].IssueDate ==
                        new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), $"time {time}");
            foreach (string time in new[] { "2026-01-01T00:00:00+15:00", "0001-01-01T00:00:00+14:00", "2026-13-01T00:00:00Z", "", "+", "x+",
                         "9999-12-31T24:00:00Z", "2026-10-31T24:00:01Z", "2026-10-31T24:00:00.001Z",
                         "2026-10-31T24:00:00.Z", "24:00:00", "24:00:00.000Z" })
            {
                var wrong = Open([.. Without("XA.xml"), new("time", Encoding.UTF8.GetBytes(text.Replace(issued, time + "</ListIssueDateTime>")))]);
                Require(wrong.Lists[1] is { Status: EuTrustedListStatus.InvalidSignature, IssueDate: null }, $"time {time}");
            }
            // Following a reference takes time, so a forged list must not have many.
            var references = new StringBuilder();
            for (int i = 0; i < 50_000; i++) references.Append("<ds:Reference URI=\"#properties\"/>");
            Require(Open([.. Without("XA.xml"), new("many", Encoding.UTF8.GetBytes(text.Replace("</ds:SignedInfo>", references + "</ds:SignedInfo>")))]).Lists[1] is
                { Status: EuTrustedListStatus.InvalidSignature, Message: "The signature has too many references." }, "many references");
            // The platform needs very long for some files, and nobody needs a key to write them.
            foreach (string attribute in new[] { " xmlns:p{0}=\"u{0}\" p{0}:a=\"\"", " a{0}=\"\"" })
            {
                string element = "<x" + string.Concat(Enumerable.Range(0, 5000).Select(number => attribute.Replace("{0}", number.ToString()))) + "/>";
                var slow = Open([.. Without("XA.xml"), new("slow", Encoding.UTF8.GetBytes(text.Replace("</ds:SignedInfo>", element + "</ds:SignedInfo>")))]);
                Require(slow.Lists[1].Status == EuTrustedListStatus.Missing && slow.UnusedFiles["slow"].Contains("too many"), "many attributes");
            }
            Require(Open([.. Without("XA.xml"), new("mark", (byte[])[0xEF, 0xBB, 0xBF, .. Load("XA.xml")])]).Lists[1].Status == EuTrustedListStatus.Verified &&
                    Open([.. Without("XA.xml"), new("wide", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray())]).UnusedFiles.ContainsKey("wide"), "encoding");
            // A second signature, or a list without one, does not count.
            int start = text.IndexOf("<ds:Signature ", StringComparison.Ordinal), end = text.IndexOf("</ds:Signature>", StringComparison.Ordinal) + "</ds:Signature>".Length;
            foreach (string wrong in new[] { text.Remove(start, end - start), text.Insert(end, text[start..end]) })
                Require(Open([.. Without("XA.xml"), new("wrong", Encoding.UTF8.GetBytes(wrong))]).Lists[1].Status == EuTrustedListStatus.InvalidSignature, "signatures");
        }

        void CheckListOfLists()
        {
            // The first issue announces the certificate of the second.
            Require(Open(Without("EU-next.xml")).Lists[0] is { Status: EuTrustedListStatus.Verified, SequenceNumber: 1 }, "first issue");
            var unknown = Open(Without("EU.xml"));
            Require(unknown.Lists.Count == 1 && unknown.Lists[0] is { Status: EuTrustedListStatus.UnknownSigner, FileName: "EU-next.xml" } &&
                    unknown.UnusedFiles.Count == all.Length - 1, "second issue without the first");
            foreach (var none in new[] { unknown, Open(), Open(Read("XA.xml")) })
                Require(Check(none, "none stated 1") is { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable, List.Territory: "EU" }, "without the list of lists");
            Require(Open().Lists.Single() is { Territory: "EU", Status: EuTrustedListStatus.Missing, Message: not null }, "nothing");

            var late = EuTrustedLists.Open(all, options with { Time = new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero) });
            Require(late.Lists.Single().Status == EuTrustedListStatus.Expired && Check(late, "none stated 1").Problem == ListUnavailable, "expired list of lists");
            // After a new publication in the Official Journal, the old issues do not get in the way of the new one.
            EuTrustedListFile[] more = [.. all, Read("EU-new-journal.xml")];
            var updated = EuTrustedLists.Open(more, options with { ListOfListsCertificates = [Load("commission.cer"), Load("commission-new.cer")] });
            Require(updated.Lists[0] is { Status: EuTrustedListStatus.Verified, SequenceNumber: 3 } && updated.UnusedFiles.Count == 0, "new publication");
            Require(Check(updated, "none stated 1").Status == EuQualificationStatus.Qualified, "a damaged certificate of another country");
            // A certificate that the Commission replaced cannot sign a new issue.
            var replaced = Open([.. all, Read("EU-retired-signer.xml")]);
            Require(replaced.Lists[0] is { Status: EuTrustedListStatus.Verified, SequenceNumber: 2 } && replaced.UnusedFiles.Keys.Single() == "EU-retired-signer.xml", "retired signer");
            var outdated = EuTrustedLists.Open(more, options);
            Require(outdated.Lists[0].SequenceNumber == 2 && outdated.UnusedFiles.Keys.Single() == "EU-new-journal.xml", "unknown publication");
            Require(EuTrustedLists.Open(more, options with { Time = new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero) }).Lists.Single() is
                { Status: EuTrustedListStatus.UnknownSigner, SequenceNumber: 3 }, "unknown publication after the expiry");
            Require(EuTrustedLists.Open(more, options with { Time = new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero) }).UnusedFiles["EU-next.xml"].StartsWith("The list expired"), "both reasons");
            Require(EuTrustedLists.Open(all).Lists.Single().Status == EuTrustedListStatus.UnknownSigner, "the Commission did not sign the invented list");
        }

        // The Commission's own validator, DSS, gave these answers for the same lists and time.
        void CompareWithDss()
        {
            // The standard, ETSI TS 119 615, decides these differently from DSS, or DSS does not see the same input.
            var exceptions = new Dictionary<string, (EuQualificationStatus, EuCertificatePurpose?, bool?)>
            {
                // The service is listed for signatures only.
                ["signatures only stated 2"] = (EuQualificationStatus.NotQualified, null, null),
                // Italy's list writes policies as oid:1.2.3, which DSS does not read.
                ["criteria one matches"] = (EuQualificationStatus.Qualified, EuCertificatePurpose.Seal, false),
                // Table 7 does not look at the policy QCP+.
                ["early none qcp+"] = (EuQualificationStatus.Qualified, EuCertificatePurpose.Signature, false),
                ["early QCStatement qcp+"] = (EuQualificationStatus.Qualified, EuCertificatePurpose.Signature, false),
                ["early QCSSCDStatusAsInCert qcp+"] = (EuQualificationStatus.Qualified, EuCertificatePurpose.Signature, false),
                // Table 5 applies to certificates from before July 2016 also today.
                ["early QCStatement silent"] = (EuQualificationStatus.Qualified, EuCertificatePurpose.Signature, false),
                // Another key signed this certificate. DSS leaves that to its check of the chain.
                ["copy of a listed service"] = (EuQualificationStatus.NotQualified, null, null),
                // TS 119 612, clause 5.5.9.2.2.1: a rule about key usage needs the extension in the certificate.
                ["usage missing"] = (EuQualificationStatus.Qualified, EuCertificatePurpose.Signature, false),
                // The withdrawn service counts here, although the list does not say for what it was. DSS uses only the root above it.
                ["ended service without a purpose below a listed root"] = (EuQualificationStatus.NotQualified, null, null),
                // The standard does not cover a type that does not exist yet. DSS ignores it.
                ["unknown type"] = (EuQualificationStatus.NotQualified, null, null),
                // DSS did not get the certificate in between.
                ["below a listed service"] = (EuQualificationStatus.Qualified, EuCertificatePurpose.Signature, true)
            };
            // DSS applies a rule without a usable condition to every certificate of the service. Here, the answer is unclear.
            foreach (string name in certificates.Keys.Where(name => name.StartsWith("rule with "))) exceptions[name] = (EuQualificationStatus.NotQualified, null, null);
            int compared = 0;
            foreach (string line in File.ReadLines(Path.Combine(fixtures, "trusted-lists", "dss.txt")))
            {
                string[] parts = line.Split('\t');
                // DSS uses lists of version 5, closed lists and expired lists with a warning. CheckLists covers these.
                if (parts[0].StartsWith("list ")) continue;
                string[] now = parts[1].Split('_'), issued = parts[2].Split('_');
                bool isQualified = now is ["QCERT", _, "ESIG" or "ESEAL", ..] && issued[0] == "QCERT" && issued[2] == now[2];
                var expected = exceptions.TryGetValue(parts[0], out var exception) ? exception
                    : isQualified ? (EuQualificationStatus.Qualified, now[2] == "ESIG" ? EuCertificatePurpose.Signature : EuCertificatePurpose.Seal, now[^1] == "QSCD")
                    : (EuQualificationStatus.NotQualified, null, null);
                var answer = Check(lists, parts[0]);
                var status = answer is { Status: EuQualificationStatus.NotChecked, Problem: Unclear } ? EuQualificationStatus.NotQualified : answer.Status;
                // DSS gives no answer about the device if the list contradicts itself.
                bool? device = parts[0].StartsWith("QC") || parts[0].StartsWith("early ") ? answer.HasQualifiedDevice ?? (status == EuQualificationStatus.Qualified ? false : null)
                    : answer.HasQualifiedDevice;
                Require((status, answer.Purpose, device) == expected && (answer.Problem is null) == (answer.Status == EuQualificationStatus.Qualified) &&
                        (answer.Message is null) == (answer.Problem is null), $"{line}: {answer}");
                compared++;
            }
            Require(compared == certificates.Count - 9, $"compared {compared}");
            Require(exceptions.Keys.All(certificates.ContainsKey), "exceptions");
            // Nothing may hide that the answer could be in a list that is missing.
            Require(Check(lists, "not listed").Message!.EndsWith("XB, XC, XD, XF, XG, XH."), "missing lists");
            Require(lists.CheckCertificate(Load("commission.cer"), [], Now) is { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable }, "country without a list");
            foreach (var (name, problem) in new[]
                     {
                         ("NotQualified stated 1", CertificateNotQualified), ("none stated 3", CertificateNotQualified), ("none stated 12", Unclear),
                         ("NotQualified+QCStatement stated 1", Unclear), ("unknown status", Unclear), ("two services", Unclear),
                         ("rule with nothing", Unclear), ("rule with empty policies", Unclear), ("rule with foreign policies", Unclear), ("rule with empty purposes", Unclear),
                         ("rule with no other criteria", Unclear), ("rule with empty usages", Unclear),
                         ("withdrawn later", ServiceNotQualified), ("not listed", ServiceNotListed), ("another authority with a listed name", ServiceNotListed), ("early supervision ended", NotQualifiedWhenIssued)
                     })
                Require(Check(lists, name).Problem == problem, $"{name}: {Check(lists, name)}");
            Require(Check(lists, "QCWithQSCD+QCNoQSCD stated 1") is { Status: EuQualificationStatus.Qualified, HasQualifiedDevice: null }, "contradiction about the device");
            Require(Check(lists, "none stated 1") is
            {
                ProviderName: "Invented Trust Company", ServiceName: "Invented CA", ServiceStatus: "granted", List: { Territory: "XA", SequenceNumber: 7 }
            }, "names");
        }

        void CheckTimes()
        {
            Require(Check(lists, "withdrawn later", Withdrawal.AddDays(-1)) is { Status: EuQualificationStatus.Qualified, ServiceStatus: "granted" } &&
                    Check(lists, "withdrawn later", Withdrawal) is { Status: EuQualificationStatus.NotQualified, ServiceStatus: "withdrawn" }, "withdrawal");
            Require(Check(lists, "issued after withdrawal", Withdrawal.AddDays(-1)).Problem == NotQualifiedWhenIssued, "issued after the withdrawal");
            Require(Check(lists, "not listed yet").Problem == NotQualifiedWhenIssued && Check(lists, "none stated 1", new DateTimeOffset(2015, 1, 1, 0, 0, 0, TimeSpan.Zero)) is
                { Problem: ServiceNotQualified, ServiceStatus: null }, "not listed yet");
            Require(Check(lists, "early none qcp+", new DateTimeOffset(2016, 1, 1, 0, 0, 0, TimeSpan.Zero)) is
                { Status: EuQualificationStatus.Qualified, HasQualifiedDevice: true, ServiceStatus: "accredited" }, "under the directive");
            // The closed list was issued on 1 November 2026.
            Require(Check(lists, "list XE", Withdrawal).Status == EuQualificationStatus.Qualified && Check(lists, "list XE") is
                { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable }, "closed list");
            Require(Check(lists, "list XE without the service") is { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable, List.Territory: "XE" } &&
                    // The platform cannot read the certificate of another service in this list.
                    Check(lists, "list XE without the service", Withdrawal) is { Status: EuQualificationStatus.NotChecked, Problem: Unclear }, "not in the closed list");
            Require(Check(lists, "service that left a closed list") is { Status: EuQualificationStatus.Qualified, List.Territory: "XA" } &&
                    Check(lists, "service that left a closed list", Withdrawal).List!.Territory == "XE", "left a closed list");
            Require(Check(lists, "service that has another type now", Withdrawal.AddDays(-1)).Status == EuQualificationStatus.Qualified &&
                    Check(lists, "service that has another type now").Problem == ServiceNotQualified &&
                    Check(lists, "early service of another type").Problem == NotQualifiedWhenIssued, "other types");
            Require(Check(lists, "service in several lists") is { Status: EuQualificationStatus.Qualified, List.Territory: "XA" }, "a closed list and a current one");
            Require(Check(lists, "list XC with a service in XA") is
                { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable, List.Territory: "XC" }, "the list of the own country is missing");
            Require(lists.CheckCertificate(certificates["below a listed service"], [], Now).Problem == ServiceNotListed, "missing certificate in between");
            // The authority in between has certificates from two issuers, and only one of them is listed.
            foreach (string[] order in new string[][] { ["lower authority", "crossed lower authority"], ["crossed lower authority", "lower authority"] })
                Require(lists.CheckCertificate(certificates["below a listed service"], order.Select(name => certificates[name]), Now).Status == EuQualificationStatus.Qualified,
                    "crossed authority");
            Require(lists.CheckCertificate(certificates["below a listed service"], [certificates["crossed lower authority"]], Now).Problem == ServiceNotListed, "unlisted path");

            // Without a fixed time, lists expire while the application uses them. Time and only time makes the difference.
            var used = Open(all);
            Clock(used) = new FixedClock(new DateTimeOffset(2027, 4, 1, 0, 0, 0, TimeSpan.Zero));
            Require(used.Lists[1].Status == EuTrustedListStatus.Verified && Check(used, "none stated 1").Status == EuQualificationStatus.Qualified, "before the expiry");
            Clock(used) = new FixedClock(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero));
            Require(used.Lists[1] is { Status: EuTrustedListStatus.Expired, Message: not null } && Check(used, "none stated 1") is
                { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable }, "expired in the meantime");
            var tolerant = EuTrustedLists.Open(all, options with { AcceptExpiredLists = true });
            Clock(tolerant) = Clock(used);
            Require(Check(tolerant, "none stated 1") is { Status: EuQualificationStatus.Qualified, List.Status: EuTrustedListStatus.Expired }, "accepted after the expiry");
            // Two authorities share a name, and the certificate does not say which of them issued it.
            foreach (string[] order in new string[][] { ["lower authority", "renewed lower authority"], ["renewed lower authority", "lower authority"] })
                Require(lists.CheckCertificate(certificates["renewed authority"], order.Select(name => certificates[name]), Now).Status == EuQualificationStatus.Qualified,
                    "renewed authority");
            // Certificates that do not belong here change nothing.
            Require(lists.CheckCertificate(certificates["none stated 1"], [certificates["lower authority"], new byte[] { 1 }], Now).Status == EuQualificationStatus.Qualified, "noise");
            Require(Check(lists, "moved service") is { Status: EuQualificationStatus.Qualified, ServiceName: "Invented New Service" } &&
                    Check(lists, "moved service", Withdrawal) is { Status: EuQualificationStatus.Qualified, ServiceName: "Invented Earlier Service", ServiceStatus: "granted" }, "moved service");
            // What the platform cannot check is not the same as a missing service.
            var limit = lists.CheckCertificate(certificates["below an authority with an unknown limit"], [certificates["limited authority"]], Now);
            Require(limit is { Status: EuQualificationStatus.NotChecked, Problem: Unclear }, $"unknown limit: {limit}");
            bool isStopped = false;
            try { lists.CheckCertificate(certificates["none stated 1"], [], Now, new CancellationToken(true)); }
            catch (OperationCanceledException) { isStopped = true; }
            Require(isStopped, "canceled check");
            bool isRefused = false;
            try { lists.CheckCertificate(new byte[] { 1, 2, 3 }, [], Now); }
            catch (ArgumentException) { isRefused = true; }
            Require(isRefused, "not a certificate");
            // The platform notices an impossible date only when it reads it.
            byte[] damaged = certificates["none stated 1"].ToArray();
            damaged[damaged.AsSpan().IndexOf("250101000000Z"u8) + 2] = (byte)'9';
            try { Require(lists.CheckCertificate(damaged, [], Now) is { Status: not EuQualificationStatus.Qualified, Message: not null }, "impossible date"); }
            catch (ArgumentException) when (!OperatingSystem.IsLinux()) { }
        }

        void CheckSignatures()
        {
            EuSignatureCheck Sign(EuTrustedLists source, string name, PdfTrustOptions? trust = null)
            {
                using var pdf = PdfDocument.OpenReadOnly(Load(name + ".pdf"));
                return source.CheckSignature(pdf.ReadSignatures().Single(), trust);
            }
            var at = new PdfTrustOptions { Time = Now };
            Require(Sign(lists, "qualified", at) is
            {
                Trust: { Status: PdfTrustStatus.Trusted, Chain.Count: 2 },
                Qualification: { Status: EuQualificationStatus.Qualified, Purpose: EuCertificatePurpose.Signature, HasQualifiedDevice: true, ServiceName: "Invented CA" }
            } good && good.Qualification.Time == Now, "qualified");
            var outdated = Open(all);
            Clock(outdated) = new FixedClock(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero));
            Require(Sign(outdated, "qualified", at) is { Trust: null, Qualification.Problem: ListUnavailable }, "expired lists");
            // The timestamp is from before the withdrawal. It counts only if the timestamping service was qualified itself.
            Require(Sign(lists, "withdrawn-with-timestamp") is
            {
                Trust: { Status: PdfTrustStatus.Trusted, TimeSource: PdfTrustTimeSource.Timestamp }, Qualification.Status: EuQualificationStatus.Qualified
            }, "timestamp before the withdrawal");
            Require(Sign(lists, "withdrawn-with-old-timestamp") is
            {
                Trust: { Status: PdfTrustStatus.Trusted, TimeSource: PdfTrustTimeSource.CurrentTime, Timestamp.Status: PdfTrustStatus.NotTrusted },
                Qualification: { Status: EuQualificationStatus.NotQualified, Problem: ServiceNotQualified, ServiceStatus: "withdrawn" }
            }, "timestamp from a withdrawn service");
            // A listed service for certificates issued the certificate of this timestamping service. That does not make its time reliable.
            Require(Sign(lists, "withdrawn-with-unlisted-timestamp") is
            {
                Trust: { TimeSource: PdfTrustTimeSource.CurrentTime, Timestamp.Status: PdfTrustStatus.NotTrusted }, Qualification.Problem: ServiceNotQualified
            }, "timestamp from an unlisted service");
            // The closed list has no news about its services after 1 November 2026.
            Require(Sign(lists, "timestamp-before-closing").Trust is { TimeSource: PdfTrustTimeSource.Timestamp } &&
                    Sign(lists, "timestamp-from-closed-list").Trust is { TimeSource: PdfTrustTimeSource.CurrentTime, Timestamp.Status: PdfTrustStatus.NotTrusted }, "closed list");
            // The document holds another certificate of the authority than the list, with the same name and key.
            Require(Sign(lists, "renewed-authority", at) is
            {
                Trust: { Status: PdfTrustStatus.Trusted, Chain.Count: 2 }, Qualification.Status: EuQualificationStatus.Qualified
            }, "renewed certificate of an authority");
            // At this time, the platform prefers the certificate in the document, because the listed one has expired. The answer names the right reason.
            Require(Sign(lists, "renewed-authority", new PdfTrustOptions { Time = new DateTimeOffset(2056, 6, 1, 0, 0, 0, TimeSpan.Zero) }).Trust is
                { Status: PdfTrustStatus.NotTrusted, Problem: PdfTrustProblem.NotValidAtTime }, "expired certificate of an authority");
            Require(Sign(lists, "not-listed", at) is
            {
                Trust: { Status: PdfTrustStatus.NotTrusted },
                Qualification: { Status: EuQualificationStatus.NotQualified, Problem: ServiceNotListed }
            }, "not listed");
            // The application's own trust does not make a certificate qualified.
            using (var pdf = PdfDocument.OpenReadOnly(Load("not-listed.pdf")))
            {
                var signature = pdf.ReadSignatures().Single();
                Require(Sign(lists, "not-listed", at with { TrustedCertificates = [signature.SignerCertificate!.Value] }) is
                {
                    Trust.Status: PdfTrustStatus.Trusted, Qualification.Status: EuQualificationStatus.NotQualified
                }, "own trust");
            }
            Require(Sign(Open(), "qualified", at) is { Trust: null, Qualification: { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable } }, "no lists");

            // The platform cannot load this signer's certificate, because the unused bits of its last value are wrong.
            string hex = Encoding.Latin1.GetString(Load("not-listed.pdf"));
            string own;
            using (var pdf = PdfDocument.OpenReadOnly(Load("not-listed.pdf"))) own = Convert.ToHexString(pdf.ReadSignatures().Single().SignerCertificate!.Value.Span);
            int from = hex.IndexOf(own, StringComparison.OrdinalIgnoreCase), last = own.LastIndexOf("0030", own.Length - 130, StringComparison.Ordinal);
            Require(from > 0 && last > 0, "signer's certificate");
            using (var pdf = PdfDocument.OpenReadOnly(Encoding.Latin1.GetBytes(hex.Remove(from + last, 2).Insert(from + last, "09"))))
                Require(lists.CheckSignature(pdf.ReadSignatures().Single(), at).Qualification is { Status: EuQualificationStatus.NotChecked, Problem: SignatureNotIntact }, "unreadable signer");

            var bytes = Load("qualified.pdf");
            bytes[bytes.AsSpan().IndexOf("/Page"u8) + 1] ^= 1;
            using var changed = PdfDocument.OpenReadOnly(bytes);
            var damaged = changed.ReadSignatures().Single();
            Require(damaged.Integrity == PdfSignatureIntegrity.Invalid && lists.CheckSignature(damaged, at) is
            {
                Trust.Status: PdfTrustStatus.NotChecked, Qualification: { Status: EuQualificationStatus.NotChecked, Problem: SignatureNotIntact }
            }, "changed document");
            using var stamped = PdfDocument.OpenReadOnly(File.ReadAllBytes(Path.Combine(fixtures, "trust", "document-timestamp.pdf")));
            Require(lists.CheckSignature(stamped.ReadSignatures().Single()) is { Trust: null, Qualification: null }, "document timestamp");
            Require(Sign(lists, "missing-list-with-timestamp") is { Trust: null, Qualification: { Problem: ListUnavailable, List.Territory: "XG", Time.Year: 2026, Time.Month: 1 } } &&
                    Sign(lists, "missing-list-with-unlisted-timestamp") is { Trust: null, Qualification.Problem: ListUnavailable }, "missing list with a timestamp");
            // The list of the timestamping service is missing. Before the withdrawal, the certificate was qualified.
            Require(Sign(lists, "withdrawn-with-unchecked-timestamp") is
                { Trust.Status: PdfTrustStatus.Trusted, Qualification: { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable, List.Territory: "XG", Message: not null } } &&
                    Sign(lists, "withdrawn-with-unchecked-timestamp", at).Qualification!.Status == EuQualificationStatus.NotQualified, "timestamp from a missing list");
            // The other way round: withdrawn at the time of the timestamp and granted again now.
            Require(Sign(lists, "regranted-with-unchecked-timestamp").Qualification is { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable, Purpose: null, ServiceName: null }, "granted again");
            // The list names the timestamping service, but its certificate is damaged. The signer was qualified until July.
            var renewed = Open([.. Without("XA.xml"), Read("XA-next.xml")]);
            foreach (string name in new[] { "misspelled-timestamps", "misspelled-qualified-timestamps", "misspelled-renewed-timestamps", "damaged-timestamp-country" })
                Require(Sign(renewed, name).Qualification is { Status: EuQualificationStatus.NotChecked, Problem: EuQualificationProblem.Unclear or ListUnavailable }, name);
            // Windows does not read this certificate at all, so the timestamp does not count there.
            var impossible = Sign(renewed, "damaged-timestamp-date").Qualification!;
            Require(impossible.Status == EuQualificationStatus.NotChecked || (!OperatingSystem.IsLinux() && impossible.Status == EuQualificationStatus.NotQualified),
                $"damaged date of a timestamp: {impossible}");
            Require(Sign(renewed, "misspelled-timestamps").Qualification is { Problem: EuQualificationProblem.Unclear, List.Territory: "XA" } unreadableService &&
                    unreadableService.Message!.EndsWith("cannot read: XA."), "unreadable timestamping service");
            foreach (var source in new[] { lists, renewed })
                Require(Sign(source, "damaged-signer-country").Qualification is
                    { Status: EuQualificationStatus.NotChecked, Problem: EuQualificationProblem.Unclear or ListUnavailable }, "damaged country");
            // The certificate of the listed service has expired since.
            Require(Sign(lists, "expired-timestamps").Qualification is
                { Status: EuQualificationStatus.NotChecked, Problem: EuQualificationProblem.Unclear, List.Territory: "XA", ServiceName: null }, "expired timestamping service");
            Require(Sign(lists, "timestamp-after-closing").Qualification is
                { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable, List.Territory: "XE" }, "timestamp from a list that was closed before");
            // The unit lost its status before the timestamp, but the list still names the authority above it.
            Require(Sign(lists, "timestamp-from-withdrawn-unit") is
                { Trust.TimeSource: not PdfTrustTimeSource.Timestamp, Qualification: { Status: EuQualificationStatus.NotQualified, Problem: ServiceNotQualified } }, "withdrawn unit of a listed service");
            Require(Sign(lists, "document-timestamp-before-closing") is { Trust.Status: PdfTrustStatus.Trusted, Qualification: null }, "document timestamp from a closed list");
            // Trust gives no answer either if the list of the signer's country is missing, unless the application trusts someone itself.
            var without = Open(Without("XA.xml"));
            Require(Sign(without, "qualified", at) is { Trust: null, Qualification.Problem: ListUnavailable } &&
                    Sign(without, "qualified", at with { TrustedCertificates = [Load("commission.cer")] }).Trust is { Status: PdfTrustStatus.NotTrusted }, "missing list");
        }

        void CheckFiles()
        {
            var nested = new StringBuilder();
            for (int i = 0; i < 100_000; i++) nested.Append("<a>");
            EuTrustedListFile[] unreadable =
            [
                new("empty", default), new("page", "<html>Not found</html>"u8.ToArray()), new("text", "Not found"u8.ToArray()),
                new("nested", Encoding.UTF8.GetBytes(nested.ToString())),
                new("entity", "<!DOCTYPE a [<!ENTITY b \"b\">]><a>&b;</a>"u8.ToArray()),
                new("cut", Load("XA.xml").AsMemory(0, 5000))
            ];
            var result = Open([.. unreadable, .. all]);
            Require(result.Lists.SequenceEqual(lists.Lists) && result.UnusedFiles.Keys.Order().SequenceEqual(unreadable.Select(file => file.Name).Order()), "unreadable files");

            // A usable list wins over a damaged or a repeated one, in any order.
            var damaged = new EuTrustedListFile("damaged", Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Load("XA.xml")).Replace("Sequence>7<", "Sequence>9<").Replace("SequenceNumber>7<", "SequenceNumber>9<")));
            foreach (var files in new EuTrustedListFile[][] { [damaged, .. all], [.. all, damaged] })
            {
                var chosen = Open(files);
                Require(chosen.Lists[1] is { Status: EuTrustedListStatus.Verified, FileName: "XA.xml" } && chosen.UnusedFiles.Keys.Single() == "damaged", "damaged copy");
            }
            // The newest genuine issue counts.
            var next = Open([.. all, Read("XA-next.xml")]);
            Require(next.Lists[1].SequenceNumber == 8 && Check(next, "none stated 1").Problem == ServiceNotQualified && next.UnusedFiles.Keys.Single() == "XA.xml", "next issue");
            // A genuine issue that cannot be read could withdraw a service, so an older one does not replace it.
            foreach (var (name, status) in new[] { ("XA-damaged.xml", EuTrustedListStatus.Unreadable), ("XA-version.xml", EuTrustedListStatus.UnsupportedVersion),
                         ("XA-date.xml", EuTrustedListStatus.Unreadable), ("XA-unnumbered.xml", EuTrustedListStatus.Unreadable) })
                foreach (var files in new EuTrustedListFile[][] { [Read(name), .. all], [.. all, Read(name)] })
                {
                    var broken = Open(files);
                    Require(broken.Lists[1].Status == status && broken.UnusedFiles.Keys.Single() == "XA.xml" &&
                            Check(broken, "none stated 1") is { Status: EuQualificationStatus.NotChecked, Problem: ListUnavailable }, name);
                }
            var future = Open([Read("EU-version.xml"), .. all]);
            Require(future.Lists.Single().Status == EuTrustedListStatus.UnsupportedVersion && future.UnusedFiles.ContainsKey("EU-next.xml"), "list of lists with a future version");
            var unannounced = Open([Read("EU-unannounced.xml"), .. all]);
            Require(unannounced.Lists.Single().Status == EuTrustedListStatus.UnknownSigner, "list of lists that does not announce its signer");
            // Two versions of one issue. The one that can be used counts.
            foreach (var files in new EuTrustedListFile[][] { [Read("XA-old-version.xml"), .. all], [.. all, Read("XA-old-version.xml")] })
                Require(Open(files).Lists[1] is { Status: EuTrustedListStatus.Verified, FileName: "XA.xml" }, "one issue in two versions");
            // The name of a file does not matter.
            var sameName = Open([.. all, Read("XA-next.xml") with { Name = "XA.xml" }]);
            Require(sameName.Lists[1].SequenceNumber == 8 && sameName.UnusedFiles.Keys.Single() == "XA.xml", "two files with one name");
            // Also if the newest one has expired and an older one has not.
            var january = options with { Time = new DateTimeOffset(2027, 1, 15, 0, 0, 0, TimeSpan.Zero) };
            foreach (var files in new EuTrustedListFile[][] { [Read("XA-short.xml"), .. all], [.. all, Read("XA-short.xml")] })
            {
                var expired = EuTrustedLists.Open(files, january);
                Require(expired.Lists[1] is { Status: EuTrustedListStatus.Expired, SequenceNumber: 10 } && expired.UnusedFiles.ContainsKey("XA.xml") &&
                        Check(expired, "none stated 1").Status == EuQualificationStatus.NotChecked, "newest issue expired");
            }
            // An unsigned list cannot claim that it was closed.
            var fake = new EuTrustedListFile("fake", Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Load("XA.xml")).Replace("<dateTime>2027-05-01T00:00:00Z</dateTime>", "")));
            Require(Check(Open([.. Without("XA.xml"), fake]), "none stated 1").Message!.Contains("was changed"), "forged closing");
            var foreign = Open([Read("XA.xml") with { Name = "copy" }, .. all]);
            Require(foreign.Lists[1].Status == EuTrustedListStatus.Verified && foreign.UnusedFiles.Count == 1, "repeated list");
        }

        // The digests are in the text of the publication.
        static void CheckOfficialJournal() => Require(EuTrustedLists.OfficialJournalCertificates.Select(certificate => Convert.ToHexStringLower(SHA256.HashData(certificate.Span))).SequenceEqual(
        [
            "c0641c4f7d56c431b1c924742db7fce9c1eef7d7fd212113a2768486b3abcdc5", "e0a620fbb6747362bb933ac44169d676a553444716cf5f31605f12a22b8396b1",
            "df7e29360c34b2b8d6d5f40325c1d4d12c9922cecd33b7407674a74b2b3ca1e5", "b63d416744e7098bf9ec2caa596a93bc2468e37f8284ba65ecc061711bcbaa18",
            "236103f03a8031ae8f47f9059bf8de38564cdbfebedde4a597d50f8980aa653b", "d2064fdd70f6982dcc516b86d9d5c56aea939417c624b2e478c0b29de54f8474"
        ]), "Official Journal");

        async Task CheckDownload()
        {
            const string start = "https://example.invalid/EU-next.xml";
            var server = new ListServer(name => name is "XB.xml" ? null
                : name is "EU-unusable.xml" ? Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Load("EU-next.xml")).Replace("Invented Agency", "Changed")) : Load(name));
            using var client = new HttpClient(server);
            // The second issue needs the first one, which it names.
            var download = await EuTrustedListDownload.RunAsync(client, null, options, start);
            Require(string.Join(' ', download.Files.Select(file => file.Name)) == "EU-1.xml EU.xml XA.xml XE.xml" &&
                    string.Join(' ', download.Failures.Select(failure => failure.Territory)) == "XB XG XC XD XF XH", "files");
            var opened = EuTrustedLists.Open(download.Files, options);
            Require(opened.Lists.Count == lists.Lists.Count && Check(opened, "none stated 1").Status == EuQualificationStatus.Qualified, "downloaded lists");

            server.Requests.Clear();
            var some = await EuTrustedListDownload.RunAsync(client, ["xa", "ZZ"], options, start);
            Require(server.Requests.Order().SequenceEqual(["EU-next.xml", "EU.xml", "XA.xml"]) && some.Failures.Single().Territory == "ZZ", "chosen countries");
            // The lists call Greece EL.
            Require((await EuTrustedListDownload.RunAsync(client, ["GR"], options, start)).Failures.Single().Territory == "EL", "Greece");
            // Without the right certificate, no address in the list counts except issues on the same server.
            server.Requests.Clear();
            var foreign = await EuTrustedListDownload.RunAsync(client, null, new EuTrustedListOptions { Time = Now }, start);
            Require(server.Requests.SequenceEqual(["EU-next.xml", "EU.xml"]) && foreign.Files.Count == 0 &&
                    foreign.Failures.Count == 2 && foreign.Failures.All(failure => failure is { Territory: "EU", Message: not null }), "unknown signer");
            var nothing = await EuTrustedListDownload.RunAsync(client, null, options, "https://example.invalid/none.xml");
            Require(nothing.Files.Count == 0 && nothing.Failures.Single() is { Territory: "EU", Message: "The server answered with status 404." }, "no list of lists");
            var wrong = await EuTrustedListDownload.RunAsync(client, null, options, "file:///etc/hostname");
            Require(wrong.Files.Count == 0 && wrong.Failures.Count == 1, "not a web address");

            using var maintenance = new HttpClient(new ListServer(_ => "<html>Back soon</html>"u8.ToArray()));
            var closed = await EuTrustedListDownload.RunAsync(maintenance, null, options, start);
            Require(closed.Files.Count == 0 && closed.Failures.Single().Message.StartsWith("The file cannot be read"), "web page");

            using var partial = new HttpClient(new ListServer(name => name is "XA.xml" ? "<html>Back soon</html>"u8.ToArray() : Load(name)));
            var page = await EuTrustedListDownload.RunAsync(partial, ["XA"], options, start);
            Require(page.Files.Count == 2 && page.Failures.Single() is { Territory: "XA" } bad && bad.Message.StartsWith("The file cannot be read"), "web page in place of a country list");

            // An older list does not replace a saved one, but the same one does.
            var kept = await EuTrustedListDownload.RunAsync(client, ["XA"], options, start, [Read("EU-next.xml"), Read("EU.xml"), Read("XA-next.xml")]);
            Require(kept.Files.Count == 2 && kept.Failures.Single() is { Territory: "XA", Message: "There is a newer issue of this list." }, "saved country list");
            Require((await EuTrustedListDownload.RunAsync(client, ["XA"], options, start, all)).Files.Count == 3, "the same lists");
            var journal = await EuTrustedListDownload.RunAsync(client, ["XA"], options with { ListOfListsCertificates = [Load("commission.cer"), Load("commission-new.cer")] }, start,
                [Read("EU-new-journal.xml")]);
            Require(journal.Files.All(file => file.Name != "EU.xml") && journal.Failures.Single() is { Territory: "EU", Message: "There is a newer issue of this list." }, "saved list of lists");
            var replayed = await EuTrustedListDownload.RunAsync(client, ["XA"], options with { Time = new DateTimeOffset(2027, 1, 15, 0, 0, 0, TimeSpan.Zero) }, start,
                [Read("EU-next.xml"), Read("EU.xml"), Read("XA-short.xml")]);
            Require(replayed.Files.All(file => file.Name != "XA.xml") && replayed.Failures.Single().Territory == "XA", "older country list");
            // Also if the newer one has expired.
            var late = options with { Time = new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero), AcceptExpiredLists = true };
            var rolledBack = await EuTrustedListDownload.RunAsync(client, ["XA"], late, "https://example.invalid/EU.xml", [Read("EU-next.xml"), Read("EU.xml")]);
            Require(rolledBack.Files.Single().Name == "XA.xml" && rolledBack.Failures.Single().Territory == "EU", "older list of lists");
            // The saved list of lists is enough to download the countries.
            using var closedAtHome = new HttpClient(new ListServer(name => name.StartsWith("EU") ? "<html>Back soon</html>"u8.ToArray() : Load(name)));
            var others = await EuTrustedListDownload.RunAsync(closedAtHome, ["XA"], options, start, [Read("EU-next.xml"), Read("EU.xml")]);
            Require(others.Files.Single().Name == "XA.xml" && others.Failures.Single().Territory == "EU", "saved list of lists instead of a web page");
            Require((await EuTrustedListDownload.RunAsync(closedAtHome, ["XA"], options, start)).Failures.Select(failure => failure.Territory).SequenceEqual(["EU", "XA"]), "countries that were not tried");

            // A server sends the genuine list of another country, the list of lists, or damaged data.
            foreach (string sent in new[] { "XE.xml", "EU-next.xml", "", "br" })
            {
                using var mixed = new HttpClient(new ListServer(name => name is not "XA.xml" ? Load(name) : sent.Contains('.') ? Load(sent)
                    : throw (sent == "br" ? new InvalidOperationException("Damaged.") : new InvalidDataException("Damaged."))));
                var swapped = await EuTrustedListDownload.RunAsync(mixed, ["XA", "XE"], options, start);
                Require(string.Join(' ', swapped.Files.Select(file => file.Name)) == "EU-1.xml EU.xml XE.xml" && swapped.Failures.Single().Territory == "XA", "another list");
                var only = await EuTrustedListDownload.RunAsync(mixed, ["XA"], options, start);
                Require(only.Files.Count == 2 && only.Failures.Single().Territory == "XA", "another list alone");
            }
            // The Commission names a copy of the current issue among the earlier ones.
            using var twice = new HttpClient(new ListServer(name => Load(name is "EU.xml" ? "EU-next.xml" : name)));
            var copied = await EuTrustedListDownload.RunAsync(twice, ["XA"], options, start, [Read("EU.xml")]);
            Require(copied.Files.Any(file => file.Name == "EU.xml") && copied.Files.Any(file => file.Name == "XA.xml") && copied.Failures.Count == 0, "copy of the current issue");
            // Only the saved issue announces the signer of the new one, so it comes back under a name that does not collide.
            using var partly = new HttpClient(new ListServer(name => name is "EU.xml" ? null : Load(name)));
            var proven = await EuTrustedListDownload.RunAsync(partly, ["XA"], options, start, [Read("EU.xml")]);
            Require(string.Join(' ', proven.Files.Select(file => file.Name)) == "EU-1.xml EU.xml XA.xml" && proven.Failures.Single().Territory == "EU" &&
                    Open(proven.Files).Lists[0].Status == EuTrustedListStatus.Verified && Open(copied.Files).Lists[0].Status == EuTrustedListStatus.Verified, "saved proof");
            // The new list of lists has a version that this package does not support. Until it expires, the saved one still names the countries.
            var saves = await EuTrustedListDownload.RunAsync(client, ["XA"], options, "https://example.invalid/EU-version.xml", [Read("EU-next.xml"), Read("EU.xml")]);
            Require(saves.Files.Single().Name == "XA.xml" && saves.Failures.Single() is { Territory: "EU" } unsupported && unsupported.Message.Contains("version 7"), "future version");
            // The first issue arrives and can be used alone, but the second one is needed too.
            using var gap = new HttpClient(new ListServer(name => name is "EU-changed.xml" ? null : Load(name)));
            var bridged = await EuTrustedListDownload.RunAsync(gap, ["XA"], options, "https://example.invalid/EU-changed-again.xml",
                [Read("EU-changed.xml") with { Name = "EU.xml" }, Read("EU-changed-again.xml") with { Name = "EU-6.xml" }]);
            Require(string.Join(' ', bridged.Files.Select(file => file.Name)) == "EU-5.xml EU-1.xml EU.xml XA.xml" &&
                    Open(bridged.Files).Lists[0] is { Status: EuTrustedListStatus.Verified, SequenceNumber: 6 }, "two changes of the signer");

            // The current issue is unusable, but an older one is not.
            var older = await EuTrustedListDownload.RunAsync(client, ["XA"], options, "https://example.invalid/EU-unusable.xml");
            Require(older.Files.Count == 2 && older.Failures.Single() is { Territory: "EU", Location: "https://example.invalid/EU-unusable.xml" }, "older issue");

            using var stuck = new HttpClient(new ListServer(_ => throw new HttpRequestException("No connection.")));
            Require((await EuTrustedListDownload.RunAsync(stuck, null, options, start)).Failures.Single().Message == "No connection.", "no connection");
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            bool isCanceled = false;
            try { await EuTrustedListDownload.RunAsync(client, null, options, start, cancellationToken: canceled.Token); }
            catch (OperationCanceledException) { isCanceled = true; }
            Require(isCanceled, "canceled");
        }

        EuQualification Check(EuTrustedLists source, string name, DateTimeOffset? time = null) =>
            source.CheckCertificate(certificates[name], [certificates["lower authority"]], time ?? Now);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "clock")]
    private static extern ref TimeProvider? Clock(EuTrustedLists lists);

    private sealed class FixedClock(DateTimeOffset time) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => time;
    }

    private sealed class ListServer(Func<string, byte[]?> load) : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = request.RequestUri!.AbsolutePath[1..];
            lock (Requests) Requests.Add(name);
            byte[]? content = null;
            if (request.RequestUri.Host == "example.invalid")
                try { content = load(name); }
                catch (FileNotFoundException) { }
            return Task.FromResult(content is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage { Content = new ByteArrayContent(content) });
        }
    }

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException($"Trusted list check failed: {name}");
    }
}
