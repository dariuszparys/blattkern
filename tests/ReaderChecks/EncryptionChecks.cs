using System.Text;
using Blattkern;

/// <summary>Reads the qpdf outputs in fixtures/encrypted and compares each one with the unencrypted source.</summary>
internal static class EncryptionChecks
{
    private const string Owner = "owner";

    private static readonly (string Name, string UserPassword)[] Readable =
    [
        ("rc4-40", ""), ("rc4-40-password", "secret"), ("rc4-128-linearized", ""), ("rc4-128-password", "Prüfung"),
        ("rc4-128-crypt-filter", ""), ("aes-128-object-streams", ""), ("aes-128-plain-metadata", "secret"),
        ("aes-256-object-streams", ""), ("aes-256-password", "Prüfung"), ("aes-256-plain-metadata", ""),
    ];

    internal static void Run(string fixtures)
    {
        string root = Path.Combine(fixtures, "encrypted");
        byte[] Load(string name) => File.ReadAllBytes(Path.Combine(root, name + ".pdf"));
        string expected;
        using (var plain = PdfDocument.OpenReadOnly(Load("plain")))
        {
            if (plain.IsEncrypted) throw new InvalidDataException("The source fixture is not encrypted.");
            expected = Describe(plain);
            Refuses(null, () => plain.WriteWithAttachment(new PdfAttachmentRequest("a", "text/plain", Stream.Null, 0), new MemoryStream()));
        }

        foreach (var (name, user) in Readable)
        {
            byte[] bytes = Load(name);
            Refuses(PdfProtectionReason.Encrypted, () => PdfDocument.Open(bytes).Dispose());
            foreach (string wrong in user.Length == 0 ? ["wrong", "Owner"] : new[] { "wrong", "", user + " " })
                Refuses(PdfProtectionReason.IncorrectPassword, () => PdfDocument.OpenReadOnly(bytes, wrong).Dispose());
            foreach (string password in new[] { user, Owner })
            {
                using var memory = PdfDocument.OpenReadOnly(bytes, password);
                Same(name, expected, memory);
                Refuses(null, () => memory.WriteWithAttachment(new PdfAttachmentRequest("a", "text/plain", Stream.Null, 0), new MemoryStream()));
            }
            using (var file = PdfDocument.OpenReadOnly(Path.Combine(root, name + ".pdf"), user)) Same(name, expected, file);
            using var input = new MemoryStream(bytes, writable: false);
            using (var stream = PdfDocument.OpenReadOnly(input, user, leaveOpen: true)) Same(name, expected, stream);
            if (!input.CanRead) throw new InvalidDataException("leaveOpen closed the caller's stream.");
            if (user.Length == 0)
                using (var empty = PdfDocument.OpenReadOnlyWithEmptyPassword(bytes)) Same(name, expected, empty);
        }

        foreach (string name in new[] { "aes-128-no-copying", "aes-256-no-copying" })
        {
            using var user = PdfDocument.OpenReadOnly(Load(name));
            Refuses(PdfProtectionReason.ExtractionNotPermitted, () => user.ReadPageEvidence());
            if (!expected.StartsWith(DescribeFiles(user), StringComparison.Ordinal))
                throw new InvalidDataException($"{name}: attachments and metadata must stay readable.");
            using var owner = PdfDocument.OpenReadOnly(Load(name), Owner);
            Same(name, expected, owner);
        }

        // One password for both roles gives the owner's rights.
        foreach (string name in new[] { "aes-128-same-password", "aes-256-same-password" })
            using (var both = PdfDocument.OpenReadOnly(Load(name), Owner)) Same(name, expected, both);

        Refuses(PdfProtectionReason.UnsupportedEncryption, () => PdfDocument.OpenReadOnly(Load("aes-256-revision-5")).Dispose());
        CheckSettings(Load);
        CheckRevisions(Load("rc4-40"));
    }

