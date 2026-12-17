using Blattkern;

internal static class DirectAttachmentChecks
{
    private const string Spec = "<< /Type /Filespec /F (fallback) /UF (same.txt) /AFRelationship /Data /EF << /F 4 0 R >> >>";
    private const string External = "<< /Type /Filespec /F (outside) >>";
    private const PdfAttachmentSources Both = PdfAttachmentSources.EmbeddedFiles | PdfAttachmentSources.CatalogAf;

    internal static void Run(string fixtures)
    {
        foreach (string value in new[] { Spec, "5 0 R" })
        {
            using var pdf = PdfDocument.Open(Carrier($"/AF [{value}]"));
            CheckFile(pdf, pdf.ListAttachments().Single(), PdfAttachmentSources.CatalogAf);
        }

        string tree = $"/Names << /EmbeddedFiles << /Names [(a) {Spec} (b) 5 0 R (c) 5 0 R] >> >>";
        string af = $"/AF [{External} {Spec} 5 0 R {Spec}]";
        using var mixed = PdfDocument.Open(Carrier(tree + af));
        var files = mixed.ListAttachments();
        if (files.Count != 4 || files.Select(file => file.Handle).Distinct().Count() != 4 ||
            files[0].NameTreeKeys is not [{ Text: "a", Position: 0 }] ||
            files[1].NameTreeKeys is not [{ Text: "b", Position: 1 }, { Text: "c", Position: 2 }] ||
            mixed.ListFileSpecifications().Count != 5)
            throw new InvalidDataException("Direct occurrences must stay distinct. Only references have aliases.");
        CheckFile(mixed, files[0], PdfAttachmentSources.EmbeddedFiles);
        CheckFile(mixed, files[1], Both);
        CheckFile(mixed, files[2], PdfAttachmentSources.CatalogAf);
        CheckFile(mixed, files[3], PdfAttachmentSources.CatalogAf);

        foreach (string malformed in new[] { tree.Replace("(a)", "(b)"), tree.Replace("(c)", "(a)"),
            tree.Replace("/Names [", "/Limits [(a)(z)] /Names ["), tree.Replace(Spec, "null"), "/AF [42]" })
        {
            using var pdf = PdfDocument.Open(Carrier(malformed));
            Reject(() => pdf.ListAttachments(), PdfErrorCode.MalformedPdf);
        }
        using var external = PdfDocument.Open(Carrier($"/AF [{Spec}]", streamFields: "/F (outside)"));
        var handle = external.ListAttachments().Single().Handle;
        Reject(() => external.ReadAttachment(handle), PdfErrorCode.UnsupportedFeature);
        Reject(() => external.CopyAttachmentTo(handle, Stream.Null), PdfErrorCode.UnsupportedFeature);
        Reject(() => external.ReadEmbeddedFile(handle), PdfErrorCode.UnsupportedFeature);

        CheckUpdate(File.ReadAllBytes(Path.Combine(fixtures, "corpus", "files", "pypdf-attachment.pdf")));
        CheckUpdate(Carrier(tree + af, "2.0"), associate: true);
        foreach (string registration in new[] { tree, af })
        {
            byte[] carrier = Carrier(registration);
            CheckUpdate(carrier);
            using var pdf = PdfDocument.Open(carrier);
            using var content = new MemoryStream("new"u8.ToArray());
            using var output = new MemoryStream();
            var request = new PdfAttachmentRequest("new.txt", "text/plain", content, 3)
                { Relationship = "Data", ModificationTime = DateTimeOffset.UnixEpoch };
            Reject(() => pdf.WriteWithAttachment(request, output, new PdfWriteOptions { IsPdfA3 = true }),
                PdfErrorCode.MalformedPdf);
            if (output.Length != 0 || content.Position != 0)
                throw new InvalidDataException("Registration must refuse direct specifications before copying.");
            pdf.WriteWithAttachment(request, output, new PdfWriteOptions
            {
                Conversion = new PdfA3ConversionOptions("profile"u8.ToArray()), ReplacementXmp = "<xmp/>"u8.ToArray()
            });
            using var converted = PdfDocument.Open(output.ToArray());
            var old = converted.ListAttachments().Where(a => a.DisplayName == "same.txt").ToList();
            if (old.Count != pdf.ListAttachments().Count) throw new InvalidDataException("Lost files during conversion.");
            foreach (var file in old) CheckFile(converted, file, registration == tree ? Both : PdfAttachmentSources.CatalogAf);
        }
    }

    private static byte[] Carrier(string entries, string version = "1.7", string streamFields = "") =>
        TestPdfFile.Build([
            $"<< /Type /Catalog /Pages 2 0 R {entries} >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> >>",
            $"<< /Type /EmbeddedFile /Subtype /text#2Fplain /Params << /Size 3 >> /Length 3 {streamFields} >>\nstream\nold\nendstream",
            Spec
        ], "/ID [<abcd><abcd>]", version);

    private static void CheckFile(PdfDocument pdf, PdfAttachment file, PdfAttachmentSources sources)
    {
        if (file is not { FileName: "fallback", UnicodeFileName: "same.txt", DisplayName: "same.txt",
                MediaType: "text/plain", DeclaredSize: 3, Relationship: "Data" } ||
            file.Sources != sources || !pdf.ReadAttachment(file.Handle).Span.SequenceEqual("old"u8))
            throw new InvalidDataException("Unexpected file metadata, source or contents.");
    }

    private static void CheckUpdate(byte[] input, bool associate = false)
    {
        using var pdf = PdfDocument.Open(input);
        using var output = new MemoryStream();
        using var content = new MemoryStream("new"u8.ToArray());
        pdf.WriteWithAttachment(new PdfAttachmentRequest("new.txt", "text/plain", content, 3)
            { Relationship = associate ? "Data" : null }, output);
        byte[] result = output.ToArray();
        using var updated = PdfDocument.Open(result);
        var added = updated.ListAttachments().Single(file => file.DisplayName == "new.txt");
        var old = updated.ListAttachments().Where(file => file != added).ToList();
        if (!result.AsSpan().StartsWith(input) || !updated.ReadAttachment(added.Handle).Span.SequenceEqual("new"u8) ||
            added.Sources != (associate ? Both : PdfAttachmentSources.EmbeddedFiles) || old.Count != pdf.ListAttachments().Count)
            throw new InvalidDataException("Unexpected incremental update.");
        for (int i = 0; i < old.Count; i++)
        {
            var before = pdf.ListAttachments()[i];
            if (old[i].Sources != before.Sources || old[i].DisplayName != before.DisplayName ||
                !updated.ReadAttachment(old[i].Handle).Span.SequenceEqual(pdf.ReadAttachment(before.Handle).Span))
                throw new InvalidDataException("Existing attachment changed during append.");
        }
    }

    private static void Reject(Action action, PdfErrorCode expected)
    {
        try { action(); }
        catch (PdfException error) when (error.Code == expected) { return; }
        throw new InvalidDataException($"Expected {expected}.");
    }
}
