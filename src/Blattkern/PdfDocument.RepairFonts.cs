using System.Globalization;

namespace Blattkern;

public sealed partial class PdfDocument
{
    private sealed partial class CarrierRepairPlan
    {
        internal readonly List<PdfFontEmbeddingResult> Fonts = [];
        private long nextNumber = document.index.Size;
        private int suppliedFontBytes;
        private int remainingFontMappings = 1_000_000;
        private readonly Dictionary<string, (TrueTypeFont? Font, PdfFontEmbeddingStatus Status)> supplied = new(StringComparer.Ordinal);
        private readonly Dictionary<TrueTypeFont, PdfRef> programs = [];

        private void EmbedFonts(Dictionary<PdfRef, HashSet<byte>> usage)
        {
            foreach (var (reference, codes) in usage.OrderBy(pair => pair.Key.Number))
            {
                syntax.Cancellation.ThrowIfCancellationRequested();
                var font = reader.Dictionary(reference)!;
                string? name = reader.Name(font, "BaseFont");
                var status = EmbedFont(reference, font, name, codes);
                Fonts.Add(new(name ?? "(unnamed)", reference.Number, reference.Generation, locations[reference].Page, status));
            }
        }

        private PdfFontEmbeddingStatus EmbedFont(PdfRef reference, PdfDictionary font, string? name, HashSet<byte> codes)
        {
            if (reader.Name(font, "Subtype") != "TrueType") return PdfFontEmbeddingStatus.UnsupportedFont;
            var descriptor = reader.Get<PdfDictionary>(font, "FontDescriptor");
            if (reader.Get<PdfInteger>(descriptor, "Flags") is { } flags && (flags.Value & 4) != 0)
                return PdfFontEmbeddingStatus.UnsupportedFont;
            var encoding = reader.Resolve(font.Entries.GetValueOrDefault("Encoding"));
            var baseEncoding = (encoding as PdfName)?.Value ?? reader.Name(encoding as PdfDictionary, "BaseEncoding");
            if (baseEncoding is not ("WinAnsiEncoding" or "MacRomanEncoding") ||
                encoding is PdfDictionary encodingDictionary && encodingDictionary.Entries.ContainsKey("Differences"))
                return PdfFontEmbeddingStatus.UnsupportedEncoding;
            if (string.IsNullOrEmpty(name)) return PdfFontEmbeddingStatus.NameMismatch;
            var (program, status) = ResolveProgram(name);
            if (program is null) return status;
            string postScriptName = program.UnescapedPostScriptName;
            if (name != postScriptName && reader.Name(descriptor, "FontName") is { } descriptorName &&
                descriptorName != name && descriptorName != postScriptName)
                return PdfFontEmbeddingStatus.NameMismatch;
            status = CheckCharacters(font, baseEncoding, program, codes);
            if (status != PdfFontEmbeddingStatus.Embedded) return status;

            if (!programs.TryGetValue(program, out var file))
            {
                var stream = new PdfDictionary(new Dictionary<string, PdfValue> { ["Length1"] = new PdfInteger(program.Program.Length) });
                file = AddFontObject(stream, program.Program);
                programs.Add(program, file);
            }
            var updated = MakeDescriptor(descriptor, program.Descriptor, postScriptName, file);
            var fields = Objects.TryGetValue(reference, out var previous) ? ((PdfDictionary)previous.Value).Entries : font.Entries;
            var embedded = new Dictionary<string, PdfValue>(fields) { ["FontDescriptor"] = AddFontObject(updated) };
            if (name != postScriptName) embedded["BaseFont"] = new PdfName(postScriptName);
            Objects[reference] = new(reference, new PdfDictionary(embedded));
            Record(reference, PdfCarrierRepairs.EmbedTrueTypeFonts);
            return PdfFontEmbeddingStatus.Embedded;
        }

        private (TrueTypeFont? Font, PdfFontEmbeddingStatus Status) ResolveProgram(string name)
        {
            if (supplied.TryGetValue(name, out var cached)) return cached;
            if (options.FontResolver?.Invoke(name) is not { } bytes)
                return supplied[name] = (null, PdfFontEmbeddingStatus.Unavailable);
            if (bytes.Length > PdfDocumentBuilder.MaxFontBytes || bytes.Length > PdfDocumentBuilder.MaxTotalFontBytes - suppliedFontBytes)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Supplied TrueType programs exceed the font byte limit.");
            suppliedFontBytes += bytes.Length;
            try
            {
                var program = TrueTypeFont.ParseForEmbedding(bytes.Span, simpleFont: true);
                if (program is null) return supplied[name] = (null, PdfFontEmbeddingStatus.EmbeddingForbidden);
                if (program.UnescapedPostScriptName != name && !program.MatchesFamilyAlias(name))
                    return supplied[name] = (null, PdfFontEmbeddingStatus.NameMismatch);
                return supplied[name] = (program, PdfFontEmbeddingStatus.Embedded);
            }
            catch (ArgumentException) { return supplied[name] = (null, PdfFontEmbeddingStatus.UnsupportedFont); }
            catch (PdfException error) when (error.Code == PdfErrorCode.UnsupportedFeature)
            {
                return supplied[name] = (null, PdfFontEmbeddingStatus.UnsupportedFont);
            }
        }