    private static void CheckSettings(Func<string, byte[]> load)
    {
        // Same-length changes keep every offset valid.
        foreach (var (name, original, changed, reason) in new (string, string, string, PdfProtectionReason)[]
                 {
                     ("rc4-40", "/Filter /Standard", "/Filter /Standarx", PdfProtectionReason.UnsupportedEncryption),
                     ("rc4-40", "/R 2", "/R 4", PdfProtectionReason.UnsupportedEncryption),
                     ("rc4-40", "/V 1", "/V 3", PdfProtectionReason.UnsupportedEncryption),
                     // The key depends on the permissions, so a changed value looks like a wrong password.
                     ("rc4-40", "/P -4", "/P -8", PdfProtectionReason.IncorrectPassword),
                     ("rc4-128-password", "/Length 128", "/Length 129", PdfProtectionReason.UnsupportedEncryption),
                     ("rc4-128-crypt-filter", "/CFM /V2", "/CFM /V3", PdfProtectionReason.UnsupportedEncryption),
                     ("aes-128-no-copying", "/CFM /AESV2", "/CFM /AESV3", PdfProtectionReason.UnsupportedEncryption),
                     ("aes-128-no-copying", "/StrF /StdCF", "/StrF /Other", PdfProtectionReason.UnsupportedEncryption),
                     // AES-256 keeps an encrypted copy of the permissions, which shows the change.
                     ("aes-256-no-copying", "/P -20", "/P -10", PdfProtectionReason.UnsupportedEncryption),
                     ("aes-256-plain-metadata", "/EncryptMetadata false", "/EncryptMetadata true ", PdfProtectionReason.UnsupportedEncryption),
                 })
        {
            string text = Encoding.Latin1.GetString(load(name));
            if (!text.Contains(original)) throw new InvalidDataException($"{name} has no {original}.");
            byte[] bytes = Encoding.Latin1.GetBytes(text.Replace(original, changed));
            Refuses(reason, () => PdfDocument.OpenReadOnly(bytes).Dispose(), $"{name}: {changed}");
        }

        string inBytes = Encoding.Latin1.GetString(load("rc4-128-password")).Replace("/Length 128", "/Length 16 ");
        using (var document = PdfDocument.OpenReadOnly(Encoding.Latin1.GetBytes(inBytes), "Prüfung"))
            if (document.ListAttachments().Count != 1) throw new InvalidDataException("A key length in bytes was not accepted.");
        // The file ID is part of the key.
        string invalidId = Encoding.Latin1.GetString(load("rc4-40")).Replace("/ID [", "/ID 9 0 R /X [");
        Refuses(PdfProtectionReason.UnsupportedEncryption, () => PdfDocument.OpenReadOnly(Encoding.Latin1.GetBytes(invalidId)).Dispose());

        // AES-256 does not use the ID.
        string emptyId = Encoding.Latin1.GetString(load("aes-256-no-copying")).Replace("/ID [", "/ID [] /X [");
        using (var document = PdfDocument.OpenReadOnly(Encoding.Latin1.GetBytes(emptyId)))
            if (document.ListAttachments().Count != 1) throw new InvalidDataException("An empty file ID was not accepted.");

        // This key was derived without an ID by an independent implementation of algorithms 2 and 5.
        const string withoutId = """
            << /Filter /Standard /V 2 /R 3 /Length 128 /P -4
            /O <000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f>
            /U <1fb6dd5f031c4b074e60e2349727007f00000000000000000000000000000000> >>
            """;
        string[] objects = ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 0 /Kids [] >>", withoutId];
        foreach (string trailer in new[] { "", " /ID []" })
        {
            byte[] bytes = TestPdfFile.Build(objects, "/Encrypt 3 0 R" + trailer, "1.7");
            using (var document = PdfDocument.OpenReadOnly(bytes))
                if (!document.IsEncrypted) throw new InvalidDataException("A file keyed without an ID was not accepted.");
            Refuses(trailer.Length == 0 ? PdfProtectionReason.IncorrectPassword : PdfProtectionReason.UnsupportedEncryption,
                () => PdfDocument.OpenReadOnly(bytes, "wrong").Dispose());
        }

        // The permission flags are 32 bits. Some producers write them unsigned.
        string signed = Encoding.Latin1.GetString(load("rc4-40"));
        int start = signed.IndexOf("/Encrypt ", StringComparison.Ordinal) + 9;
        int number = int.Parse(signed[start..].Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
        int position = signed.IndexOf($"\n{number} 0 obj\n", StringComparison.Ordinal) + $"\n{number} 0 obj\n".Length;
        string dictionary = signed[position..signed.IndexOf("\nendobj", position, StringComparison.Ordinal)];
        string id = signed[signed.IndexOf("/ID [", StringComparison.Ordinal)..];
        id = id[..(id.IndexOf(']') + 1)];
        byte[] revised = TestPdfFile.Revise(load("rc4-40"), number, dictionary.Replace("/P -4", "/P 4294967292"),
            $"/Encrypt {number} 0 R {id}");
        using (var document = PdfDocument.OpenReadOnly(revised))
            if (document.ListAttachments().Count != 1) throw new InvalidDataException("Unsigned permissions were not accepted.");
        // Two revisions with different encryption dictionaries have no common key.
        byte[] conflicting = TestPdfFile.Revise(load("rc4-40"), number, dictionary, $"/Encrypt {number - 1} 0 R {id}");
        Refuses(PdfProtectionReason.UnsupportedEncryption, () => PdfDocument.OpenReadOnly(conflicting).Dispose());
    }

    /// <summary>A revision without /Encrypt in an encrypted file has plain objects that must not be decrypted.</summary>
    private static void CheckRevisions(byte[] source)
    {
        string text = Encoding.Latin1.GetString(source);
        string id = text[text.IndexOf("/ID [", StringComparison.Ordinal)..];
        id = id[..(id.IndexOf(']') + 1)];
        byte[] revised = TestPdfFile.Revise(source, 9, "<< >>", id);
        Refuses(PdfProtectionReason.Encrypted, () => PdfDocument.Open(revised).Dispose());
        Refuses(PdfProtectionReason.UnsupportedEncryption, () => PdfDocument.OpenReadOnly(revised).Dispose());

        // An encryption dictionary can also be direct, and each revision repeats it.
        string dictionary = text[..text.IndexOf("/Filter /Standard", StringComparison.Ordinal)];
        dictionary = text[dictionary.LastIndexOf("<<", StringComparison.Ordinal)..];
        dictionary = dictionary[..(dictionary.IndexOf("\nendobj", StringComparison.Ordinal))];
        string direct = System.Text.RegularExpressions.Regex.Replace(text, "/Encrypt [0-9]+ 0 R", $"/Encrypt {dictionary}");
        byte[] twice = TestPdfFile.Revise(Encoding.Latin1.GetBytes(direct), 9, "<< >>", $"/Encrypt {dictionary} {id}");
        using (var document = PdfDocument.OpenReadOnly(twice))
            if (document.ReadAttachment(document.ListAttachments().Single().Handle).Length != 24)
                throw new InvalidDataException("A repeated direct encryption dictionary was not accepted.");
        byte[] changed = TestPdfFile.Revise(Encoding.Latin1.GetBytes(direct), 9, "<< >>", $"/Encrypt {dictionary.Replace("/P -4", "/P -8")} {id}");
        Refuses(PdfProtectionReason.UnsupportedEncryption, () => PdfDocument.OpenReadOnly(changed).Dispose());
    }

    private static string DescribeFiles(PdfDocument pdf)
    {
        var text = new StringBuilder();
        foreach (var file in pdf.ListAttachments())
            text.Append($"{file.DisplayName}|{file.Description}|{file.MediaType}|{file.Relationship}|")
                .Append(Convert.ToHexString(pdf.ReadAttachment(file.Handle).Span)).Append('\n');
        using var xmp = new MemoryStream();
        text.Append(pdf.TryCopyCatalogXmpTo(xmp)).Append(Convert.ToHexString(xmp.ToArray())).Append('\n');
        var information = pdf.ReadInformation();
        return text.Append($"{information.Title}|{information.Author}\n").ToString();
    }

    private static string Describe(PdfDocument pdf) => DescribeFiles(pdf) +
        string.Concat(pdf.ReadPageEvidence().Single().Glyphs.Select(glyph => glyph.Unicode));

    private static void Same(string name, string expected, PdfDocument pdf)
    {
        string found = Describe(pdf);
        if (!pdf.IsEncrypted || found != expected || !found.EndsWith("Encrypted page", StringComparison.Ordinal))
            throw new InvalidDataException($"{name} differs from the unencrypted source: {found}");
    }

    private static void Refuses(PdfProtectionReason? reason, Action action, string detail = "")
    {
        try { action(); }
        catch (PdfException error) when (error.Code == PdfErrorCode.ProtectedDocument && error.ProtectionReason == reason) { return; }
        catch (PdfException error) { throw new InvalidDataException($"{detail} expected {reason}, found {error.Code}/{error.ProtectionReason}: {error.Message}"); }
        throw new InvalidDataException($"{detail} expected {reason}, but the operation succeeded.");
    }
}
