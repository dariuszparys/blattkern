using System.Security.Cryptography;
using System.Text;
using Blattkern;
using static TestFontFile;

internal static class CarrierFontChecks
{
    internal static void Run(string fixtures)
    {
        byte[] lato = File.ReadAllBytes(Path.Combine(fixtures, "fonts", "Lato-Regular.ttf"));
        byte[] bold = File.ReadAllBytes(Path.Combine(fixtures, "fonts", "Lato-Bold.ttf"));
        if (Convert.ToHexStringLower(SHA256.HashData(bold)) != "8a0aace75d33794eece4b28187bfc1df0bbd2888b5d8a56e01788c8d65d16be1")
            throw new InvalidDataException("Lato Bold fixture digest changed.");
        var options = new PdfCarrierRepairOptions { Repairs = PdfCarrierRepairs.EmbedTrueTypeFonts, FontResolver = _ => lato };
        const string font = "<< /Type /Font /Subtype /TrueType /BaseFont /Lato-Regular /FirstChar 65 /LastChar 66 /Widths [677 999] /Encoding /WinAnsiEncoding >>";
        CheckAliases(lato, bold, options);
        CheckDifferences(lato, bold, options);
        CheckIdentity(lato, options);
        CheckFamilySpaces(lato, bold, options);
        CheckDescriptorStyle(bold, options);
        CheckProgramSharing(lato, options);
        CheckRenderingModes(font, options);
        byte[] original = Carrier(font, "BT /F 12 Tf [(A) 10 (A)] TJ ET");
        using var pdf = PdfDocument.Open(original);
        var result = pdf.RepairPdfA3Carrier(options);
        if (result.Fonts is not [{ BaseFont: "Lato-Regular", Status: PdfFontEmbeddingStatus.Embedded, ObjectNumber: 5, Page: 1 }] ||
            result.Inspection.Findings.Count != 0 || !result.Pdf.Span.StartsWith(original) || result.Pdf.Span.IndexOf(lato) < 0 ||
            !result.Pdf.Span.SequenceEqual(pdf.RepairPdfA3Carrier(options).Pdf.Span))
            throw new InvalidDataException("Embedding a compatible supplied font failed.");
        using var reopened = PdfDocument.Open(result.Pdf);
        if (!reopened.ReadPageEvidence().Single().Glyphs.SequenceEqual(pdf.ReadPageEvidence().Single().Glyphs) ||
            !reopened.RepairPdfA3Carrier(options).Pdf.Span.SequenceEqual(result.Pdf.Span))
            throw new InvalidDataException("Embedding changed glyph evidence or repeated the update.");

        CheckRefusal(original, options with { FontResolver = _ => null }, PdfFontEmbeddingStatus.Unavailable);
        var restricted = Edit(lato, data => Put16(data, Table(data, "OS/2") + 8, 2));
        CheckRefusal(original, options with { FontResolver = _ => restricted }, PdfFontEmbeddingStatus.EmbeddingForbidden);
        CheckRefusal(Carrier(font, "BT /F 12 Tf (B) Tj ET"), options, PdfFontEmbeddingStatus.IncompatibleMetrics);
        CheckRefusal(Carrier(font.Replace("Lato-Regular", "DifferentFont"), "BT /F 12 Tf (A) Tj ET"), options, PdfFontEmbeddingStatus.NameMismatch);
        CheckRefusal(Carrier(font.Replace("WinAnsiEncoding", "CustomEncoding"), "BT /F 12 Tf (A) Tj ET"), options, PdfFontEmbeddingStatus.UnsupportedEncoding);
        CheckRefusal(original, options with { FontResolver = _ => new byte[16] }, PdfFontEmbeddingStatus.UnsupportedFont);
        // The form inherits the selected font. Its first invocation uses a different font,
        // so a cache keyed only by the form reference would miss the later incompatible B.
        byte[] inherited = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font << /F 5 0 R /G 7 0 R >> /XObject << /X 6 0 R >> >> /Contents 4 0 R >>",
            TestPdfFile.Stream("BT /G 12 Tf ET /X Do BT /F 12 Tf ET /X Do"), font,
            TestPdfFile.Stream("BT (B) Tj ET").Replace("<< /Length", "<< /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Length"),
            font.Replace("677 999", "677 646.5")
        ], version: "1.7");
        using var shared = PdfDocument.Open(inherited);
        var sharedResult = shared.RepairPdfA3Carrier(options);
        if (!sharedResult.Fonts.Any(f => f.ObjectNumber == 5 && f.Status == PdfFontEmbeddingStatus.IncompatibleMetrics))
            throw new InvalidDataException("Missed the inherited font on a repeated form.");
        using var unused = PdfDocument.Open(Carrier(font, "BT /F 12 Tf [() 15] TJ () Tj ET"));
        if (unused.InspectPdfA3Carrier().Findings.Count != 0 ||
            unused.RepairPdfA3Carrier(options with { FontResolver = _ => throw new Exception("Resolved an unused font.") }).Fonts.Count != 0)
            throw new InvalidDataException("An unused font was reported.");
        CheckRefusal(Carrier(font.Replace("677 999", "677 /bad"), "BT /F 12 Tf (A) Tj ET"), options, PdfFontEmbeddingStatus.IncompatibleMetrics);
        const string mac = "<< /Type /Font /Subtype /TrueType /BaseFont /Lato-Regular /FirstChar 189 /LastChar 189 /Widths [808] /Encoding /MacRomanEncoding >>";
        CheckRefusal(Carrier(mac, "BT /F 12 Tf <BD> Tj ET"), options, PdfFontEmbeddingStatus.IncompatibleMapping);
        using var currency = PdfDocument.Open(Carrier(mac.Replace("189", "219").Replace("808", "580"), "BT /F 12 Tf <DB> Tj ET"));
        if (currency.RepairPdfA3Carrier(options).Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded }] ||
            currency.ReadPageEvidence().Single().Glyphs.Single().Unicode != "¤")
            throw new InvalidDataException("The PDF MacRoman currency glyph was not preserved.");
        using var space = PdfDocument.Open(Carrier(mac.Replace("189", "202").Replace("808", "256"), "BT /F 12 Tf <CA> Tj ET"));
        if (space.RepairPdfA3Carrier(options).Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded }] ||
            space.ReadPageEvidence().Single().Glyphs.Single().Unicode != "\u00a0")
            throw new InvalidDataException("The PDF MacRoman nonbreaking space must use the space glyph.");
    }

    private static string Face(string name, string width) =>
        $"<< /Type /Font /Subtype /TrueType /BaseFont /{name} /FirstChar 65 /LastChar 65 /Widths [{width}] " +
        $"/Encoding /WinAnsiEncoding /FontDescriptor << /Type /FontDescriptor /FontName /{name} /Flags 32 >> >>";

    private static void CheckAliases(byte[] regular, byte[] bold, PdfCarrierRepairOptions options)
    {
        string[] names = ["Lato", "Lato,Bold", "Lato-Regular", "Lato-Bold", "Lato"];
        byte[] original = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font << /F 5 0 R /G 6 0 R /H 7 0 R /I 8 0 R /J 9 0 R >> >> /Contents 4 0 R >>",
            TestPdfFile.Stream("BT 10 50 Td /F 12 Tf (A) Tj /G 12 Tf (A) Tj /H 12 Tf (A) Tj /I 12 Tf (A) Tj /J 12 Tf (A) Tj ET"),
            Face("Lato", "677"), Face("Lato,Bold", "694.5"), Face("Lato-Regular", "677"), Face("Lato-Bold", "694.5"), Face("Lato", "677")
        ], version: "1.7");
        var calls = new List<string>();
        ReadOnlyMemory<byte>? Resolve(string name)
        {
            calls.Add(name);
            return name is "Lato,Bold" or "Lato-Bold" ? bold : regular;
        }
        options = options with { FontResolver = Resolve };
        using var pdf = PdfDocument.Open(original);
        var result = pdf.RepairPdfA3Carrier(options);
        if (!calls.SequenceEqual(names.Distinct()) || !result.Fonts.Select(f => f.BaseFont).SequenceEqual(names) ||
            result.Fonts.Any(f => f.Status != PdfFontEmbeddingStatus.Embedded) || result.AppliedRepairs.Count != names.Length ||
            result.Inspection.Findings.Count != 0 || !result.Pdf.Span.StartsWith(original) ||
            !result.Pdf.Span.SequenceEqual(pdf.RepairPdfA3Carrier(options).Pdf.Span))
            throw new InvalidDataException($"Failed to resolve TrueType aliases and exact names: {string.Join(", ", result.Fonts)}.");
        using var reopened = PdfDocument.Open(result.Pdf);
        var glyphs = pdf.ReadPageEvidence().Single().Glyphs;
        if (glyphs.Count != names.Length || !glyphs.SequenceEqual(reopened.ReadPageEvidence().Single().Glyphs) ||
            !reopened.RepairPdfA3Carrier(options with { FontResolver = _ => throw new Exception("Resolved an embedded font.") })
                .Pdf.Span.SequenceEqual(result.Pdf.Span))
            throw new InvalidDataException("Alias repair changed glyphs or repeated the update.");

        // Supply exactly the advance of the wrong face so only the style can rule it out.
        const string text = "BT /F 12 Tf (A) Tj ET";
        CheckRefusal(Carrier(Face("Lato", "694.5"), text), options with { FontResolver = _ => bold }, PdfFontEmbeddingStatus.NameMismatch);
        foreach (string name in new[] { "Lato,Bold", "Lato,Italic", "Lato,Regular", "ABCDEF+Lato", "lato", "Other" })
            CheckRefusal(Carrier(Face(name, "677"), text), options with { FontResolver = _ => regular }, PdfFontEmbeddingStatus.NameMismatch);
        CheckRefusal(Carrier(Face("Lato", "677").Replace("/FontName /Lato", "/FontName /Other"), text), options,
            PdfFontEmbeddingStatus.NameMismatch);
        CheckRefusal(Carrier(Face("Lato", "677").Replace("/BaseFont /Lato", ""), text),
            options with { FontResolver = _ => throw new Exception("Resolved an unnamed font.") }, PdfFontEmbeddingStatus.NameMismatch);
        CheckRefusal(Carrier(Face("Lato", "678"), text), options, PdfFontEmbeddingStatus.IncompatibleMetrics);
    }

    private static void CheckDifferences(byte[] regular, byte[] bold, PdfCarrierRepairOptions options)
    {
        // Synthetic family names on the OFL faces. Code 65 is A in Regular and B in Bold.
        byte[] normal = WithNames(regular, (1, "Sample"), (2, "Regular"), (6, "Sample-Regular"));
        byte[] strong = WithNames(bold, (1, "Sample"), (2, "Bold"), (6, "Sample-Bold"));
        var resolve = options with { FontResolver = name => name == "Sample,Bold" ? strong : normal };
        byte[] original = TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources << /Font << /F 5 0 R /G 6 0 R >> >> /Contents 4 0 R >>",
            TestPdfFile.Stream("BT 10 50 Td /F 12 Tf (ABC) Tj /G 12 Tf [(@A) -25 (C)] TJ ET"),
            "<< /Type /Font /Subtype /TrueType /BaseFont /Sample /FirstChar 65 /LastChar 67 /Widths [677 646.5 528] " +
                "/Encoding << /BaseEncoding /WinAnsiEncoding /Differences [65 /A 67 /eacute] >> >>",
            "<< /Type /Font /Subtype /TrueType /BaseFont /Sample,Bold /FirstChar 64 /LastChar 67 /Widths [694.5 658.5 0 661.5] " +
                "/Encoding 7 0 R /ToUnicode 9 0 R >>",
            "<< /BaseEncoding /WinAnsiEncoding /Differences 8 0 R >>", "[64 /A /#42]",
            TestPdfFile.Stream("1 beginbfchar <41> <0042> endbfchar")
        ], version: "1.7");
        using var pdf = PdfDocument.Open(original);
        var result = pdf.RepairPdfA3Carrier(resolve);
        if (result.Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded }, { Status: PdfFontEmbeddingStatus.Embedded }] ||
            result.Inspection.Findings.Count != 0 || !result.Pdf.Span.StartsWith(original) ||
            !result.Pdf.Span.SequenceEqual(pdf.RepairPdfA3Carrier(resolve).Pdf.Span))
            throw new InvalidDataException($"Failed to preserve per-font Differences: {string.Join(", ", result.Fonts)}.");
        using var reopened = PdfDocument.Open(result.Pdf);
        var glyphs = pdf.ReadPageEvidence().Single().Glyphs;
        if (string.Concat(glyphs.Select(g => g.Unicode)) != "ABéABC" ||
            !glyphs.SequenceEqual(reopened.ReadPageEvidence().Single().Glyphs) ||
            !reopened.RepairPdfA3Carrier(resolve).Pdf.Span.SequenceEqual(result.Pdf.Span))
            throw new InvalidDataException("The Differences repair changed glyph evidence or was not idempotent.");

        // Even two dictionaries backed by the same program can disagree about code 65.
        using var shared = PdfDocument.Open(TestPdfFile.Revise(original, 6,
            "<< /Type /Font /Subtype /TrueType /BaseFont /Sample /FirstChar 64 /LastChar 67 /Widths [677 646.5 0 668] " +
            "/Encoding 7 0 R /ToUnicode 9 0 R >>"));
        var reused = shared.RepairPdfA3Carrier(resolve);
        if (reused.AppliedRepairs.Count != 2 || reused.Pdf.Span.Count(normal.AsSpan()) != 1)
            throw new InvalidDataException("Sharing the font program must preserve independent encodings.");

        using var mixed = PdfDocument.Open(TestPdfFile.Revise(original, 9, TestPdfFile.Stream("1 beginbfchar <41> <D800> endbfchar")));
        var partial = mixed.RepairPdfA3Carrier(resolve);
        if (partial.Fonts is not [{ ObjectNumber: 5, Status: PdfFontEmbeddingStatus.Embedded },
                { ObjectNumber: 6, Status: PdfFontEmbeddingStatus.IncompatibleMapping }] ||
            partial.AppliedRepairs is not [{ ObjectNumber: 5 }] || partial.Pdf.Span.IndexOf(strong) >= 0)
            throw new InvalidDataException("An invalid ToUnicode must only refuse the affected font.");

        CheckDifferenceMappings(regular, bold, options);
    }

    private static void CheckDifferenceMappings(byte[] regular, byte[] bold, PdfCarrierRepairOptions options)
    {
        const string text = "BT /F 12 Tf (A) Tj ET";
        static string Encoded(string differences, string width = "646.5") => Face("Lato", width).Replace("/WinAnsiEncoding",
            $"<< /BaseEncoding /WinAnsiEncoding /Differences {differences} >>");
        byte[] mapped = Carrier(Encoded("[65 /B]"), text);
        foreach (string invalid in new[] { "[65 /unknown]", "[65 /B 200 /uni0041]", "[65 /B /A.alt]", "[65 /0]",
            "[65 /dalethatafpatah]", "[65 /B 65 /A]", "[255 /B /A]", "[/B]", "[65 66 /B]", "[65 /B 66]",
            "[]", "[-1 /A]", "[256 /A]", "null", "/B", "99 0 R" })
            CheckRefusal(Carrier(Encoded(invalid), text),
                options with { FontResolver = _ => throw new InvalidDataException($"Resolved invalid Differences {invalid}.") },
                PdfFontEmbeddingStatus.UnsupportedEncoding);

        // Even a matching glyph in another Unicode cmap cannot stand in for the Microsoft BMP mapping.
        var other = (3, 10, Map12(('B', 'B', 6)));
        CheckRefusal(mapped, options with { FontResolver = _ => WithCmap(regular, other) }, PdfFontEmbeddingStatus.UnsupportedFont);
        CheckRefusal(mapped, options with { FontResolver = _ => WithCmap(regular, other, (3, 1, Map4('A', 3))) },
            PdfFontEmbeddingStatus.IncompatibleMapping);
        CheckRefusal(mapped, options with { FontResolver = _ => WithCmap(regular, (3, 1, Map4('B', 6)), (3, 1, Map4('B', 3))) },
            PdfFontEmbeddingStatus.UnsupportedFont);
        CheckRefusal(mapped, options with { FontResolver = _ => bold }, PdfFontEmbeddingStatus.NameMismatch);
        CheckRefusal(mapped, options with { FontResolver = _ => Edit(regular, f => Put16(f, Table(f, "OS/2") + 8, 2)) },
            PdfFontEmbeddingStatus.EmbeddingForbidden);
        CheckRefusal(Carrier(Encoded("[65 /B]", "677"), text), options, PdfFontEmbeddingStatus.IncompatibleMetrics);

        string withMap = Encoded("[65 /B]").Replace("/FirstChar", "/ToUnicode 6 0 R /FirstChar");
        foreach (string map in new[] { "1 beginbfchar <41> <0041> endbfchar", "1 beginbfchar <41> <> endbfchar",
            "1 beginbfchar <41> <00420043> endbfchar", "1 beginbfchar <41> <D800> endbfchar",
            "1 beginbfchar <0041> <0042> endbfchar", "2 beginbfchar <41> <0041> <41> <0042> endbfchar",
            "1 begincidchar <41> 65 endcidchar", "1 begincidrange <40> <41> 64 endcidrange",
            "1 beginbfrange <40> <41> <0041> endbfrange 1 beginbfchar <41> <0042> endbfchar", "/Other usecmap" })
            CheckRefusal(Carrier(withMap, text, TestPdfFile.Stream(map)), options, PdfFontEmbeddingStatus.IncompatibleMapping);
        CheckRefusal(Carrier(withMap, text, "<< >>"), options, PdfFontEmbeddingStatus.IncompatibleMapping);
        CheckRefusal(Carrier(withMap, text, TestPdfFile.Stream("").Replace("/Length", "/UseCMap /Other /Length")),
            options, PdfFontEmbeddingStatus.IncompatibleMapping);
        using var excessive = PdfDocument.Open(Carrier(withMap, text,
            TestPdfFile.Stream("1 beginbfchar <41> <0042> endbfchar 1 beginbfrange <0000> <FFFF> <0000> endbfrange")));
        try
        {
            excessive.RepairPdfA3Carrier(options);
            throw new InvalidDataException("A per-font refusal hid the ToUnicode mapping limit.");
        }
        catch (PdfException error) when (error.Code == PdfErrorCode.LimitExceeded) { }

        // An explicitly named nonbreaking space needs its own mapping, even if the
        // program has the regular space glyph used by WinAnsi at its duplicate position.
        CheckRefusal(Carrier(Encoded("[65 /nbspace]", "256"), text),
            options with { FontResolver = _ => WithCmap(regular, (3, 1, Map4(' ', 2))) }, PdfFontEmbeddingStatus.IncompatibleMapping);

        // An override can fill an otherwise undefined MacRoman slot.
        string mac = Encoded("[189 /B]").Replace("WinAnsi", "MacRoman").Replace("Char 65", "Char 189");
        using var overridden = PdfDocument.Open(Carrier(mac, "BT /F 12 Tf <BD> Tj ET"));
        if (overridden.RepairPdfA3Carrier(options).Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded }])
            throw new InvalidDataException("The override must take precedence over MacRoman.");
    }

    private static void CheckFamilySpaces(byte[] regular, byte[] bold, PdfCarrierRepairOptions options)
    {
        const string text = "BT /F 12 Tf (A) Tj ET";
        foreach (bool isBold in new[] { false, true })
        {
            string style = isBold ? "Bold" : "Regular", suffix = isBold ? ",Bold" : "";
            string width = isBold ? "694.5" : "677";
            byte[] Program(string family) => WithNames(isBold ? bold : regular,
                (1, family), (2, style), (6, "NorthWind-" + style), (16, family), (17, style));
            byte[] spaced = Program("North Wind");
            foreach (string spelling in new[] { "NorthWind", "North#20Wind" })
            {
                string requested = spelling.Replace("#20", " ") + suffix;
                using var pdf = PdfDocument.Open(Carrier(Face(spelling + suffix, width), text));
                var result = pdf.RepairPdfA3Carrier(options with { FontResolver = name =>
                    name == requested ? spaced : throw new InvalidDataException("Rewrote a resolver key.") });
                if (result.Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded } font] || font.BaseFont != requested)
                    throw new InvalidDataException($"Failed to embed the family alias {requested}.");
            }
            byte[] carrier = Carrier(Face("NorthWind" + suffix, width), text);
            foreach (string family in new[] { "North-Wind", "north Wind", "North\u00a0Wind", "North\tWind" })
                CheckRefusal(carrier, options with { FontResolver = _ => Program(family) }, PdfFontEmbeddingStatus.NameMismatch);
            byte[] ambiguous = WithNames(isBold ? bold : regular, (1, "North Wind"), (2, style),
                (6, "NorthWind-" + style), (16, "Nor thWind"), (17, style));
            CheckRefusal(carrier, options with { FontResolver = _ => ambiguous }, PdfFontEmbeddingStatus.NameMismatch);
        }
    }

    private static void CheckDescriptorStyle(byte[] bold, PdfCarrierRepairOptions options)
    {
        const string text = "BT /F 12 Tf (A) Tj ET";
        void Reject(string face, PdfCarrierRepairOptions resolve) =>
            CheckRefusal(Carrier(face, text), resolve, PdfFontEmbeddingStatus.NameMismatch);

        Reject(Face("Lato-Regular", "677").Replace("/FontName /Lato-Regular", "/FontName /Lato-Bold"), options);
        foreach (bool isBold in new[] { false, true })
        {
            string face = isBold ? Face("Lato,Bold", "694.5") : Face("Lato", "677");
            var resolve = isBold ? options with { FontResolver = _ => bold } : options;
            foreach (string entry in new[] { "/Flags 96", "/Flags 32 /ItalicAngle -12.5", "/Flags 32 /ItalicAngle 1",
                isBold ? "/Flags 32 /FontWeight 400" : "/Flags 32 /FontWeight 700.0" })
                Reject(face.Replace("/Flags 32", entry), resolve);
            if (!isBold) Reject(face.Replace("/Flags 32", "/Flags 262176"), resolve);

            string consistent = face.Replace("/Flags 32", isBold
                ? "/Flags 262176 /ItalicAngle 0 /FontWeight 700.0"
                : "/Flags 32 /ItalicAngle 0.0 /FontWeight 400");
            using var pdf = PdfDocument.Open(Carrier(consistent, text));
            if (pdf.RepairPdfA3Carrier(resolve).Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded }])
                throw new InvalidDataException("Rejected consistent font descriptor style.");
        }
    }

    private static void CheckProgramSharing(byte[] regular, PdfCarrierRepairOptions options)
    {
        static byte[] CarrierWith(params string[] names) => TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font << " +
                string.Join(" ", names.Select((_, i) => $"/F{i} {5 + i} 0 R")) + " >> >> /Contents 4 0 R >>",
            TestPdfFile.Stream("BT " + string.Join(" ", names.Select((_, i) => $"/F{i} 12 Tf (A) Tj")) + " ET"),
            .. names.Select(name => Face(name, "677"))
        ], version: "1.7");
        using var shared = PdfDocument.Open(CarrierWith("Lato", "Lato-Regular"));
        var result = shared.RepairPdfA3Carrier(options with { FontResolver = _ => regular.ToArray() });
        if (result.AppliedRepairs.Count != 2 || result.Pdf.Span.Count(regular.AsSpan()) != 1)
            throw new InvalidDataException("Two spellings of the same program must share a single FontFile2 stream.");

        // Same PostScript name and length with different bytes must not merge. The resolver reuses its buffer.
        byte[] buffer = [.. regular, 0];
        ReadOnlyMemory<byte>? Supply(string name)
        {
            buffer[^1] = (byte)name.Length;
            return buffer;
        }
        result = shared.RepairPdfA3Carrier(options with { FontResolver = Supply });
        foreach (string name in new[] { "Lato", "Lato-Regular" })
            if (result.Pdf.Span.IndexOf(Supply(name)!.Value.Span) < 0)
                throw new InvalidDataException("Combined distinct programs or retained mutable resolver storage.");

        const int max = 8 << 20;
        byte[] padded = new byte[max + 1];
        regular.CopyTo(padded, 0);
        using var five = PdfDocument.Open(CarrierWith("Other1", "Other2", "Other3", "Lato", "Lato-Regular"));
        result = five.RepairPdfA3Carrier(options with { FontResolver = _ => padded.AsMemory(0, max) });
        if (result.Fonts.Take(3).Any(f => f.Status != PdfFontEmbeddingStatus.NameMismatch) ||
            result.AppliedRepairs.Count != 2 || result.Pdf.Span.Count(regular.AsSpan()) != 1)
            throw new InvalidDataException("Repeated program bytes consumed the distinct program budget or bypassed identity checks.");

        void Limit(PdfDocument pdf, Func<string, ReadOnlyMemory<byte>?> resolver)
        {
            try { pdf.RepairPdfA3Carrier(options with { FontResolver = resolver }); }
            catch (PdfException error) when (error.Code == PdfErrorCode.LimitExceeded) { return; }
            throw new InvalidDataException("Missing supplied font byte limit.");
        }
        Limit(shared, _ => padded);
        Limit(five, _ => { padded[max - 1]++; return padded.AsMemory(0, max); });
        // Even repeated bytes are bounded. The thirteenth resolution would exceed 96 MiB.
        using var repeated = PdfDocument.Open(CarrierWith(Enumerable.Range(1, 13).Select(i => $"Other{i}").ToArray()));
        int calls = 0;
        Limit(repeated, _ => { calls++; return padded.AsMemory(0, max); });
        if (calls != 13) throw new InvalidDataException("Unexpected resolver byte limit.");
    }

    private static void CheckIdentity(byte[] lato, PdfCarrierRepairOptions options)
    {
        const string text = "BT /F 12 Tf (A) Tj ET";
        byte[] alias = Carrier(Face("Lato", "677"), text);
        void Refuse(byte[] bytes, PdfFontEmbeddingStatus status = PdfFontEmbeddingStatus.NameMismatch) =>
            CheckRefusal(alias, options with { FontResolver = _ => bytes }, status);

        Refuse(Edit(lato, f => Put16(f, Table(f, "OS/2") + 8, 2)), PdfFontEmbeddingStatus.EmbeddingForbidden);
        Refuse(WithCmap(lato, (3, 1, Map4('B', 3))), PdfFontEmbeddingStatus.IncompatibleMapping);
        Refuse(Edit(lato, f => Put16(f, Table(f, "OS/2") + 4, 700)));
        Refuse(Edit(lato, f => Put16(f, Table(f, "OS/2") + 62, 32)));
        Refuse(Edit(lato, f => Put16(f, Table(f, "head") + 44, 2)));
        Refuse(Edit(lato, f => Put32(f, Table(f, "post") + 4, 65536)));

        byte[] Names(params (int Id, string Value)[] records) => WithNames(lato, records);
        Refuse(Names((1, "Lato"), (2, "Regular")));
        Refuse(Names((1, "Lato"), (6, "Lato-Regular")));
        Refuse(Names((1, "Lato"), (2, "Regular"), (6, "Lato-Regular"), (6, "Other")));
        Refuse(Names((1, "Lato"), (2, "Regular"), (6, "Lato-Regular"), (16, "Other"), (17, "Regular")));
        Refuse(Names((1, "Lato"), (2, "Regular"), (6, "Lato-Regular"), (17, "Bold")));
        Refuse(Names((1, "Lato"), (2, "Regular"), (6, "ABCDEF+Lato-Regular")));
        byte[] ambiguous = Names((1, "Lato"), (1, "Other"), (2, "Regular"), (6, "Lato-Regular"));
        Refuse(ambiguous);
        using var exact = PdfDocument.Open(Carrier(Face("Lato-Regular", "677"), text));
        if (exact.RepairPdfA3Carrier(options with { FontResolver = _ => ambiguous }).Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded }])
            throw new InvalidDataException("An exact PostScript match must not require alias metadata.");

        byte[] tagged = Names((1, "Lato"), (2, "Regular"), (2, "Normal"), (6, "Example#MT"), (16, "Lato"), (17, "Regular"));
        byte[] Localize(string tag) => Edit(tagged, f =>
        {
            int table = Table(f, "name"), storage = table + U16(f, table + 4);
            Put16(f, table, 1);
            Put16(f, table + 6 + 2 * 12 + 4, 0x8000); // Language of "Normal"
            Put16(f, storage - 6, 1);
            Put16(f, storage - 4, Encoding.BigEndianUnicode.GetBytes(tag, f.AsSpan(storage + 128)));
            Put16(f, storage - 2, 128);
        });
        Refuse(Localize("en-GB"));
        Refuse(Edit(tagged, f => Put16(f, Table(f, "name") + 6 + 10, 0xffff)));
        byte[] localized = Localize("fr");
        using var pdf = PdfDocument.Open(alias);
        var result = pdf.RepairPdfA3Carrier(options with { FontResolver = _ => localized });
        var revision = result.Pdf.Span[alias.Length..];
        if (result.Fonts is not [{ Status: PdfFontEmbeddingStatus.Embedded }] ||
            revision.IndexOf("/BaseFont /Example#23MT "u8) < 0 || revision.IndexOf("/FontName /Example#23MT "u8) < 0)
            throw new InvalidDataException("Expected a single escape of the verified PostScript name.");
    }

    // Synthetic Windows English names isolate identity from Lato's glyphs and metrics.
    // Leave room for one optional format 1 language tag after the name records.
    internal static byte[] WithNames(byte[] font, params (int Id, string Value)[] records) => Edit(font, f =>
    {
        int table = Table(f, "name"), storage = 6 + 12 * records.Length + 6, offset = 0;
        Put16(f, table + 2, records.Length);
        Put16(f, table + 4, storage);
        for (int i = 0; i < records.Length; i++)
        {
            int record = table + 6 + 12 * i;
            Put16(f, record, 3);
            Put16(f, record + 2, 1);
            Put16(f, record + 4, 0x409);
            Put16(f, record + 6, records[i].Id);
            int length = Encoding.BigEndianUnicode.GetBytes(records[i].Value, f.AsSpan(table + storage + offset));
            Put16(f, record + 8, length);
            Put16(f, record + 10, offset);
            offset += length;
        }
    });

    private static void CheckRenderingModes(string font, PdfCarrierRepairOptions options)
    {
        const string ocr = "BT 3 Tr /F 12 Tf (A) Tj /G 12 Tf (A) Tj ET";
        const string page = "<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>";
        const string resources = "/MediaBox [0 0 100 100] /Resources << /Font << /F 5 0 R /G 6 0 R >> >>";
        string[] objects = [
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count 1 /Kids [3 0 R] {resources} >>",
            page, TestPdfFile.Stream(ocr), font, font.Replace("Lato-Regular", "OcrOnly")
        ];
        byte[] carrier = TestPdfFile.Build(objects, version: "1.7");
        CheckInvisible(carrier, options);
        using var scan = PdfDocument.Open(carrier);
        if (scan.ReadPageEvidence().Single().Glyphs is not
            [{ Unicode: "A", RenderingMode: PdfTextRenderingMode.Neither }, { Unicode: "A", RenderingMode: PdfTextRenderingMode.Neither }])
            throw new InvalidDataException("The searchable OCR layer lost its text or rendering mode.");

        // The second page shares the fonts but starts in the default rendering mode.
        objects[1] = $"<< /Type /Pages /Count 2 /Kids [3 0 R 7 0 R] {resources} >>";
        using var mixed = PdfDocument.Open(TestPdfFile.Build([.. objects, "<< /Type /Page /Parent 2 0 R /Contents 8 0 R >>",
            TestPdfFile.Stream("BT /F 12 Tf (A) Tj ET")], version: "1.7"));
        if (mixed.InspectPdfA3Carrier().Findings is not [{ Kind: PdfA3FindingKind.FontNotEmbedded,
            Message: "Page 2 uses the font Lato-Regular, which is not embedded." }])
            throw new InvalidDataException("Expected only the font rendered on page 2.");
        var repaired = mixed.RepairPdfA3Carrier(options);
        if (repaired.Fonts is not [{ ObjectNumber: 5, Page: 2, Status: PdfFontEmbeddingStatus.Embedded }] ||
            repaired.AppliedRepairs.Count != 1 || repaired.Inspection.Findings.Count != 0)
            throw new InvalidDataException("A mixed document must embed only the rendered font.");

        CheckInvisible(Carrier(font, "BT /F 12 Tf 3 Tr [(A)] TJ (A) ' 0 0 (A) \" ET"), options);
        CheckInvisible(Carrier(font, "BT 3 Tr /F 12 Tf ET q BT 0 Tr ET Q BT (A) Tj ET"), options);
        CheckFormModes(font, options);
        CheckTilingPatternModes(font, options);
        foreach (int mode in new[] { 0, 1, 2, 4, 5, 6, 7 })
        {
            using var rendered = PdfDocument.Open(Carrier(font, $"BT /F 12 Tf 3 Tr (A) Tj {mode} Tr (A) Tj ET"));
            if (rendered.InspectPdfA3Carrier().Findings is not [{ Kind: PdfA3FindingKind.FontNotEmbedded }])
                throw new InvalidDataException($"Missed the later use in rendering mode {mode}.");
        }

        // B has the wrong width. Embedding changes the whole font, so validate its codes in either order.
        CheckRefusal(Carrier(font, "BT /F 12 Tf 3 Tr (B) Tj 0 Tr (A) Tj ET"), options, PdfFontEmbeddingStatus.IncompatibleMetrics);
        CheckRefusal(Carrier(font, "BT /F 12 Tf (A) Tj 3 Tr (B) Tj ET"), options, PdfFontEmbeddingStatus.IncompatibleMetrics);

        using var invalid = PdfDocument.Open(Carrier(font, "BT /F 12 Tf 3 Tr 8 Tr (A) Tj ET"));
        try
        {
            invalid.InspectPdfA3Carrier();
            throw new InvalidDataException("An invalid Tr operand retained the OCR exemption.");
        }
        catch (PdfException error) when (error.Code == PdfErrorCode.MalformedPdf) { }
    }

    private static void CheckFormModes(string font, PdfCarrierRepairOptions options)
    {
        // The form inherits the rendering mode and selects its font through a graphics state.
        // Its own change to Tr must not escape to the caller or affect a subsequent invocation.
        byte[] WithForm(string content) => TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /XObject << /X 6 0 R >> >> /Contents 4 0 R >>",
            TestPdfFile.Stream(content), font,
            TestPdfFile.Stream("/S gs BT (A) Tj 0 Tr ET").Replace("<< /Length",
                "<< /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /ExtGState << /S << /Font [5 0 R 12] >> >> >> /Length")
        ], version: "1.7");
        CheckInvisible(WithForm("BT 3 Tr ET /X Do /X Do"), options);
        using var shared = PdfDocument.Open(WithForm("q BT 3 Tr ET /X Do Q /X Do"));
        if (shared.InspectPdfA3Carrier().Findings is not [{ Kind: PdfA3FindingKind.FontNotEmbedded }] ||
            shared.RepairPdfA3Carrier(options).Fonts is not [{ ObjectNumber: 5, Status: PdfFontEmbeddingStatus.Embedded }])
            throw new InvalidDataException("Missed the visible invocation of a shared form.");
    }

    private static void CheckTilingPatternModes(string font, PdfCarrierRepairOptions options)
    {
        // The page and the pattern share F. The pattern starts in fill mode, and
        // the page must still be in OCR mode when it shows G after the fill.
        byte[] WithPattern(string text) => TestPdfFile.Build([
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font << /F 5 0 R /G 7 0 R >> /Pattern << /P 6 0 R >> >> /Contents 4 0 R >>",
            TestPdfFile.Stream("BT 3 Tr /F 12 Tf (A) Tj ET /Pattern cs /P scn 0 0 100 100 re f 0 g BT /G 12 Tf (A) Tj ET"), font,
            TestPdfFile.Stream($"BT /F 12 Tf {text} ET").Replace("<< /Length",
                "<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 20 20] /XStep 20 /YStep 20 /Resources << /Font << /F 5 0 R >> >> /Length"),
            font.Replace("Lato-Regular", "OcrOnly")
        ], version: "1.7");
        using var visible = PdfDocument.Open(WithPattern("(A) Tj"));
        if (visible.InspectPdfA3Carrier().Findings is not [{ Kind: PdfA3FindingKind.FontNotEmbedded }] ||
            visible.RepairPdfA3Carrier(options).Fonts is not [{ ObjectNumber: 5, Page: 1, Status: PdfFontEmbeddingStatus.Embedded }])
            throw new InvalidDataException("A tiling pattern must use its own text rendering mode.");
        CheckInvisible(WithPattern("3 Tr (A) Tj 0 Tr"), options);
    }

    private static void CheckInvisible(byte[] carrier, PdfCarrierRepairOptions options)
    {
        using var pdf = PdfDocument.Open(carrier);
        if (pdf.InspectPdfA3Carrier().Findings.Count != 0)
            throw new InvalidDataException("An invisible-only font failed inspection.");
        var result = pdf.RepairPdfA3Carrier(options with { FontResolver = _ => throw new InvalidDataException("Resolved an OCR font.") });
        if (result.Fonts.Count != 0 || result.AppliedRepairs.Count != 0 || result.Inspection.Findings.Count != 0 ||
            !result.Pdf.Span.SequenceEqual(carrier))
            throw new InvalidDataException("An invisible-only font triggered a repair.");
    }

    private static void CheckRefusal(byte[] original, PdfCarrierRepairOptions options, PdfFontEmbeddingStatus status)
    {
        using var pdf = PdfDocument.Open(original);
        var result = pdf.RepairPdfA3Carrier(options);
        if (result.Fonts.Count != 1 || result.Fonts[0].Status != status || result.AppliedRepairs.Count != 0 ||
            !result.Pdf.Span.SequenceEqual(original) || !result.Inspection.Findings.Any(f => f.Kind == PdfA3FindingKind.FontNotEmbedded))
            throw new InvalidDataException($"Expected an unmodified carrier and the typed font result {status}.");
    }

    internal static byte[] Carrier(string font, string content, params string[] extra) => TestPdfFile.Build([
        "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Font << /F 5 0 R >> >> /Contents 4 0 R >>",
        TestPdfFile.Stream(content), font, .. extra
    ], version: "1.7");
}
