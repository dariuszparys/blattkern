using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Blattkern;
using static Blattkern.PdfSignatureIntegrity;

/// <summary>Reads the files that pyHanko and OpenSSL signed in fixtures/signed, and changed copies of them.</summary>
internal static class SignatureReadingChecks
{
    private const string Pades = "ETSI.CAdES.detached";
    private const string Pkcs7 = "adbe.pkcs7.detached";

    private static readonly (string File, string Format, PdfSignatureIntegrity Integrity, string? Signer)[] Files =
    [
        ("rsa", Pkcs7, Intact, "CN=Test Person"), ("ecdsa-timestamp", Pades, Intact, "CN=Test Second"),
        ("sha-512", Pades, Intact, "CN=Test Person"), ("certified", Pades, Intact, "CN=Test Person"),
        ("document-timestamp", "ETSI.RFC3161", Intact, "CN=Test Timestamps"),
        ("object-streams-encrypted", Pades, Intact, "CN=Test Person"),
        ("openssl", Pkcs7, Intact, "CN=Test OpenSSL"), ("openssl-no-attributes", Pkcs7, Intact, "CN=Test OpenSSL"),
        ("openssl-key-id", Pkcs7, Intact, "CN=Test OpenSSL"), ("openssl-pss", Pkcs7, Intact, "CN=Test OpenSSL"),
        ("openssl-pss-key", Pkcs7, Intact, "CN=Test OpenSSL"), ("openssl-extra-certificate", Pkcs7, Intact, "CN=Test OpenSSL"),
        ("openssl-indirect-values", Pkcs7, Intact, "CN=Test OpenSSL"),
        // The signature names its certificate, so another one with the same key cannot take its place.
        ("openssl-cades", Pkcs7, Intact, "CN=Test Original"), ("openssl-cades-swapped", Pkcs7, Invalid, "CN=Test Impostor"),
        ("openssl-old-cades", Pkcs7, Intact, "CN=Test Original"), ("openssl-old-cades-swapped", Pkcs7, Invalid, "CN=Test Impostor"),
        ("openssl-pss-long-salt", Pkcs7, NotChecked, "CN=Test OpenSSL"), ("openssl-sha-1", Pkcs7, NotChecked, "CN=Test OpenSSL"),
        ("openssl-own-content", Pkcs7, NotChecked, "CN=Test OpenSSL"), ("openssl-no-certificate", Pkcs7, NotChecked, null),
    ];

