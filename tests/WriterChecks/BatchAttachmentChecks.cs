using System.Globalization;
using System.Text;
using Blattkern;

internal static class BatchAttachmentChecks
{
    private static readonly PdfAttachmentSources BothRegistrations =
        PdfAttachmentSources.EmbeddedFiles | PdfAttachmentSources.CatalogAf;

    internal static void Run(string fixtures)
    {
        byte[] carrier = File.ReadAllBytes(Path.Combine(fixtures, "no-attachment.pdf"));
        CheckManyFiles(carrier);
        CheckManyFiles(File.ReadAllBytes(Path.Combine(fixtures, "classic-invoice.pdf")));
        CheckManyFiles(File.ReadAllBytes(Path.Combine(fixtures, "reader", "xref-png-12.pdf")));
        CheckManyFiles(File.ReadAllBytes(Path.Combine(fixtures, "reader", "object-stream.pdf")));
        CheckNameTree();
        CheckWideNameTree();
        CheckArchivalSets(fixtures);
        CheckAssociations();
        CheckEmptyStreams(carrier);
        CheckSerializedLimits(carrier);
        CheckRefusals(carrier);
        CheckPublication(carrier);
        CheckCombinedLimit(carrier);
    }

    private static void CheckManyFiles(byte[] carrier)
    {
        using var pdf = PdfDocument.Open(carrier);
        var before = Contents(pdf);
        // Request order differs from key order, and one name needs a Unicode key.
        var added = Enumerable.Range(1, 99).Reverse()
            .ToDictionary(i => FormattableString.Invariant($"run-{i}.csv"), i => FormattableString.Invariant($"run,flow\n{i},{i * i}\n"));
        added.Add("Prüfung 😀.csv", "ß");
        byte[] output = Write(pdf, Requests(added));
        Check(output.AsSpan().StartsWith(carrier) && Count(output, "startxref") == Count(carrier, "startxref") + 1,
            "A set adds one revision after the exact input.");
        Check(output.AsSpan().SequenceEqual(Write(pdf, Requests(added))), "Equal sets produce equal bytes.");

        using var reopened = PdfDocument.Open(output);
        CheckContents(reopened, before.Concat(added));
        var single = new Dictionary<string, string> { ["one.txt"] = "one" };
        using var expected = new MemoryStream();
        pdf.WriteWithAttachment(Requests(single)[0], expected);
        Check(expected.ToArray().AsSpan().SequenceEqual(Write(pdf, Requests(single))), "A set of one matches the single-file update.");
    }

