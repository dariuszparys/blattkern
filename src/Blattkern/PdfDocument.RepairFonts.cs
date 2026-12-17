using System.Globalization;

namespace Blattkern;

public sealed partial class PdfDocument
{
    private sealed partial class CarrierRepairPlan
    {
        private const int ForceBold = 1 << 18;
        internal readonly List<PdfFontEmbeddingResult> Fonts = [];
        private long nextNumber = document.index.Size;
        // A program may be requested by PostScript name, spaced family or compact family.
        // Bound comparisons even when many unrelated names resolve to the same bytes.
        private int remainingResolverBytes = 3 * PdfDocumentBuilder.MaxTotalFontBytes;
        private int remainingProgramBytes = PdfDocumentBuilder.MaxTotalFontBytes;
        private int remainingFontMappings = 1_000_000;
        private readonly Dictionary<string, (TrueTypeFont? Font, PdfFontEmbeddingStatus Status)> supplied = new(StringComparer.Ordinal);
        private readonly Dictionary<ReadOnlyMemory<byte>, TrueTypeFont> parsedPrograms = new(FontBytesComparer);
        private readonly Dictionary<TrueTypeFont, PdfRef> fontStreams = [];

        private static readonly IEqualityComparer<ReadOnlyMemory<byte>> FontBytesComparer =
            EqualityComparer<ReadOnlyMemory<byte>>.Create((x, y) => x.Span.SequenceEqual(y.Span), bytes =>
            {
                var hash = new HashCode();
                hash.AddBytes(bytes.Span);
                return hash.ToHashCode();
            });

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
            var flags = reader.Resolve(descriptor?.Entries.GetValueOrDefault("Flags"));
            long bits = (flags as PdfInteger)?.Value ?? 0;
            if ((bits & 4) != 0) return PdfFontEmbeddingStatus.UnsupportedFont;
            var encoding = reader.Resolve(font.Entries.GetValueOrDefault("Encoding"));
            var baseEncoding = (encoding as PdfName)?.Value ?? reader.Name(encoding as PdfDictionary, "BaseEncoding");
            if (baseEncoding is not ("WinAnsiEncoding" or "MacRomanEncoding") ||
                encoding is PdfDictionary encodingDictionary && encodingDictionary.Entries.ContainsKey("Differences"))
                return PdfFontEmbeddingStatus.UnsupportedEncoding;
            if (string.IsNullOrEmpty(name)) return PdfFontEmbeddingStatus.NameMismatch;
            var (program, status) = ResolveProgram(name);
            if (program is null) return status;
            string postScriptName = program.UnescapedPostScriptName;
            bool alias = name != postScriptName;
            var descriptorName = reader.Resolve(descriptor?.Entries.GetValueOrDefault("FontName"));
            if (descriptorName is not (null or PdfNull) &&
                (descriptorName is not PdfName declared || (declared.Value != name && declared.Value != postScriptName)))
                return PdfFontEmbeddingStatus.NameMismatch;
            if (alias && (flags is not (null or PdfNull or PdfInteger) || !MatchesAliasStyle(descriptor, bits, program.WeightClass)))
                return PdfFontEmbeddingStatus.NameMismatch;
            status = CheckCharacters(font, baseEncoding, program, codes);
            if (status != PdfFontEmbeddingStatus.Embedded) return status;

            if (!fontStreams.TryGetValue(program, out var file))
            {
                var stream = new PdfDictionary(new Dictionary<string, PdfValue> { ["Length1"] = new PdfInteger(program.Program.Length) });
                file = AddFontObject(stream, program.Program);
                fontStreams.Add(program, file);
            }
            var updated = MakeDescriptor(descriptor, program.Descriptor, postScriptName, file, alias, bits);
            var fields = Objects.TryGetValue(reference, out var previous) ? ((PdfDictionary)previous.Value).Entries : font.Entries;
            var embedded = new Dictionary<string, PdfValue>(fields) { ["FontDescriptor"] = AddFontObject(updated) };
            if (alias) embedded["BaseFont"] = new PdfName(postScriptName);
            Objects[reference] = new(reference, new PdfDictionary(embedded));
            Record(reference, PdfCarrierRepairs.EmbedTrueTypeFonts);
            return PdfFontEmbeddingStatus.Embedded;
        }

        private bool MatchesAliasStyle(PdfDictionary? descriptor, long flags, int weight)
        {
            // Both supported aliases are upright. ForceBold requests thicker strokes at small sizes.
            if ((flags & 64) != 0 || ((flags & ForceBold) != 0 && weight != 700)) return false;
            return MatchesNumber("ItalicAngle", 0) && MatchesNumber("FontWeight", weight);

            bool MatchesNumber(string key, int expected) => reader.Resolve(descriptor?.Entries.GetValueOrDefault(key)) switch
            {
                null or PdfNull => true,
                PdfInteger integer => integer.Value == expected,
                PdfReal real => real.Value == expected,
                _ => false
            };
        }

        private (TrueTypeFont? Font, PdfFontEmbeddingStatus Status) ResolveProgram(string name)
        {
            if (supplied.TryGetValue(name, out var cached)) return cached;
            if (options.FontResolver?.Invoke(name) is not { } bytes)
                return supplied[name] = (null, PdfFontEmbeddingStatus.Unavailable);
            if (bytes.Length > PdfDocumentBuilder.MaxFontBytes || bytes.Length > remainingResolverBytes)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Supplied TrueType programs exceed the font byte limit.");
            remainingResolverBytes -= bytes.Length;
            try
            {
                if (!parsedPrograms.TryGetValue(bytes, out var program))
                {
                    if (bytes.Length > remainingProgramBytes)
                        throw new PdfException(PdfErrorCode.LimitExceeded, "TrueType programs exceed the parsing byte limit.");
                    remainingProgramBytes -= bytes.Length;
                    program = TrueTypeFont.ParseForEmbedding(bytes.Span, simpleFont: true);
                    if (program is null) return supplied[name] = (null, PdfFontEmbeddingStatus.EmbeddingForbidden);
                    // The resolver may reuse its buffer. Only retain the parser's private snapshot.
                    parsedPrograms.Add(program.Program, program);
                }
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

        private static PdfDictionary MakeDescriptor(PdfDictionary? original, TrueTypeFontDescriptor metrics, string name,
            PdfRef file, bool alias, long originalFlags)
        {
            var fields = original is null ? new Dictionary<string, PdfValue>() : new(original.Entries);
            int flags = (metrics.Flags & ~4) | 32;
            fields.Remove("FontFile");
            fields.Remove("FontFile3");
            if (alias)
            {
                if ((originalFlags & ForceBold) != 0) flags |= ForceBold;
                // Every used code has a verified explicit width. Drop optional estimates from the old descriptor.
                fields.Remove("FontFamily");
                fields.Remove("FontStretch");
                fields.Remove("XHeight");
                fields.Remove("AvgWidth");
                fields.Remove("MaxWidth");
                fields.Remove("MissingWidth");
            }
            fields["Type"] = new PdfName("FontDescriptor");
            fields["FontName"] = new PdfName(name);
            fields["Flags"] = new PdfInteger(flags);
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