    internal static void Run(string fixtures)
    {
        byte[] Load(string name) => File.ReadAllBytes(Path.Combine(fixtures, "signed", name + ".pdf"));

        foreach (var (name, format, integrity, signer) in Files)
        {
            byte[] bytes = Load(name);
            var signature = Read(bytes).Single();
            string? subject = null;
            if (signature.SignerCertificate is { } certificate)
                using (var loaded = X509CertificateLoader.LoadCertificate(certificate.Span)) subject = loaded.Subject;
            Require(signature.Format == format && signature.Integrity == integrity && subject == signer &&
                    (signature.IntegrityMessage is null) == (integrity == Intact) &&
                    signature.CoversWholeDocument && signature.CoveredLength == bytes.Length, $"{name}: {signature}");
            Require(signature.Certificates.Count == (signer is null ? 0 : name == "openssl-extra-certificate" ? 2 : 1), $"{name}: certificates");
            Require((signature.Kind == PdfSignatureKind.DocumentTimestamp) == (name == "document-timestamp"), $"{name}: kind");
            Require(signature.Certification == name switch
                { "certified" => PdfCertificationLevel.FormFilling, "openssl-indirect-values" => PdfCertificationLevel.NoChanges, _ => null }, $"{name}: certification");
            if (signature.Kind == PdfSignatureKind.Signature)
                Require(signature is { FieldName: "Approval", Reason: "Released" }, $"{name}: field");

            using (var pdf = PdfDocument.OpenReadOnly(new MemoryStream(bytes, writable: false)))
                Require(pdf.ReadSignatures().Single().Integrity == integrity, $"{name}: stream input");

            // One changed bit in the comment after the header is enough. The hash shows it even if the signature itself cannot be checked.
            byte[] changed = [.. bytes];
            changed[11] ^= 1;
            Require(Read(changed).Single().Integrity == (name is "openssl-sha-1" or "openssl-own-content" ? NotChecked : Invalid), $"{name}: changed content");

            // Content after the signature leaves it intact, and the signed revision can still be opened by itself.
            if (name == "object-streams-encrypted") continue;
            byte[] updated = TestPdfFile.Revise(bytes, 9, "<< /Title (Other) >>", "/Info 9 0 R");
            var older = Read(updated).Single();
            Require(older.Integrity == integrity && !older.CoversWholeDocument && older.CoveredLength == bytes.Length, $"{name}: update");
            Require(Read(updated[..(int)older.CoveredLength]).Single().CoversWholeDocument, $"{name}: signed revision");
        }

        var stamped = Read(Load("ecdsa-timestamp")).Single();
        Require(stamped.Timestamp is { Integrity: Intact, IntegrityMessage: null, Time: { Year: 2026 }, Certificates.Count: 1 } &&
                stamped is { Name: "Test Person", Location: "Berlin", ClaimedSigningTime.Year: 2026 }, "signature timestamp");
        Require(Read(Load("document-timestamp")).Single().Timestamp is { Integrity: Intact, Time: { Year: 2026 } }, "document timestamp");
        Require(Read(Load("rsa")).Single().Timestamp is null, "no timestamp");
        Require(Read(Load("signed-twice")) is [{ FieldName: "Approval", Integrity: Intact, CoversWholeDocument: false },
            { FieldName: "Second", Integrity: Intact, CoversWholeDocument: true }], "two signatures");

        // Entries after the end of the range could be changed freely.
        Require(Read(Load("openssl-short-range")).Single() is { Integrity: Invalid, CoveredLength: 0 }, "short range");
        // A later revision can neither replace what an intact signature states nor hide the certification.
        byte[] indirect = Load("openssl-indirect-values");
        Require(Read(TestPdfFile.Revise(indirect, 12, "(Rejected)")).Single() is
            { Integrity: Intact, Reason: null, Certification: PdfCertificationLevel.NoChanges }, "replaced reason");
        Require(Read(TestPdfFile.Revise(indirect, 13, "<< /TransformMethod /FieldMDP >>")).Single() is
            { Integrity: Intact, Reason: "Released", Certification: PdfCertificationLevel.NoChanges }, "replaced certification");
        Require(Read(TestPdfFile.Revise(Load("certified"), 1, CatalogWithoutPermissions(Load("certified")))).Single() is
            { Integrity: Intact, Certification: PdfCertificationLevel.FormFilling }, "certification without the catalog entry");

        CheckChanges(Load("openssl"), Load("openssl-no-attributes"), Load("ecdsa-timestamp"));
        CheckFields(File.ReadAllBytes(Path.Combine(fixtures, "encrypted", "plain.pdf")));
    }