        private PdfFontEmbeddingStatus CheckCharacters(PdfDictionary font, string encoding, TrueTypeFont program, HashSet<byte> codes)
        {
            try
            {
                if (reader.Get<PdfInteger>(font, "FirstChar") is not { Value: >= 0 and <= 255 } first ||
                    reader.Get<PdfInteger>(font, "LastChar") is not { Value: >= 0 and <= 255 } last ||
                    reader.Get<PdfArray>(font, "Widths") is not { } widths || widths.Items.Count != last.Value - first.Value + 1 ||
                    codes.Any(code => code < first.Value || code > last.Value))
                    return PdfFontEmbeddingStatus.IncompatibleMetrics;
                foreach (var width in widths.Items)
                    if (reader.Resolve(width) is not (PdfInteger or PdfReal)) return PdfFontEmbeddingStatus.IncompatibleMetrics;
            }
            catch (PdfException error) when (error.Code == PdfErrorCode.MalformedPdf)
            {
                return PdfFontEmbeddingStatus.IncompatibleMetrics;
            }

            var glyphs = new PdfGlyphFont(reader, syntax, font, ref remainingFontMappings);
            Span<byte> codeBuffer = stackalloc byte[1];
            foreach (byte code in codes.Order())
            {
                if (code < 32 || code == 127) return PdfFontEmbeddingStatus.IncompatibleMapping;
                char? text = encoding == "WinAnsiEncoding" ? PdfGlyphFont.WinAnsiCharacter(code) : PdfGlyphFont.MacRomanCharacter(code);
                if (text is not char character) return PdfFontEmbeddingStatus.IncompatibleMapping;
                // Annex D.2 uses the space and hyphen glyphs at the duplicate nonbreaking-space and soft-hyphen positions.
                char glyphCharacter = character switch { '\u00a0' => ' ', '\u00ad' => '-', _ => character };
                ushort glyph = program.GlyphId(glyphCharacter);
                codeBuffer[0] = code;
                var encoded = codeBuffer;
                var original = glyphs.Read(ref encoded);
                if (glyph == 0 || !original.HasUnicodeMapping || original.Text.Length != 1 ||
                    (original.Text[0] != character && original.Text[0] != glyphCharacter))
                    return PdfFontEmbeddingStatus.IncompatibleMapping;
                double width = 1000.0 * program.AdvanceWidth(glyph) / program.UnitsPerEm;
                if (Math.Abs(original.Width - width) > 0.5) return PdfFontEmbeddingStatus.IncompatibleMetrics;
            }
            return PdfFontEmbeddingStatus.Embedded;
        }

        private PdfRef AddFontObject(PdfDictionary dictionary, ReadOnlyMemory<byte>? data = null)
        {
            if (nextNumber > int.MaxValue) throw new PdfException(PdfErrorCode.LimitExceeded, "No supported object number is available for the font.");
            var reference = new PdfRef((int)nextNumber++, 0);
            Objects.Add(reference, new(reference, dictionary, data));
            return reference;
        }

        private static PdfDictionary MakeDescriptor(PdfDictionary? original, TrueTypeFontDescriptor metrics, string name, PdfRef file)
        {
            var fields = original is null ? new Dictionary<string, PdfValue>() : new(original.Entries);
            fields.Remove("FontFile");
            fields.Remove("FontFile3");
            fields["Type"] = new PdfName("FontDescriptor");
            fields["FontName"] = new PdfName(name);
            fields["Flags"] = new PdfInteger((metrics.Flags & ~4) | 32);
            fields["FontBBox"] = new PdfArray([Number(metrics.XMin), Number(metrics.YMin), Number(metrics.XMax), Number(metrics.YMax)]);
            fields["ItalicAngle"] = Number(metrics.ItalicAngle);
            fields["Ascent"] = Number(metrics.Ascent);
            fields["Descent"] = Number(metrics.Descent);
            fields["CapHeight"] = Number(metrics.CapHeight);
            fields["StemV"] = Number(metrics.StemV);
            fields["FontFile2"] = file;
            return new(fields);

            static PdfValue Number(decimal value) => decimal.IsInteger(value) ? new PdfInteger((long)value) :
                new PdfReal((double)value) { Lexeme = value.ToString("0.######", CultureInfo.InvariantCulture) };
        }
    }
}