    // Leaves at two depths leave gaps before, between, inside and after their key ranges.
    private static byte[] TreeCarrier()
    {
        static string Leaf(params string[] keys) =>
            $"<< /Names [{string.Join(' ', keys.Select(key => $"({key}) 9 0 R"))}] /Limits [({keys[0]}) ({keys[^1]})] >>";
        return TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles 4 0 R >> >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> >>",
            "<< /Kids [5 0 R 8 0 R 11 0 R] >>",
            "<< /Kids [6 0 R 7 0 R] /Limits [(d) (k)] >>",
            Leaf("d", "f"),
            Leaf("i", "k"),
            Leaf("n", "p"),
            "<< /Type /Filespec /F (old) /UF (old) /EF << /F 10 0 R >> >>",
            "<< /Type /EmbeddedFile /Length 3 >>\nstream\nold\nendstream",
            Leaf("s", "u"),
        ], version: "1.7");
    }

    private static void CheckNameTree()
    {
        byte[] carrier = TreeCarrier();
        using var pdf = PdfDocument.Open(carrier);
        string[] existing = ["d", "f", "i", "k", "n", "p", "s", "u"];
        // Every combination of the possible gaps, so branches are updated alone and together.
        string[] gaps = ["a", "e", "g", "j", "l", "o", "q", "t", "z"];
        for (int mask = 1; mask < 1 << gaps.Length; mask++)
        {
            string[] names = [.. gaps.Where((_, i) => (mask & 1 << i) != 0)];
            byte[] output = Write(pdf, Requests(names.Reverse().ToDictionary(name => name, name => "new " + name)));
            // Listing checks that keys are ordered and every node's limits match its first and last keys.
            using var reopened = PdfDocument.Open(output);
            var files = reopened.ListAttachments();
            Check(files.SelectMany(file => file.NameTreeKeys).OrderBy(key => key.Position).Select(key => key.Text)
                .SequenceEqual(existing.Concat(names).Order(StringComparer.Ordinal)), "Expected all keys in order.");
            foreach (var file in files)
                Check(Text(reopened, file) == (file.DisplayName == "old" ? "old" : "new " + file.DisplayName), "Expected each file under its own key.");
        }

        // Two keys in one leaf need one copy of the leaf and its ancestors. Other branches stay shared.
        string update = Encoding.Latin1.GetString(Write(pdf, Requests(new() { ["e"] = "1", ["ee"] = "2" })).AsSpan(carrier.Length));
        Check(Count(update, " 0 obj\n") == 2 * 2 + 3 + 1 && update.Contains("8 0 R 11 0 R]", StringComparison.Ordinal),
            "Expected two files, one copy of the changed branch and the catalog.");
    }

    private static void CheckWideNameTree()
    {
        // Each leaf has 150 aliases for the old file. Parsing whole leaves on each search for /Limits
        // exhausts the default value budget before a single new key per leaf can be inserted.
        const int leaves = 100, keysPerLeaf = 150;
        static string Key(int leaf, int key) => FormattableString.Invariant($"{leaf:D3}-{key:D3}");
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles 4 0 R >> >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> >>",
            $"<< /Kids [{string.Join(' ', Enumerable.Range(7, leaves).Select(n => FormattableString.Invariant($"{n} 0 R")))}] >>",
            "<< /Type /Filespec /F (old) /EF << /F 6 0 R >> >>",
            "<< /Type /EmbeddedFile /Length 3 >>\nstream\nold\nendstream",
        };
        for (int i = 0; i < leaves; i++)
        {
            var pairs = Enumerable.Range(1, keysPerLeaf).Select(k => $"({Key(i, k)}) 5 0 R");
            objects.Add($"<< /Names [{string.Join(' ', pairs)}] /Limits [({Key(i, 1)}) ({Key(i, keysPerLeaf)})] >>");
        }
        using var pdf = PdfDocument.Open(TestPdfFile.Build(objects.ToArray(), version: "1.7"));
        var added = Enumerable.Range(0, leaves).ToDictionary(i => Key(i, 0), i => "new " + Key(i, 0));
        using var reopened = PdfDocument.Open(Write(pdf, Requests(added)));
        CheckContents(reopened, added.Append(new KeyValuePair<string, string>("old", "old")));
        Check(reopened.ListAttachments().Single(file => file.DisplayName == "old").NameTreeKeys.Count == leaves * keysPerLeaf,
            "All original aliases survive insertion across the entire tree.");
    }

    private static void CheckArchivalSets(string fixtures)
    {
        byte[] pages = TextDrawingFixture.Create(fixtures);
        using var pdf = PdfDocument.Open(pages);
        var metadata = new PdfA3Metadata { Title = "Flow test" };
        var generated = new PdfWriteOptions { Conversion = new PdfA3ConversionOptions("profile"u8.ToArray()) { Metadata = metadata } };
        var supplied = new PdfWriteOptions { Conversion = generated.Conversion with { Metadata = null }, ReplacementXmp = "<custom/>"u8.ToArray() };
        foreach (var options in new[] { generated, supplied })
        {
            byte[] first = Write(pdf, ArchivalRequests("z.csv", "a.txt"), options);
            Check(first.AsSpan().StartsWith(pages) && Count(first, "startxref") == 2, "Conversion adds one revision.");
            string update = Encoding.Latin1.GetString(first.AsSpan(pages.Length));
            Check(Count(update, "/GTS_PDFA1") == 1 && Count(update, "/CheckSum") == 2 && Count(update, "/Subtype /XML") == 1,
                "Conversion adds shared archival entries once and a checksum per file.");
            // The checksums belong to different contents, so the second file cannot reuse the first digest.
            foreach (string content in new[] { "content of z.csv", "content of a.txt" })
                Check(update.Contains(Convert.ToHexString(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(content))),
                    StringComparison.Ordinal), "Expected the MD5 of each file.");
            Check(update.Contains("/ModDate <" + Convert.ToHexString("D:20260514093000+02'00'"u8), StringComparison.Ordinal) &&
                update.Contains("/ModDate <" + Convert.ToHexString("D:20260515093000+02'00'"u8), StringComparison.Ordinal) &&
                update.Contains("/Desc <FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes("about z.csv")), StringComparison.Ordinal),
                "Expected each file's own date and description.");
            using var report = PdfDocument.Open(first);
            CheckRoles(report, ["z.csv", "a.txt"]);

            byte[] second = Write(report, ArchivalRequests("m.txt", "b.csv"), new PdfWriteOptions { IsPdfA3 = true });
            Check(second.AsSpan().StartsWith(first) && Count(second, "startxref") == 3, "Registration adds one revision.");
            using var final = PdfDocument.Open(second);
            CheckRoles(final, ["z.csv", "a.txt", "m.txt", "b.csv"]);
            using var packet = new MemoryStream();
            Check(final.TryCopyCatalogXmpTo(packet) && packet.ToArray().AsSpan().SequenceEqual(
                (options.ReplacementXmp ?? metadata.CreateXmp()).Span), "Expected the XMP packet to survive.");
            foreach (var mode in new[] { supplied, new PdfWriteOptions { IsPdfA3 = true } })
                ExpectDuplicate("a.txt", () => Write(report, ArchivalRequests("new.txt", "a.txt"), mode));
        }

        var incomplete = ArchivalRequests("a", "b");
        incomplete[1] = incomplete[1] with { ModificationTime = null };
        using var output = new MemoryStream();
        var error = Expect<ArgumentException>(() => pdf.WriteWithAttachments(incomplete, output, generated));
        Check(error.ParamName == "requests" && output.Length == 0 && incomplete.All(request => request.Content.Position == 0),
            "Expected the second request to be checked before reading the first.");

        static void CheckRoles(PdfDocument pdf, string[] names)
        {
            var files = pdf.ListAttachments();
            Check(files.Count == names.Length && files.All(file => file.Sources == BothRegistrations), "Expected both registrations.");
            foreach (var file in files)
            {
                bool data = file.DisplayName.EndsWith(".csv", StringComparison.Ordinal);
                Check(file.Relationship == (data ? "Data" : "Supplement") && file.MediaType == (data ? "text/csv" : "text/plain") &&
                    Text(pdf, file) == "content of " + file.DisplayName, "Expected each file's own role, type and content.");
                // Each set has two files, dated 14 and 15 May. Only a conversion records the offset. Other updates write UTC.
                var modified = new DateTimeOffset(2026, 5, 14 + Array.IndexOf(names, file.DisplayName) % 2, 9, 30, 0, TimeSpan.FromHours(2));
                Check(file.Description == "about " + file.DisplayName && file.CreationTime is null &&
                    file.ModificationTime is { } time &&
                    time.EqualsExact(Array.IndexOf(names, file.DisplayName) < 2 ? modified : modified.ToUniversalTime()), "Expected each file's own description and date.");
            }
            Check(AssociationOrder(pdf, files).SequenceEqual(names), "Expected associations in request order.");
        }
    }

    private static PdfAttachmentRequest[] ArchivalRequests(params string[] names) => [.. names.Select((name, i) =>
    {
        bool data = name.EndsWith(".csv", StringComparison.Ordinal);
        var content = new MemoryStream(Encoding.UTF8.GetBytes("content of " + name));
        return new PdfAttachmentRequest(name, data ? "text/csv" : "text/plain", content, content.Length)
        {
            Relationship = data ? "Data" : "Supplement", Description = "about " + name,
            ModificationTime = new DateTimeOffset(2026, 5, 14 + i, 9, 30, 0, TimeSpan.FromHours(2))
        };
    })];

    // The writer allocates file specifications in request order. Read the catalog array to compare it with that order.
    private static IEnumerable<string> AssociationOrder(PdfDocument pdf, IReadOnlyList<PdfAttachment> files)
    {
        using var bytes = new MemoryStream();
        pdf.WriteWithAttachment(new PdfAttachmentRequest("~probe", "text/plain", Stream.Null, 0)
        {
            Relationship = "Unspecified", ModificationTime = DateTimeOffset.UnixEpoch
        }, bytes, new PdfWriteOptions { IsPdfA3 = true });
        string text = Encoding.Latin1.GetString(bytes.ToArray());
        int start = text.LastIndexOf("/AF [", StringComparison.Ordinal) + 5;
        string[] numbers = text[start..text.IndexOf(']', start)].Split(" 0 R", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string number in numbers[..files.Count])
        {
            int spec = text.IndexOf(FormattableString.Invariant($"\n{number} 0 obj\n"), StringComparison.Ordinal);
            string body = text[spec..text.IndexOf("endobj", spec, StringComparison.Ordinal)];
            yield return files.Single(file => body.Contains($"/F <{Convert.ToHexString(Encoding.ASCII.GetBytes(file.DisplayName))}>",
                StringComparison.Ordinal)).DisplayName;
        }
    }

    // PDF 2.0 permits a relationship on ordinary attachments, so one set can mix both kinds.
    private static void CheckAssociations()
    {
        byte[] carrier = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> >>",
        ], version: "2.0");
        using var pdf = PdfDocument.Open(carrier);
        var requests = Requests(new() { ["plain"] = "1", ["data"] = "2" });
        requests[1] = requests[1] with { Relationship = "Data" };
        using var reopened = PdfDocument.Open(Write(pdf, requests));
        var files = reopened.ListAttachments().ToDictionary(file => file.DisplayName);
        Check(files["plain"] is { Relationship: null, Sources: PdfAttachmentSources.EmbeddedFiles } &&
            files["data"] is { Relationship: "Data" } data && data.Sources == BothRegistrations, "Only the related file joins /AF.");

        // Each '#' expands to three bytes in a PDF name, taking the last relationship over 65,536 bytes.
        var oversized = Requests(new() { ["first"] = "1", ["last"] = "2" });
        oversized[1] = oversized[1] with { Relationship = new string('#', 21_846) };
        ExpectUnreadLimit(pdf, oversized);
    }

    private static void CheckEmptyStreams(byte[] carrier)
    {
        using var pdf = PdfDocument.Open(carrier);
        using var empty = new MemoryStream();
        using var output = new MemoryStream();
        var request = new PdfAttachmentRequest("empty", "text/plain", empty, 0);
        Expect<ArgumentException>(() => pdf.WriteWithAttachments([request], empty));
        Expect<ArgumentException>(() => pdf.WriteWithAttachments([request, request with { FileName = "same" }], output));

        byte[] storage = new byte[32];
        using var source = new MemoryStream(storage, 0, 1, writable: false, publiclyVisible: true);
        using var target = new MemoryStream(storage, 0, storage.Length, writable: true, publiclyVisible: true);
        target.SetLength(0);
        Expect<ArgumentException>(() => pdf.WriteWithAttachments([request with { Content = source, ContentLength = 1 }], target));

        pdf.WriteWithAttachments([request, .. Requests(new() { ["other"] = "data" })], output);
        using var reopened = PdfDocument.Open(output.ToArray());
        CheckContents(reopened, new Dictionary<string, string> { ["empty"] = "", ["other"] = "data" });
        using var single = new MemoryStream();
        pdf.WriteWithAttachment(request, single);
        using var one = PdfDocument.Open(single.ToArray());
        CheckContents(one, new Dictionary<string, string> { ["empty"] = "" });
    }

    private static void CheckSerializedLimits(byte[] carrier)
    {
        using var pdf = PdfDocument.Open(carrier);
        // Each Filespec fits, but the three hex-encoded Unicode keys together exceed 4 MiB.
        string prefix = new('ö', 350_000);
        ExpectUnreadLimit(pdf, Requests(new() { [prefix + "a"] = "1", [prefix + "b"] = "2", [prefix + "c"] = "3" }));

        for (int revision = 1; revision < 64; revision++)
            carrier = TestPdfFile.Revise(carrier, 1, "<< /Type /Catalog /Pages 2 0 R >>");
        using var full = PdfDocument.Open(carrier);
        ExpectUnreadLimit(full, Requests(new() { ["first"] = "1", ["last"] = "2" }));
    }

    private static void ExpectUnreadLimit(PdfDocument pdf, PdfAttachmentRequest[] requests)
    {
        using var output = new MemoryStream();
        ExpectPdf(PdfErrorCode.LimitExceeded, () => pdf.WriteWithAttachments(requests, output));
        Check(output.Length == 0 && requests.All(request => request.Content.Position == 0),
            "A revision that cannot be serialized must leave all input and output streams untouched.");
    }

    private static void CheckRefusals(byte[] carrier)
    {
        using var pdf = PdfDocument.Open(carrier);
        using var output = new MemoryStream();
        void Unread(PdfAttachmentRequest[] requests, string reason) =>
            Check(output.Length == 0 && requests.All(request => request.Content.CanRead && request.Content.Position == 0), reason);

        Check(Expect<ArgumentException>(() => pdf.WriteWithAttachments([], output)).ParamName == "requests", "Expected a nonempty set.");
        Expect<ArgumentNullException>(() => pdf.WriteWithAttachments(null!, output));
        Expect<ArgumentNullException>(() => pdf.WriteWithAttachments([null!], output));

        var repeated = Requests(new() { ["a"] = "1", ["ü"] = "2", ["b"] = "3" });
        repeated[2] = repeated[2] with { FileName = "ü" };
        ExpectDuplicate("ü", () => pdf.WriteWithAttachments(repeated, output));
        Unread(repeated, "A name repeated within the set stops before reading.");

        using var tree = PdfDocument.Open(TreeCarrier());
        foreach (string name in new[] { "d", "k", "n", "u" })
        {
            var conflict = Requests(new() { ["a"] = "1", ["m"] = "2", [name] = "3", ["z"] = "4" });
            ExpectDuplicate(name, () => tree.WriteWithAttachments(conflict, output));
            Unread(conflict, "An existing name stops before reading.");
        }

        var shared = Requests(new() { ["a"] = "12", ["b"] = "34" });
        shared[1] = shared[1] with { Content = shared[0].Content };
        Expect<ArgumentException>(() => pdf.WriteWithAttachments(shared, output));
        Unread(shared, "A shared stream stops before reading.");

        var invalid = Requests(new() { ["a"] = "1", ["b"] = "2" });
        foreach (var second in new[]
        {
            invalid[1] with { FileName = "line\nbreak" }, invalid[1] with { MediaType = "text" }, invalid[1] with { ContentLength = -1 },
        })
            Expect<ArgumentException>(() => pdf.WriteWithAttachments([invalid[0], second], output));
        Expect<ArgumentException>(() => pdf.WriteWithAttachments([invalid[0], invalid[1] with { Content = output }], output));
        ExpectPdf(PdfErrorCode.UnsupportedFeature, () => pdf.WriteWithAttachments([invalid[0], invalid[1] with { Relationship = "Data" }], output));
        ExpectPdf(PdfErrorCode.LimitExceeded, () => pdf.WriteWithAttachments([invalid[0], invalid[1] with { ContentLength = (64 << 20) + 1 }], output));
        Unread(invalid, "An invalid second request stops before reading the first.");
    }

    private static void CheckPublication(byte[] carrier)
    {
        string directory = Directory.CreateTempSubdirectory("blattkern-batch-").FullName;
        string target = Path.Combine(directory, "report.pdf");
        try
        {
            using var pdf = PdfDocument.Open(carrier);
            var set = Requests(new() { ["a"] = "first", ["b"] = "second" });
            Expect<EndOfStreamException>(() => pdf.WriteWithAttachments([set[0], set[1] with { ContentLength = 7 }], target));
            Nothing("a short second file");
            foreach (var request in set) request.Content.Position = 0;
            ExpectDuplicate("a", () => pdf.WriteWithAttachments([set[0], set[1] with { FileName = "a" }], target));
            Nothing("a conflicting name");

            using var stop = new CancellationTokenSource();
            using var interrupted = new ShortReadStream(new MemoryStream("second"u8.ToArray()), stop.Cancel);
            Expect<OperationCanceledException>(() => pdf.WriteWithAttachments([set[0], set[1] with { Content = interrupted }], target,
                cancellationToken: stop.Token));
            Nothing("cancellation while reading the second file");
            Check(interrupted.CanRead, "Cancellation leaves caller streams open.");

            foreach (var request in set) request.Content.Position = 0;
            pdf.WriteWithAttachments(set, target);
            using (var published = PdfDocument.Open(target)) CheckContents(published, new Dictionary<string, string> { ["a"] = "first", ["b"] = "second" });
            Check(Directory.GetFiles(directory).SequenceEqual([target]), "Expected only the published PDF.");
            Expect<IOException>(() => pdf.WriteWithAttachments(set, target));

            void Nothing(string reason) => Check(!Directory.EnumerateFileSystemEntries(directory).Any() &&
                set.All(request => request.Content.CanRead), $"Expected no file after {reason}.");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void CheckCombinedLimit(byte[] carrier)
    {
        const int fileLimit = 64 << 20;
        using var pdf = PdfDocument.Open(carrier);
        var files = Enumerable.Range(0, 4).Select(i => new PdfAttachmentRequest(FormattableString.Invariant($"{i}"),
            "application/octet-stream", new ZeroStream(), fileLimit)).ToList();
        using var output = new CountingOutput();
        var extra = new PdfAttachmentRequest("extra", "text/plain", new MemoryStream([1]), 1);
        ExpectPdf(PdfErrorCode.LimitExceeded, () => pdf.WriteWithAttachments([.. files, extra], output));
        Check(output.Written == 0 && extra.Content.Position == 0, "The combined limit stops before reading.");
        pdf.WriteWithAttachments([.. files, extra with { ContentLength = 0 }], output);
        Check(output.Written > 4L * fileLimit, "A set can reach the exact combined limit.");
    }

    private sealed class ZeroStream : ForwardOnlyStream
    {
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override int Read(byte[] buffer, int offset, int count)
        {
            buffer.AsSpan(offset, count).Clear();
            return count;
        }
    }

    private static PdfAttachmentRequest[] Requests(Dictionary<string, string> files) => [.. files.Select(file =>
    {
        var content = new MemoryStream(Encoding.UTF8.GetBytes(file.Value));
        return new PdfAttachmentRequest(file.Key, "text/plain", content, content.Length);
    })];

    private static byte[] Write(PdfDocument pdf, IReadOnlyList<PdfAttachmentRequest> requests, PdfWriteOptions? options = null)
    {
        using var output = new MemoryStream();
        pdf.WriteWithAttachments(requests, output, options);
        return output.ToArray();
    }

    private static string Text(PdfDocument pdf, PdfAttachment file) => Encoding.UTF8.GetString(pdf.ReadAttachment(file.Handle).Span);

    private static Dictionary<string, string> Contents(PdfDocument pdf) =>
        pdf.ListAttachments().ToDictionary(file => file.DisplayName, file => Text(pdf, file));

    private static void CheckContents(PdfDocument pdf, IEnumerable<KeyValuePair<string, string>> expected) =>
        Check(Contents(pdf).OrderBy(file => file.Key, StringComparer.Ordinal).SequenceEqual(
            expected.OrderBy(file => file.Key, StringComparer.Ordinal)), "Expected every earlier and new file with its own content.");

    private static int Count(byte[] pdf, string token) => Count(Encoding.Latin1.GetString(pdf), token);

    private static int Count(string text, string token) => text.Split(token).Length - 1;

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    private static T Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static PdfException ExpectPdf(PdfErrorCode code, Action action)
    {
        var error = Expect<PdfException>(action);
        Check(error.Code == code, string.Create(CultureInfo.InvariantCulture, $"Expected {code}, got {error.Code}."));
        return error;
    }

    private static void ExpectDuplicate(string name, Action action) =>
        Check(ExpectPdf(PdfErrorCode.DuplicateAttachment, action).Message.Contains($"\"{name}\"", StringComparison.Ordinal),
            "Expected the conflicting filename in the message.");
}