    private static void CheckChanges(byte[] signed, byte[] withoutAttributes, byte[] stamped)
    {
        string text = Encoding.Latin1.GetString(signed);
        void Changes(string what, string original, string changed, PdfSignatureIntegrity expected)
        {
            Require(original.Length == changed.Length && text.Contains(original), what);
            Require(Read(Encoding.Latin1.GetBytes(text.Replace(original, changed))).Single().Integrity == expected, what);
        }

        Changes("stated reason", "(Released)", "(Rejected)", Invalid);
        Changes("format", "/adbe.pkcs7.detached", "/adbe.pkcs7.detachex", NotChecked);
        Changes("range that does not start at zero", "/ByteRange [0 ", "/ByteRange [1 ", Invalid);
        string range = text[text.IndexOf("/ByteRange", StringComparison.Ordinal)..];
        range = range[..(range.IndexOf(']') + 1)];
        string[] numbers = range.Split(' ', ']');
        string Wider(int first, int second, int rest) => string.Create(CultureInfo.InvariantCulture,
            $"/ByteRange [0 {int.Parse(numbers[2], CultureInfo.InvariantCulture) + first:D7} {int.Parse(numbers[3], CultureInfo.InvariantCulture) + second:D7} {int.Parse(numbers[4], CultureInfo.InvariantCulture) + rest:D7}]");
        Changes("gap before the value", range, Wider(-1, 0, 0), Invalid);
        Changes("gap after the value", range, Wider(0, 1, -1), Invalid);
        Changes("range beyond the file", range, Wider(0, 0, 1), Invalid);
        Changes("range that ends early", range, Wider(0, 0, -1), Invalid);
        Changes("empty value", text[(text.IndexOf("/Contents <", StringComparison.Ordinal) + 11)..][..400], new string('0', 400), Invalid);

        // The last signature byte, before the padding.
        foreach (byte[] source in new[] { signed, withoutAttributes })
        {
            byte[] changed = [.. source];
            int end = changed.AsSpan().LastIndexOf("00> >>"u8);
            while (changed[end] == '0') end--;
            changed[end - 1] = changed[end - 1] == '1' ? (byte)'2' : (byte)'1';
            Require(Read(changed).Single().Integrity == Invalid, "changed signature value");
        }

        // The timestamp is outside the signature, so damage to it leaves the signature intact.
        string hex = Encoding.Latin1.GetString(stamped);
        // The content after id-smime-ct-TSTInfo holds the SHA-256 hash of the signature as an octet string.
        int info = hex.IndexOf("060b2a864886f70d0109100104", StringComparison.OrdinalIgnoreCase);
        info = hex.IndexOf("0420", hex.IndexOf("0609608648016503040201", info, StringComparison.OrdinalIgnoreCase), StringComparison.Ordinal) + 4;
        byte[] damaged = [.. stamped];
        damaged[info] = damaged[info] == '1' ? (byte)'2' : (byte)'1';
        Require(Read(damaged).Single() is { Integrity: Intact, Timestamp.Integrity: Invalid }, "changed timestamp");

        // The unsigned attributes follow the signature value. Their first object identifier is the timestamp's.
        damaged = [.. stamped];
        damaged[hex.IndexOf("060b2a864886f70d010910020e", StringComparison.OrdinalIgnoreCase) + 1] = (byte)'7';
        Require(Read(damaged).Single() is { Integrity: Intact, Timestamp: { Integrity: Invalid, Time: null } }, "damaged unsigned attributes");

        // A new dictionary with other details must not borrow the signature of the old one.
        int start = text.LastIndexOf("<< /Type /Sig ", StringComparison.Ordinal);
        string dictionary = text[start..text.IndexOf("\nendobj", start, StringComparison.Ordinal)];
        int number = int.Parse(text[..start].TrimEnd().Split('\n')[^1].Split(' ')[0], CultureInfo.InvariantCulture);
        Require(Read(TestPdfFile.Revise(signed, number, dictionary)).Single() is { Integrity: Invalid, CoveredLength: 0 }, "borrowed signature");
        // A later revision can empty the field.
        Require(Read(TestPdfFile.Revise(signed, number - 1, "<< /FT /Sig /T (Approval) >>")).Count == 0, "removed signature");
    }

