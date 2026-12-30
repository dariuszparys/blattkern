using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blattkern;

internal enum Status { Pass, Refusal, Unexpected, NotRun }

/// <summary>One reader operation on one fixture. Detail holds the observation, refusal code or mismatch.</summary>
internal sealed record Outcome(string Operation, Status Status, string Detail);

internal sealed record FixtureResult(string Id, string Producer, string Structure, string? QpdfWarning, IReadOnlyList<Outcome> Outcomes,
    IReadOnlyDictionary<string, string> Documented);

internal static class CorpusRun
{
    internal static FixtureResult Run(string root, JsonElement fixture)
    {
        string path = Path.Combine(root, fixture.GetProperty("file").GetString()!);
        byte[] bytes = File.ReadAllBytes(path);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != fixture.GetProperty("sha256").GetString())
            throw new InvalidDataException($"{path} differs from the manifest. Run fixtures/corpus/verify.py.");

        MemoryStream Input() => new(bytes, writable: false);
        var outcomes = Read(fixture, bytes, () => PdfDocument.Open(path), password => PdfDocument.OpenReadOnly(path, password));
        var memory = Read(fixture, bytes, () => PdfDocument.Open(bytes), password => PdfDocument.OpenReadOnly(bytes, password));
        var stream = Read(fixture, bytes, () => PdfDocument.Open(Input()), password => PdfDocument.OpenReadOnly(Input(), password));
        outcomes.Add(Attempt(fixture, "inputs", () =>
            Difference(outcomes, memory, "memory") ?? Difference(outcomes, stream, "stream") ?? Observed("path, memory and stream agree")));
        var documented = new Dictionary<string, string>();
        if (fixture.TryGetProperty("refusals", out var refusals))
            foreach (var refusal in refusals.EnumerateObject())
                documented[refusal.Name] = refusal.Value.GetProperty("documented").GetString()!;
        return new FixtureResult(fixture.GetProperty("id").GetString()!, fixture.GetProperty("producer").GetString()!,
            fixture.GetProperty("structure").GetString()!, fixture.TryGetProperty("qpdfWarning", out var warning) ? warning.GetString() : null,
            outcomes, documented);
    }

    private static List<Outcome> Read(JsonElement fixture, byte[] original, Func<PdfDocument> open, Func<string, PdfDocument> openWithPassword)
    {
        var expected = fixture.GetProperty("expected");
        PdfDocument? pdf = null;
        var outcomes = new List<Outcome> { Attempt(fixture, "open", () => { pdf = open(); return Observed("opened"); }) };
        // An encrypted file is read with its password instead. The remaining operations use that document.
        outcomes.Add(!expected.TryGetProperty("encryption", out _) ? new Outcome("password", Status.NotRun, "") :
            Attempt(fixture, "password", () =>
            {
                string password = fixture.GetProperty("userPassword").GetString()!;
                try { openWithPassword("").Dispose(); return Mismatch("opened without the password"); }
                catch (PdfException error) when (error.ProtectionReason == PdfProtectionReason.IncorrectPassword) { }
                pdf = openWithPassword(password);
                return pdf.IsEncrypted ? Observed("opened with the user password") : Mismatch("IsEncrypted is false");
            }));
        using (pdf)
        {
            foreach (var (operation, check) in new (string, Func<PdfDocument, JsonElement, Check>)[]
                     { ("attachments", Attachments), ("specifications", Specifications), ("xmp", Xmp), ("information", Information), ("pages", Pages), ("inspection", Inspection) })
                outcomes.Add(pdf is null ? new Outcome(operation, Status.NotRun, "") : Attempt(fixture, operation, () => check(pdf, expected)));
            outcomes.Add(pdf is null ? new Outcome("append", Status.NotRun, "") :
                Attempt(fixture, "append", () => Append(pdf, original, expected)));
        }
        return outcomes;
    }

    /// <summary>A check returns its observation, or the way the result differs from the independent expectation.</summary>
    private readonly record struct Check(string? Observation, string? Mismatch);
    private static Check Observed(string observation) => new(observation, null);
    private static Check Mismatch(string mismatch) => new(null, mismatch);

    private static Outcome Attempt(JsonElement fixture, string operation, Func<Check> check)
    {
        string? refusal = fixture.TryGetProperty("refusals", out var refusals) && refusals.TryGetProperty(operation, out var entry)
            ? entry.GetProperty("code").GetString() : null;
        try
        {
            var result = check();
            if (result.Mismatch is not null) return new Outcome(operation, Status.Unexpected, result.Mismatch);
            return refusal is null
                ? new Outcome(operation, Status.Pass, result.Observation!)
                : new Outcome(operation, Status.Unexpected, $"expected the documented {refusal} refusal, but the operation succeeded");
        }
        catch (PdfException error)
        {
            return error.Code.ToString() == refusal
                ? new Outcome(operation, Status.Refusal, refusal)
                : new Outcome(operation, Status.Unexpected, $"{error.Code}: {error.Message}");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new Outcome(operation, Status.Unexpected, $"{error.GetType().Name}: {error.Message}");
        }
    }

    private static Check Append(PdfDocument pdf, byte[] original, JsonElement expected)
    {
        const string key = "0-test.txt";
        using var content = new MemoryStream("test"u8.ToArray());
        using var output = new MemoryStream();
        try { pdf.WriteWithAttachment(new PdfAttachmentRequest(key, "text/plain", content, 4), output); }
        catch (PdfException) when (output.Length != 0) { return Mismatch("a refused append wrote output"); }
        var result = output.GetBuffer().AsMemory(0, (int)output.Length);
        if (!result.Span.StartsWith(original)) return Mismatch("append changed the original prefix");
        // A refusal is expected only from the writer. A bad revision is always a failure.
        try { return CheckRevision(pdf, result, expected, key); }
        catch (PdfException error) { return Mismatch($"reopening the update failed with {error.Code}: {error.Message}"); }
    }

    private static Check CheckRevision(PdfDocument pdf, ReadOnlyMemory<byte> result, JsonElement expected, string key)
    {
        using var reopened = PdfDocument.Open(result);
        var files = reopened.ListAttachments();
        var added = files.Single(file => file.NameTreeKeys.Any(k => k.Text == key));
        if (added.DisplayName != key || !reopened.ReadAttachment(added.Handle).Span.SequenceEqual("test"u8))
            return Mismatch("incorrect appended attachment");
        var old = CheckAttachments(reopened, expected, files.Where(file => file.Handle != added.Handle).ToList());
        if (old.Mismatch is not null) return old;
        var before = pdf.ReadPageEvidence();
        var after = reopened.ReadPageEvidence();
        if (before.Count != after.Count || before.Zip(after).Any(pair =>
            pair.First.Number != pair.Second.Number || pair.Second.Error != null ||
            pair.First.CropBox != pair.Second.CropBox || pair.First.Rotation != pair.Second.Rotation ||
            pair.First.ImageCount != pair.Second.ImageCount || !pair.First.Glyphs.SequenceEqual(pair.Second.Glyphs)))
            return Mismatch("append changed page evidence");
        // Difference also compares this digest across the three input routes.
        return Observed(Convert.ToHexStringLower(SHA256.HashData(result.Span)));
    }

    private static Check Attachments(PdfDocument pdf, JsonElement expected) =>
        CheckAttachments(pdf, expected, pdf.ListAttachments());

    private static Check CheckAttachments(PdfDocument pdf, JsonElement expected, IReadOnlyList<PdfAttachment> files)
    {
        var wanted = expected.GetProperty("attachments");
        if (files.Count != wanted.GetArrayLength())
            return Mismatch($"expected {wanted.GetArrayLength()} attachments, found {files.Count}");
        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var payload = pdf.ReadAttachment(file.Handle);
            using var copy = new MemoryStream();
            pdf.CopyAttachmentTo(file.Handle, copy);
            if (!copy.GetBuffer().AsSpan(0, (int)copy.Length).SequenceEqual(payload.Span))
                return Mismatch($"attachment {i}: ReadAttachment and CopyAttachmentTo returned different bytes");
            var want = wanted[i];
            string wantedFile = Describe(Text(want, "displayName"), Text(want, "mediaType"), Text(want, "relationship"),
                want.GetProperty("declaredSize") is { ValueKind: JsonValueKind.Number } size ? size.GetInt64() : null,
                want.GetProperty("bytes").GetInt64(), Text(want, "sha256")!);
            string found = Describe(file.DisplayName, file.MediaType, file.Relationship, file.DeclaredSize, payload.Length,
                Convert.ToHexStringLower(SHA256.HashData(payload.Span)));
            if (found != wantedFile) return Mismatch($"attachment {i}: expected {wantedFile}; found {found}");
        }
        return Observed(files.Count == 1 ? "1 file" : $"{files.Count} files");

        static string Describe(string? name, string? type, string? relationship, long? declared, long bytes, string hash) =>
            $"{Show(name)}, type {Show(type)}, relationship {Show(relationship)}, declared size {declared?.ToString() ?? "none"}, {bytes} bytes, SHA-256 {hash}";
    }

    /// <summary>The second discovery route also includes specifications without embedded files.</summary>
    private static Check Specifications(PdfDocument pdf, JsonElement expected)
    {
        var files = pdf.ListFileSpecifications();
        var wanted = expected.TryGetProperty("fileSpecifications", out var specifications) ? specifications : expected.GetProperty("attachments");
        if (files.Count != wanted.GetArrayLength())
            return Mismatch($"expected {wanted.GetArrayLength()} file specifications, found {files.Count}");
        for (int i = 0; i < files.Count; i++)
        {
            var want = wanted[i];
            string wantedFile = $"{Show(Text(want, "displayName"))}, relationship {Show(Text(want, "relationship"))}, " +
                (Text(want, "sha256") is { } hash ? $"SHA-256 {hash}" : "no payload");
            string found = $"{Show(files[i].DisplayName)}, relationship {Show(files[i].Relationship)}, " +
                (pdf.ReadEmbeddedFile(files[i].Handle) is { } payload ? $"SHA-256 {Convert.ToHexStringLower(SHA256.HashData(payload.Span))}" : "no payload");
            if (found != wantedFile) return Mismatch($"file specification {i}: expected {wantedFile}; found {found}");
        }
        return Observed(files.Count == 1 ? "1 file" : $"{files.Count} files");
    }

    private static Check Xmp(PdfDocument pdf, JsonElement expected)
    {
        using var packet = new MemoryStream();
        bool present = pdf.TryCopyCatalogXmpTo(packet);
        var wanted = expected.GetProperty("xmp");
        if (wanted.ValueKind == JsonValueKind.Null)
            return present ? Mismatch($"expected no XMP packet, found {packet.Length} bytes") : Observed("no packet");
        if (!present) return Mismatch("expected an XMP packet, found none");
        string hash = Convert.ToHexStringLower(SHA256.HashData(packet.GetBuffer().AsSpan(0, (int)packet.Length)));
        return packet.Length == wanted.GetProperty("bytes").GetInt64() && hash == Text(wanted, "sha256")
            ? Observed($"{packet.Length} bytes")
            : Mismatch($"expected {wanted.GetProperty("bytes").GetInt64()} bytes with SHA-256 {Text(wanted, "sha256")}; found {packet.Length} bytes with {hash}");
    }

    private static Check Information(PdfDocument pdf, JsonElement expected)
    {
        var information = pdf.ReadInformation();
        var wanted = expected.GetProperty("information");
        int present = 0;
        foreach (var (name, found) in new[]
                 {
                     ("title", information.Title), ("author", information.Author), ("subject", information.Subject),
                     ("keywords", information.Keywords), ("creator", information.Creator), ("producer", information.Producer)
                 })
        {
            if (found != Text(wanted, name)) return Mismatch($"{name}: expected {Show(Text(wanted, name))}, found {Show(found)}");
            if (found is not null) present++;
        }
        return Observed(present == 1 ? "1 text field" : $"{present} text fields");
    }

    private static Check Pages(PdfDocument pdf, JsonElement expected)
    {
        var pages = pdf.ReadPageEvidence();
        if (pages.Count != expected.GetProperty("pages").GetInt32())
            return Mismatch($"expected {expected.GetProperty("pages").GetInt32()} pages, found {pages.Count}");
        // A failed page carries its own diagnostic. Classify the first one like any other refusal.
        if (pages.FirstOrDefault(page => page.Error is not null) is { } failed)
            throw new PdfException(failed.Error!.Value, $"page {failed.Number}: {failed.ErrorMessage}");
        if (expected.TryGetProperty("text", out var text))
            foreach (var snippet in text.EnumerateObject())
            {
                var glyphs = new StringBuilder();
                foreach (var glyph in pages[int.Parse(snippet.Name) - 1].Glyphs) glyphs.Append(glyph.Unicode);
                if (!Squeeze(glyphs.ToString()).Contains(Squeeze(snippet.Value.GetString()!), StringComparison.Ordinal))
                    return Mismatch($"page {snippet.Name}: the glyphs do not spell {Show(snippet.Value.GetString())}");
            }
        var linked = pdf.ListPageAttachments();
        if (!linked.Select(page => page.Number).SequenceEqual(pages.Select(page => page.Number)))
            return Mismatch($"expected page attachments for {pages.Count} pages, found {linked.Count}");
        foreach (var page in linked)
        {
            var names = expected.TryGetProperty("pageAttachments", out var byPage) && byPage.TryGetProperty(page.Number.ToString(), out var entry)
                ? entry.EnumerateArray().Select(name => name.GetString()!) : [];
            if (!page.Attachments.Select(file => file.DisplayName).SequenceEqual(names))
                return Mismatch($"page {page.Number}: expected files {string.Join(", ", names.Select(Show))}, " +
                                $"found {string.Join(", ", page.Attachments.Select(file => Show(file.DisplayName)))}");
        }
        var figures = pdf.ListFigureAttachments().Select(figure => FormattableString.Invariant(
            $"{figure.PageNumber} [{figure.Bounds.Left} {figure.Bounds.Bottom} {figure.Bounds.Right} {figure.Bounds.Top}] {figure.Title}: {string.Join(", ", figure.Attachments.Select(file => file.DisplayName))}")).ToArray();
        var known = expected.TryGetProperty("figures", out var areas) ? areas.EnumerateArray().Select(area => area.GetString()!) : [];
        if (!figures.SequenceEqual(known))
            return Mismatch($"expected figures {string.Join("; ", known.Select(Show))}, found {string.Join("; ", figures.Select(Show))}");
        int count = pages.Sum(page => page.Glyphs.Count), images = pages.Sum(page => page.ImageCount);
        if (expected.TryGetProperty("images", out var wanted) && images != wanted.GetInt32())
            return Mismatch($"expected {wanted.GetInt32()} images, found {images}");
        return Observed($"{pages.Count} {(pages.Count == 1 ? "page" : "pages")}, {count} glyphs, {images} {(images == 1 ? "image" : "images")}");

        static string Squeeze(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
    }

    private static Check Inspection(PdfDocument pdf, JsonElement expected)
    {
        var findings = pdf.InspectPdfA3Carrier().Findings;
        if (findings.Count == 0) return Observed("no findings");
        return Observed(string.Join(", ", findings.GroupBy(finding => finding.Kind).OrderBy(group => group.Key.ToString(), StringComparer.Ordinal)
            .Select(group => group.Count() == 1 ? group.Key.ToString() : $"{group.Key} ×{group.Count()}")));
    }

    private static Check? Difference(List<Outcome> path, List<Outcome> other, string input)
    {
        for (int i = 0; i < path.Count; i++)
            if (path[i] != other[i])
                return Mismatch($"{path[i].Operation} from {input} gave {other[i].Status} ({other[i].Detail}), from a path {path[i].Status} ({path[i].Detail})");
        return null;
    }

    private static string? Text(JsonElement value, string name) => value.GetProperty(name).GetString();

    private static string Show(string? value)
    {
        if (value is null) return "none";
        var text = new StringBuilder("“");
        foreach (char c in value)
            text.Append(char.IsControl(c) ? $"\\u{(int)c:x4}" : c.ToString());
        return text.Append('”').ToString();
    }
}
