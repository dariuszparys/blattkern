using System.Net;
using System.Net.Sockets;
using System.Text;
using Blattkern;
using static Blattkern.PdfTrustProblem;

/// <summary>Checks the files in fixtures/trust, whose certificates come from invented authorities.</summary>
internal static class SignatureTrustChecks
{
    private static readonly DateTimeOffset Later = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Stamped = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    internal static void Run(string fixtures)
    {
        byte[] Load(string name) => File.ReadAllBytes(Path.Combine(fixtures, "trust", name));
        PdfSignature Signature(string name)
        {
            using var pdf = PdfDocument.OpenReadOnly(Load(name + ".pdf"));
            var signature = pdf.ReadSignatures().Single();
            Require(signature.Integrity == PdfSignatureIntegrity.Intact, $"{name}: integrity");
            return signature;
        }
        ReadOnlyMemory<byte> root = Load("test-root.cer"), issuer = Load("test-issuer.cer"), other = Load("other-root.cer"), person = Load("test-person.cer");
        var trustRoot = new PdfTrustOptions { TrustedCertificates = [root] };

        // The certificates name addresses on this server. Only the check for revoked certificates may use it.
        using var server = new IssuerServer(Path.Combine(fixtures, "trust"));

        // With today's date, because the certificates are valid until 2056.
        var trusted = Signature("chain").CheckTrust(trustRoot);
        Require(trusted is { Status: PdfTrustStatus.Trusted, Problem: null, Message: null, Revocation: PdfRevocationStatus.NotChecked,
                    TimeSource: PdfTrustTimeSource.CurrentTime, Timestamp: null, Chain.Count: 3 } &&
                trusted.Chain[1].Span.SequenceEqual(issuer.Span) && trusted.Chain[2].Span.SequenceEqual(root.Span) &&
                (DateTimeOffset.UtcNow - trusted.Time).Duration() < TimeSpan.FromMinutes(5), $"chain: {trusted}");

        void Refused(string name, PdfTrustOptions options, PdfTrustProblem problem)
        {
            var result = Signature(name).CheckTrust(options);
            Require(result is { Status: PdfTrustStatus.NotTrusted, Message: not null } && result.Problem == problem, $"{name}: {result}");
        }
        void Accepted(string name, PdfTrustOptions options, int chain)
        {
            var result = Signature(name).CheckTrust(options);
            Require(result.Status == PdfTrustStatus.Trusted && result.Chain.Count == chain, $"{name}: {result}");
        }

        var trustOther = new PdfTrustOptions { TrustedCertificates = [other] };
        Refused("with-root", trustOther, UnknownAuthority);
        Refused("with-root", new PdfTrustOptions { UseSystemStore = true }, UnknownAuthority);
        Accepted("with-root", trustRoot with { UseSystemStore = true }, 3);
        Refused("chain", trustOther, IncompleteChain);
        Refused("missing-issuer", trustRoot, IncompleteChain);
        Accepted("missing-issuer", trustRoot with { IntermediateCertificates = [issuer] }, 3);
        // An intermediate certificate completes a chain but is not trusted by itself.
        Refused("missing-issuer", trustOther with { IntermediateCertificates = [issuer, root] }, UnknownAuthority);
        // The application can trust an authority below the root, or a single person, whether or not the root is known.
        foreach (string name in new[] { "chain", "with-root", "missing-issuer" })
        {
            Accepted(name, new PdfTrustOptions { TrustedCertificates = [issuer] }, 2);
            Accepted(name, new PdfTrustOptions { TrustedCertificates = [person] }, 1);
        }
        Refused("server", trustRoot, WrongUsage);
        Refused("web-issuer", trustRoot, WrongUsage);
        foreach (var (name, anchor) in new[] { ("sha-1", root), ("sha-1", issuer), ("sha-1-pss", root), ("short-key", root) })
        {
            var weak = Signature(name).CheckTrust(new PdfTrustOptions { TrustedCertificates = [anchor] });
            // Windows and macOS can refuse these chains themselves.
            Require(weak is { Status: PdfTrustStatus.NotChecked, Problem: null } ||
                    (!OperatingSystem.IsLinux() && weak.Status == PdfTrustStatus.NotTrusted), $"{name}: {weak}");
        }
        // It does not matter how a certificate is signed if the application trusts it directly.
        foreach (string name in new[] { "sha-1", "forged" })
            Accepted(name, new PdfTrustOptions { TrustedCertificates = [Signature(name).SignerCertificate!.Value] }, 1);
        // The first issuer has the right name but another key.
        Accepted("renewed-issuer", trustRoot, 3);
        Accepted("renewed-issuer", trustRoot with { IntermediateCertificates = [issuer] }, 3);
        foreach (var anchor in new[] { root, issuer })
        {
            var result = Signature("forged").CheckTrust(new PdfTrustOptions { TrustedCertificates = [anchor] });
            Require(result.Status == PdfTrustStatus.NotTrusted, $"forged: {result}");
        }
        foreach (var anchor in new[] { root, issuer, person })
        {
            var result = Signature("below-person").CheckTrust(new PdfTrustOptions { TrustedCertificates = [anchor] });
            Require(result.Status == PdfTrustStatus.NotTrusted, $"below-person: {result}");
        }

        // Only a trusted timestamp or the caller can move the check to an earlier time.
        Refused("expired", trustRoot, NotValidAtTime);
        Refused("expired", new PdfTrustOptions { TrustedCertificates = [issuer] }, NotValidAtTime);
        var earlier = Signature("expired").CheckTrust(trustRoot with { Time = Stamped });
        Require(earlier is { Status: PdfTrustStatus.Trusted, TimeSource: PdfTrustTimeSource.Caller } && earlier.Time == Stamped, $"earlier time: {earlier}");
        var confirmed = Signature("expired-timestamp").CheckTrust(trustRoot);
        Require(confirmed is { Status: PdfTrustStatus.Trusted, TimeSource: PdfTrustTimeSource.Timestamp, Timestamp.Status: PdfTrustStatus.Trusted } &&
                confirmed.Time == Stamped, $"trusted timestamp: {confirmed}");
        var unconfirmed = Signature("expired-other-timestamp").CheckTrust(trustRoot);
        Require(unconfirmed is { Status: PdfTrustStatus.NotTrusted, Problem: NotValidAtTime, TimeSource: PdfTrustTimeSource.CurrentTime,
            Timestamp.Status: PdfTrustStatus.NotTrusted }, $"other timestamp: {unconfirmed}");
        // Certificates for timestamps can be separate from those for signers, and none of them vouches for the other.
        Require(Signature("expired-timestamp").CheckTrust(trustRoot with { TimestampCertificates = [] }) is { Status: PdfTrustStatus.NotTrusted, Problem: NotValidAtTime,
            TimeSource: PdfTrustTimeSource.CurrentTime, Timestamp.Status: PdfTrustStatus.NotTrusted }, "no certificate for timestamps");
        Require(Signature("expired-other-timestamp").CheckTrust(trustRoot with { TimestampCertificates = [other] }) is
            { Status: PdfTrustStatus.Trusted, TimeSource: PdfTrustTimeSource.Timestamp }, "separate certificate for timestamps");
        Require(Signature("expired-timestamp").CheckTrust(new PdfTrustOptions { TrustedCertificates = [], TimestampCertificates = trustRoot.TrustedCertificates }) is
            { Status: PdfTrustStatus.NotTrusted, Timestamp.Status: PdfTrustStatus.Trusted }, "certificate only for timestamps");
        Refused("expired-timestamp", trustRoot with { Time = Later }, NotValidAtTime);
        Accepted("document-timestamp", trustRoot, 2);
        Refused("document-timestamp", trustOther, IncompleteChain);

        // A changed document says nothing about the signer.
        byte[] changed = Load("chain.pdf");
        changed[11] ^= 1;
        using (var pdf = PdfDocument.OpenReadOnly(changed))
            Require(pdf.ReadSignatures().Single().CheckTrust(trustRoot) is { Status: PdfTrustStatus.NotChecked, Problem: null, Message: not null }, "changed content");

        Require(server.Requests == 0, "the default settings used the network");
        var online = trustRoot with { CheckRevocation = true, RevocationTimeout = TimeSpan.FromSeconds(20) };
        foreach (var (name, expected) in new[] { ("chain", PdfRevocationStatus.NotRevoked), ("revoked", PdfRevocationStatus.Revoked) })
        {
            var result = Signature(name).CheckTrust(online);
            // macOS does not read the lists of a private authority.
            Require((result.Revocation == expected || (OperatingSystem.IsMacOS() && result.Revocation == PdfRevocationStatus.Unknown)) &&
                    (result.Status, result.Problem) == (result.Revocation == PdfRevocationStatus.Revoked
                        ? (PdfTrustStatus.NotTrusted, (PdfTrustProblem?)Revoked) : (PdfTrustStatus.Trusted, null)), $"{name} online: {result}");
        }
        Accepted("revoked", trustRoot, 3);
        // The other authority has no list on the server. A missing answer is reported and does not decide about the trust.
        var unanswered = Signature("expired-other-timestamp").CheckTrust(online with { TrustedCertificates = [other] }).Timestamp;
        Require(unanswered is { Status: PdfTrustStatus.Trusted, Revocation: PdfRevocationStatus.Unknown }, $"no answer: {unanswered}");
        // A platform can skip the check if the chain does not end at a root. Then there is no positive answer.
        foreach (string name in new[] { "chain", "revoked" })
        {
            var partial = Signature(name).CheckTrust(online with { TrustedCertificates = [issuer] });
            Require(partial.Revocation is PdfRevocationStatus.Unknown || partial.Revocation == (name == "revoked" ? PdfRevocationStatus.Revoked : PdfRevocationStatus.NotRevoked), $"{name} below the root: {partial}");
        }

        foreach (var invalid in new[] { new PdfTrustOptions(), new PdfTrustOptions { TrustedCertificates = [new byte[] { 48, 0 }] }, trustRoot with { RevocationTimeout = TimeSpan.Zero } })
            Require(Throws<ArgumentException>(() => Signature("chain").CheckTrust(invalid)), "invalid options");
        Require(Throws<OperationCanceledException>(() => Signature("chain").CheckTrust(trustRoot, new CancellationToken(canceled: true))), "cancellation");
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }

    private static void Require(bool condition, string what)
    {
        if (!condition) throw new InvalidDataException($"Incorrect trust result: {what}");
    }

    /// <summary>Serves the certificates and revocation lists at the address in the certificates.</summary>
    private sealed class IssuerServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 18139);
        private readonly Dictionary<string, byte[]> files;
        private int requests;

        internal IssuerServer(string directory)
        {
            // Answer only with these files, whatever a request names.
            files = Directory.GetFiles(directory, "*.c??").ToDictionary(path => Path.GetFileName(path), File.ReadAllBytes);
            // Another run of these checks can hold the address for a short time.
            for (int attempt = 0; ; attempt++)
                try { listener.Start(); break; }
                catch (SocketException) when (attempt < 60) { Thread.Sleep(500); }
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(); }
                    catch (Exception error) when (error is SocketException or ObjectDisposedException) { return; }
                    Interlocked.Increment(ref requests);
                    using (client)
                        try { await Answer(client.GetStream()); }
                        catch (IOException) { }
                }
            });
        }

        internal int Requests => Volatile.Read(ref requests);

        public void Dispose() => listener.Dispose();

        private async Task Answer(NetworkStream stream)
        {
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            string? first = await reader.ReadLineAsync();
            while (await reader.ReadLineAsync() is { Length: > 0 }) { }
            string name = first?.Split(' ').ElementAtOrDefault(1)?.Split('/')[^1] ?? "";
            byte[] body = files.GetValueOrDefault(name, []);
            string status = body.Length > 0 ? "200 OK" : "404 Not Found";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
            await stream.WriteAsync(body);
        }
    }
}