    private static void CheckFields(byte[] plain)
    {
        const string signature = "<< /Type /Sig /SubFilter /adbe.pkcs7.detached /ByteRange [0 10 20 5] /Contents <00> /M (D:20260102030405Z) >>";
        static byte[] Pdf(string catalog, params string[] rest) =>
            TestPdfFile.Build([$"<< /Type /Catalog /Pages 2 0 R {catalog} >>", "<< /Type /Pages /Count 0 /Kids [] >>", .. rest], version: "1.7");

        Require(Read(plain).Count == 0, "unsigned file");
        Require(Read(Pdf("/AcroForm << /Fields [3 0 R] /SigFlags 1 >>", "<< /FT /Sig /T (Empty) >>")).Count == 0, "empty field");
        // The type and the value can come from different levels, and one signature is listed once.
        Require(Read(Pdf("/AcroForm << /Fields [3 0 R] >> /Perms << /DocMDP 5 0 R >>", "<< /FT /Sig /T (Form) /Kids [4 0 R] >>",
                "<< /T (Person) /V 5 0 R >>", signature)) is
            [{ FieldName: "Form.Person", Integrity: Invalid, Certification: null, ClaimedSigningTime: { Year: 2026, Day: 2 } }], "nested field");
        Require(Read(Pdf("/Perms << /DocMDP 3 0 R >>", signature.Replace("/M", "/Reference [<< /TransformMethod /DocMDP >>] /M"))) is
            [{ FieldName: null, Certification: PdfCertificationLevel.FormFilling }], "certification without a field");
        Require(Read(Pdf("/AcroForm << /Fields [3 0 R] >>", $"<< /FT /Sig /T (Direct) /V {signature} >>")) is
            [{ FieldName: "Direct", Integrity: Invalid }], "direct signature");

        Fails(PdfErrorCode.MalformedPdf, Pdf("/AcroForm << /Fields [3 0 R] >>", "<< /T (Loop) /Kids [3 0 R] >>"));
        Fails(PdfErrorCode.MalformedPdf, Pdf("/AcroForm << /Fields 7 >>"));
        // One damaged signature does not hide the next one.
        foreach (string damaged in new[] { "(text)", "99 0 R" })
            Require(Read(Pdf("/AcroForm << /Fields [3 0 R 4 0 R] >>", $"<< /FT /Sig /T (A) /V {damaged} >>", $"<< /FT /Sig /T (B) /V {signature} >>")) is
                [{ FieldName: "A", Integrity: Invalid }, { FieldName: "B" }], $"damaged signature {damaged}");
        // A certification with an unusable level is not reported as permissive.
        Require(Read(Pdf("/Perms << /DocMDP 3 0 R >>",
                signature.Replace("/M", "/Reference [<< /TransformMethod /DocMDP /TransformParams << /P 9 >> >>] /M"))) is
            [{ Certification: PdfCertificationLevel.NoChanges }], "unusable certification level");
        string many = string.Concat(Enumerable.Repeat($"<< /FT /Sig /V {signature} >> ", 257));
        Fails(PdfErrorCode.LimitExceeded, Pdf($"/AcroForm << /Fields [{many}] >>"));

        using var document = PdfDocument.Open(plain);
        try { document.ReadSignatures(new CancellationToken(canceled: true)); }
        catch (OperationCanceledException) { return; }
        throw new InvalidDataException("ReadSignatures ignored the cancellation.");
    }

    private static string CatalogWithoutPermissions(byte[] bytes)
    {
        string text = Encoding.Latin1.GetString(bytes);
        int start = text.LastIndexOf("\n1 0 obj", StringComparison.Ordinal) + 8;
        string catalog = text[start..text.IndexOf("endobj", start, StringComparison.Ordinal)];
        Require(catalog.Contains("/Perms"), "certified catalog");
        return catalog.Replace("/Perms", "/Other");
    }

    private static IReadOnlyList<PdfSignature> Read(byte[] bytes)
    {
        using var document = PdfDocument.OpenReadOnly(bytes);
        return document.ReadSignatures();
    }

    private static void Fails(PdfErrorCode code, byte[] bytes)
    {
        try { Read(bytes); }
        catch (PdfException error) when (error.Code == code) { return; }
        throw new InvalidDataException($"Expected {code} from ReadSignatures.");
    }

    private static void Require(bool condition, string what)
    {
        if (!condition) throw new InvalidDataException($"Incorrect signature result: {what}");
    }
}
