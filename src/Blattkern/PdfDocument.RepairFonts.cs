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
        private readonly Dictionary<string, (TrueTypeFont? Font, PdfFontEmbeddingStatus Status)> supplied =
            exceeded?.supplied ?? new(StringComparer.Ordinal);
        private readonly Dictionary<ReadOnlyMemory<byte>, TrueTypeFont> parsedPrograms = new(FontBytesComparer);
        private readonly Dictionary<TrueTypeFont, PdfRef> fontStreams = [];
        // Set when the caller permits width correction. Each entry holds the TJ number per corrected code.
        private PdfWidthCorrection? textUses;
        private readonly Dictionary<PdfRef, string?[]> glyphOffsets = [];
        private sealed record WidthFix(PdfArray Widths, string?[] Offsets);
        internal bool CorrectsWidths => glyphOffsets.Count != 0;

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

        // Every stream that shows a corrected code is replaced as a whole, so no use keeps the old advance.
        internal void RepositionText()
        {
            var pages = new Dictionary<PdfRef, SortedSet<int>>();
            foreach (var revision in textUses!.Revise(glyphOffsets, syntax.Cancellation))
            {
                var reference = revision.Reference;
                var original = Objects.TryGetValue(reference, out var previous) ? previous.Value : reader.Indirect(reference).Value;
                var fields = new Dictionary<string, PdfValue>(((PdfDictionary)original).Entries);
                fields.Remove("Filter");
                fields.Remove("DecodeParms");
                fields.Remove("DL");
                byte[] content = revision.Content, encoded = new byte[content.Length];
                int length = PdfFlate.Encode(content, encoded);
                const string filter = " /Filter /FlateDecode";
                ReadOnlyMemory<byte> data = content;
                if (length > 0 && length + filter.Length < content.Length)
                {
                    fields["Filter"] = new PdfName("FlateDecode");
                    data = encoded.AsMemory(0, length);
                }
                if (data.Length > remainingCopyBytes) throw new PdfException(PdfErrorCode.LimitExceeded, "Repaired streams exceed the output limit.");
                remainingCopyBytes -= data.Length;
                Objects[reference] = new(reference, new PdfDictionary(fields), data);
                Applied.Add(new(PdfCarrierRepairs.CorrectTrueTypeWidths, reference.Number, reference.Generation, revision.Pages.Min()));
                foreach (var font in revision.Fonts)
                {
                    if (!pages.TryGetValue(font, out var used)) pages.Add(font, used = []);
                    used.UnionWith(revision.Pages);
                }
            }
            for (int i = 0; i < Fonts.Count; i++)
                if (pages.TryGetValue(new PdfRef(Fonts[i].ObjectNumber, Fonts[i].Generation), out var corrected))
                    Fonts[i] = Fonts[i] with { WidthCorrectedPages = corrected.ToArray() };
        }

        private PdfFontEmbeddingStatus EmbedFont(PdfRef reference, PdfDictionary font, string? name, HashSet<byte> codes)
        {
            if (reader.Name(font, "Subtype") != "TrueType") return PdfFontEmbeddingStatus.UnsupportedFont;
            var descriptor = reader.Get<PdfDictionary>(font, "FontDescriptor");
            var flags = reader.Resolve(descriptor?.Entries.GetValueOrDefault("Flags"));
            long bits = (flags as PdfInteger)?.Value ?? 0;
            if ((bits & 4) != 0) return PdfFontEmbeddingStatus.UnsupportedFont;
            if (PdfSimpleEncoding.ForEmbedding(reader, font) is not { } encoding)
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
            status = CheckCharacters(font, encoding, program, codes, out var fix);
            if (status != PdfFontEmbeddingStatus.Embedded) return status;
            if (fix is not null && textUses!.IsRefused(reference)) return PdfFontEmbeddingStatus.UnsupportedWidthCorrection;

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
            if (fix is not null) embedded["Widths"] = fix.Widths;
            Objects[reference] = new(reference, new PdfDictionary(embedded));
            Record(reference, PdfCarrierRepairs.EmbedTrueTypeFonts);
            if (fix is not null)
            {
                glyphOffsets.Add(reference, fix.Offsets);
                Record(reference, PdfCarrierRepairs.CorrectTrueTypeWidths);
            }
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

        private PdfFontEmbeddingStatus CheckCharacters(PdfDictionary font, PdfSimpleEncoding encoding, TrueTypeFont program,
            HashSet<byte> codes, out WidthFix? fix)
        {
            fix = null;
            int firstCode;
            PdfArray declared;
            try
            {
                if (reader.Get<PdfInteger>(font, "FirstChar") is not { Value: >= 0 and <= 255 } first ||
                    reader.Get<PdfInteger>(font, "LastChar") is not { Value: >= 0 and <= 255 } last ||
                    reader.Get<PdfArray>(font, "Widths") is not { } widths || widths.Items.Count != last.Value - first.Value + 1 ||
                    codes.Any(code => code < first.Value || code > last.Value))
                    return PdfFontEmbeddingStatus.IncompatibleMetrics;
                foreach (var width in widths.Items)
                    if (reader.Resolve(width) is not (PdfInteger or PdfReal)) return PdfFontEmbeddingStatus.IncompatibleMetrics;
                firstCode = (int)first.Value;
                declared = widths;
            }
            catch (PdfException error) when (error.Code == PdfErrorCode.MalformedPdf)
            {
                return PdfFontEmbeddingStatus.IncompatibleMetrics;
            }

            PdfGlyphFont glyphs;
            try
            {
                glyphs = new PdfGlyphFont(reader, syntax, font, ref remainingFontMappings, verifiedEncoding: encoding);
            }
            catch (PdfException error) when (encoding.HasDifferences &&
                error.Code is PdfErrorCode.MalformedPdf or PdfErrorCode.UnsupportedFeature)
            {
                return PdfFontEmbeddingStatus.IncompatibleMapping;
            }
            Span<byte> codeBuffer = stackalloc byte[1];
            PdfValue[]? corrected = null;
            string?[]? offsets = null;
            foreach (byte code in codes.Order())
            {
                if (encoding.Mapping(code) is not { } mapping) return PdfFontEmbeddingStatus.IncompatibleMapping;
                ushort glyph = program.GlyphId(mapping.Glyph);
                codeBuffer[0] = code;
                var encoded = codeBuffer;
                var original = glyphs.Read(ref encoded);
                if (glyph == 0 || !original.HasUnicodeMapping || original.Text.Length != 1 ||
                    (original.Text[0] != mapping.Text && original.Text[0] != mapping.Glyph))
                    return PdfFontEmbeddingStatus.IncompatibleMapping;
                double width = 1000.0 * program.AdvanceWidth(glyph) / program.UnitsPerEm;
                if (Math.Abs(original.Width - width) <= 0.5) continue;
                // Without permission a single width refuses the font. With it, later codes are still verified.
                if (textUses is null || !TryExact(reader.Resolve(declared.Items[code - firstCode]), out decimal previous))
                    return PdfFontEmbeddingStatus.IncompatibleMetrics;
                // Round like the page writer. The adjustment then restores the declared advance exactly.
                decimal advance = decimal.Round(1000m * program.AdvanceWidth(glyph) / program.UnitsPerEm, 6, MidpointRounding.ToEven);
                (corrected ??= [.. declared.Items])[code - firstCode] = Number(advance);
                (offsets ??= new string?[256])[code] =
                    (advance - previous).ToString("0.############################", CultureInfo.InvariantCulture);
            }
            if (corrected is not null) fix = new(new PdfArray(corrected), offsets!);
            return PdfFontEmbeddingStatus.Embedded;
        }

        // Read the declared width as written. A double could not reproduce every decimal fraction.
        // Nine integer digits and 18 decimals keep the difference to an advance exact.
        private static bool TryExact(PdfValue? width, out decimal value)
        {
            if (width is PdfInteger integer) value = integer.Value;
            else if (!decimal.TryParse((width as PdfReal)?.Lexeme, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out value)) return false;
            return Math.Abs(value) < 1_000_000_000m && value.Scale <= 18;
        }

        private static PdfValue Number(decimal value) => decimal.IsInteger(value) ? new PdfInteger((long)value) :
            new PdfReal((double)value) { Lexeme = value.ToString("0.######", CultureInfo.InvariantCulture) };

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
        }
    }
}
