namespace Blattkern;

internal sealed class PdfIndex
{
    private const int MaxEntries = 250_000;
    private const int MaxRevisions = 64;
    internal const long MaxPdfBytes = 512L * 1024 * 1024;
    private readonly Dictionary<int, Entry> entries = [];
    private EntryLookup? current;
    // Keep at most one delta per parsed section. A single-revision document uses entries directly.
    private readonly List<Section> history = [];
    private readonly int remainingEntries;
    private readonly PdfSyntax.RemainingBudget appendBudget;
    internal PdfDecryptor? Security { get; }
    internal PdfRef Root { get; }
    internal long Size { get; }
    internal long LatestOffset { get; }
    internal int HeaderVersion { get; }
    internal long SecondLineOffset { get; }
    internal bool UsesXrefStream { get; }
    internal bool IsLinearized { get; }
    internal PdfDictionary Trailer { get; }
    private readonly int revisionsRead;

    private enum EntryKind { Free, Direct, Compressed, Unavailable }
    // For compressed entries First is the container object number, Second is the slot.
    private delegate bool EntryLookup(int number, out Entry entry);
    private readonly record struct Entry(EntryKind Kind, long First, int Second);
    // The main section of a linearized file completes its first-page section. Together they form one revision.
    private sealed record Section(PdfDictionary Trailer, Dictionary<int, Entry> Entries, PdfRef? Stream = null,
        bool CompletedByNewer = false, long Offset = 0);
    private readonly record struct ObjectRange(int First, int Count);

    internal PdfIndex(PdfSyntax syntax, CancellationToken cancellationToken, string? password = null)
    {
        (HeaderVersion, SecondLineOffset) = ValidateHeader(syntax);
        var (latestOffset, footerOffset) = ReadFooter(syntax, syntax.Length);
        LatestOffset = latestOffset;
        var effectiveTrailer = new Dictionary<string, PdfValue>(StringComparer.Ordinal);
        var visited = new HashSet<long>();
        var unindexedStreams = new List<(PdfRef Object, long Offset)>();
        PdfRef? root = null;
        PdfValue? encryption = null;
        bool unencryptedRevision = false;
        long newestSize = 0;
        long newerSize = long.MaxValue;
        long? next = latestOffset;
        bool linearizedMain = false;
        int revisions = 0;
        int entryBudget = MaxEntries;
        long finalFooterWork = 0;
        while (next is long offset)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(offset)) throw Malformed("Cycle in cross-reference sections.");
            if (!linearizedMain && ++revisions > MaxRevisions)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Too many PDF revisions.");

            syntax.Position = offset;
            bool table = syntax.ReadSpan(offset, 1)[0] == 'x' && syntax.TryReadKeyword("xref");
            Section section;
            try
            {
                section = table ? ReadTable(syntax, cancellationToken, ref entryBudget) :
                    ReadXrefStream(syntax, offset, cancellationToken, ref entryBudget, allowEncryption: password is not null);
            }
            catch (PdfException exception) when (offset == latestOffset && exception.Code == PdfErrorCode.MalformedPdf)
            {
                exception.IsInvalidFinalCrossReference = true;
                throw;
            }
            long size = ReadSize(section.Trailer);
            if (offset == latestOffset)
            {
                newestSize = size;
                UsesXrefStream = !table;
            }
            foreach (var (key, value) in section.Trailer.Entries)
            {
                if (!table && key is ("Type" or "Subtype" or "Length" or "W" or "Index" or "Filter" or "DecodeParms" or
                    "F" or "FFilter" or "FDecodeParms" or "DL")) continue;
                effectiveTrailer.TryAdd(key, value);
            }
            if (size > newerSize) throw Malformed("Trailer size decreases in an incremental update.");
            newerSize = size;
            NoteEncryption(section.Trailer, secondary: linearizedMain);
            if (root == null && section.Trailer.Entries.GetValueOrDefault("Root") is { } candidate && candidate is not PdfNull)
                root = candidate as PdfRef ?? throw Malformed("Invalid catalog reference.");

            next = OptionalOffset(section.Trailer, "Prev", footerOffset);
            bool forward = next > offset;
            if (forward)
            {
                VerifyFirstPageSection(syntax, offset);
                IsLinearized = true;
            }
            // A linearized first-page trailer may be followed by the page objects and main section.
            if (table && ((offset == latestOffset && !forward) || (revisions == 1 && linearizedMain)))
            {
                long before = syntax.Remaining.SyntaxBytes;
                if (!syntax.TryReadKeyword("startxref") || syntax.Position != footerOffset + 9)
                    throw Malformed("Unexpected content between trailer and startxref.");
                // This footer check is skipped when the current section becomes an older revision.
                finalFooterWork = before - syntax.Remaining.SyntaxBytes;
            }

            var companionOffset = OptionalOffset(section.Trailer, "XRefStm", footerOffset);
            if (companionOffset is long companion)
            {
                if (!table || !visited.Add(companion)) throw Malformed("Invalid cross-reference companion pointer.");
                var supplemental = ReadXrefStream(syntax, companion, cancellationToken, ref entryBudget,
                    allowEncryption: password is not null);
                NoteEncryption(supplemental.Trailer, secondary: true);
                if (ReadSize(supplemental.Trailer) != size)
                    throw Malformed("Hybrid table and companion disagree on trailer size.");
                if (supplemental.Trailer.Entries.GetValueOrDefault("XRefStm") is not (null or PdfNull))
                    throw Malformed("A cross-reference companion cannot point to another companion.");
                foreach (var (number, entry) in supplemental.Entries)
                {
                    if (section.Entries.TryGetValue(number, out var fromTable) && fromTable != entry)
                        throw new PdfException(PdfErrorCode.UnsupportedFeature, "Conflicting hybrid cross-reference entries.");
                    section.Entries.TryAdd(number, entry);
                }
                CheckStreamIdentity(supplemental.Stream!, companion, section.Entries, unindexedStreams, syntax);
                // Only the primary trailer links to the preceding revision.
            }
            if (section.Stream is { } stream)
            {
                if (!linearizedMain && next == null && stream.Generation == 0 && stream.Number == size - 1 &&
                    section.Trailer.Entries.GetValueOrDefault("Index") is PdfArray
                        { Items: [PdfInteger { Value: 0 or 1 } first, PdfInteger count] } &&
                    first.Value + count.Value == stream.Number)
                    AddOmittedStreamEntry(section, stream, offset, syntax, ref entryBudget);
                CheckStreamIdentity(stream, offset, section.Entries, unindexedStreams, syntax);
            }
            bool singleSection = next == null && offset == latestOffset;
            if (singleSection) entries = section.Entries;
            else history.Add(section with { CompletedByNewer = linearizedMain, Offset = offset });

            foreach (var (number, entry) in section.Entries)
            {
                if (number >= size) throw Malformed("Object number exceeds its trailer size.");
                if (number == 0 && entry.Kind != EntryKind.Free) throw Malformed("Object zero must be free.");
                if (entry.Kind == EntryKind.Free && entry.First >= size) throw Malformed("Invalid free-list object number.");
                if (table && offset == latestOffset && !forward && entry.Kind == EntryKind.Direct && entry.First >= offset)
                    throw Malformed("Object offset is beyond its cross-reference table.");
                // A sole section already is the complete index. In a chain, newer entries mask older ones.
                if (!singleSection) entries.TryAdd(number, entry);
            }
            if (table && !linearizedMain && next == null && companionOffset == null)
            {
                // pdfseparate can omit unused slots between subsections. A free-list
                // pointer may name such a slot, but no reference can resolve through it.
                if (!section.Entries.ContainsKey((int)(size - 1)) ||
                    !section.Entries.TryGetValue(0, out var zero) || zero.Kind != EntryKind.Free || zero.Second != 65535)
                    throw Malformed("Invalid original cross-reference table or trailer size.");
            }
            linearizedMain = forward;
        }
        if (entries.Count == 0 || (long)entries.Keys.Max() + 1 != newestSize)
            throw Malformed("Final trailer size does not match the cross-reference index.");
        foreach (var (reference, offset) in unindexedStreams)
            if (!entries.TryGetValue(reference.Number, out var entry) ||
                !MatchesStreamEntry(entry, reference, offset, syntax))
                throw Malformed("No matching entry for a cross-reference stream.");
        Root = root ?? throw Malformed("Missing catalog reference.");
        Trailer = new PdfDictionary(effectiveTrailer);
        Size = newestSize;
        revisionsRead = revisions;
        remainingEntries = entryBudget;
        if (encryption is not null)
        {
            // The dictionary itself is unencrypted, so it cannot be inside an encrypted object stream.
            var reference = encryption as PdfRef;
            var stored = reference is null ? null : Resolve(reference, syntax);
            if (stored is { StreamOffset: not null } or { IsCompressed: true } ||
                (stored?.Value ?? encryption) is not PdfDictionary dictionary)
                throw PdfDecryptor.UnsupportedEncryption();
            byte[]? fileId = Trailer.Entries.GetValueOrDefault("ID") switch
            {
                null or PdfNull => [],
                PdfArray { Items: [PdfString id, ..] } => id.Bytes,
                _ => null
            };
            Security = PdfDecryptor.Authenticate(dictionary, reference, fileId, password!, cancellationToken);
        }
        appendBudget = syntax.Remaining with { SyntaxBytes = syntax.Remaining.SyntaxBytes + finalFooterWork };

        // One key opens the whole file, so every revision has to name the same encryption dictionary. Without that, plain
        // objects of one revision could be decrypted into garbage. The second section of a linearized or hybrid revision
        // may omit the entry.
        void NoteEncryption(PdfDictionary trailer, bool secondary)
        {
            if (trailer.Entries.GetValueOrDefault("Encrypt") is not { } encrypt || encrypt is PdfNull)
            {
                if (secondary) return;
                if (encryption is not null) throw PdfDecryptor.UnsupportedEncryption();
                unencryptedRevision = true;
                return;
            }
            if (password is null) throw Encrypted();
            if (unencryptedRevision || (encryption is not null && !SameValue(encryption, encrypt)))
                throw PdfDecryptor.UnsupportedEncryption();
            encryption = encrypt;
        }
    }

    private static bool SameValue(PdfValue left, PdfValue right) => (left, right) switch
    {
        (PdfString a, PdfString b) => a.Bytes.AsSpan().SequenceEqual(b.Bytes),
        (PdfArray a, PdfArray b) => a.Items.Count == b.Items.Count && a.Items.Zip(b.Items).All(pair => SameValue(pair.First, pair.Second)),
        (PdfDictionary a, PdfDictionary b) => a.Entries.Count == b.Entries.Count &&
            a.Entries.All(entry => b.Entries.TryGetValue(entry.Key, out var other) && SameValue(entry.Value, other)),
        _ => left == right
    };

    // ISO 19005-3, 6.1.2. A space followed by LF and a CRLF give the same second-line offset.
    // Only the latter starts the line ending immediately after the version.
    internal bool HasPdfA3Header(PdfSyntax syntax) =>
        HeaderVersion < 20 && syntax.ReadSpan(8, 1)[0] is 10 or 13 && syntax.HasBinaryMarker(SecondLineOffset, strict: true);

    internal void CheckPdfA3ObjectSpacing(PdfSyntax syntax, Dictionary<int, PdfA3Delimiter> invalidSpacing)
    {
        // An update of an existing PDF/A-3 file has no conversion pass over live objects.
        foreach (var (number, entry) in entries)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            if (entry.Kind == EntryKind.Direct && number != Root.Number)
                Resolve(new PdfRef(number, entry.Second), syntax, invalidSpacing);
        }
    }

    internal void CheckAppendCapacity(int addedEntries)
    {
        if (revisionsRead >= MaxRevisions || addedEntries > remainingEntries)
            throw new PdfException(PdfErrorCode.LimitExceeded, "The added revision exceeds the reader's index limits.");
    }

    internal void CheckAppendedSection(byte[] tail, long offset, CancellationToken token)
    {
        using var syntax = new PdfSyntax(tail, offset, appendBudget, token);
        int available = remainingEntries;
        if (UsesXrefStream)
            ReadXrefStream(syntax, offset, token, ref available);
        else
        {
            syntax.RequireKeyword("xref");
            ReadTable(syntax, token, ref available);
            syntax.RequireKeyword("startxref");
        }
    }

    internal void VisitRevisions(PdfSyntax syntax, Action<PdfRef, Func<PdfRef, PdfIndirect>> visit)
    {
        if (history.Count == 0)
        {
            visit(Root, reference => Resolve(reference, syntax));
            return;
        }
        var snapshot = new Dictionary<int, Entry>();
        PdfRef? root = null;
        try
        {
            for (int i = history.Count - 1; i >= 0; i--)
            {
                syntax.Cancellation.ThrowIfCancellationRequested();
                var section = history[i];
                foreach (var (number, entry) in section.Entries) snapshot[number] = entry;
                if (section.Trailer.Entries.GetValueOrDefault("Root") is { } value && value is not PdfNull)
                    root = value as PdfRef ?? throw Malformed("Invalid historical catalog reference.");
                if (section.CompletedByNewer) continue;
                // An unchanged container can refer to an indirect length redefined by this revision.
                syntax.CachedContainer = null;
                visit(root ?? throw Malformed("Missing historical catalog reference."), reference => Resolve(reference, syntax, snapshot.TryGetValue));
            }
        }
        finally
        {
            syntax.CachedContainer = null;
        }
    }

    /// <summary>Resolves references as in the file that ended at <paramref name="end"/>, or returns null if no revision ended
    /// there. The function returns null for a free or absent object. A later revision can redefine an object, or point its number at an older definition.</summary>
    internal Func<PdfRef, PdfIndirect?>? OpenRevision(long end, PdfSyntax syntax)
    {
        long offset;
        try { offset = ReadFooter(syntax, end).XrefOffset; }
        catch (PdfException error) when (syntax.IsLocal(error)) { return null; }
        // The first section inside the range has to be the one that the revision itself starts with.
        int newest = history.FindIndex(section => section.Offset < end);
        if (history.Count == 0 ? LatestOffset != offset : newest < 0 || history[newest].Offset != offset) return null;
        EntryLookup lookup = Find;
        // An unchanged container can refer to an indirect length that another revision redefines. The caller clears the
        // container again before it goes back to the current revision.
        syntax.CachedContainer = null;
        return reference => lookup(reference.Number, out var entry) && (entry.Kind == EntryKind.Unavailable || Defines(entry, reference))
            ? Resolve(reference, syntax, lookup) : null;

        // Search the sections instead of copying a large index for every signature.
        bool Find(int number, out Entry entry)
        {
            bool found = entries.TryGetValue(number, out entry);
            if (history.Count > 0)
            {
                found = false;
                for (int i = newest; !found && i < history.Count; i++) found = history[i].Entries.TryGetValue(number, out entry);
            }
            // The revision cannot contain an object that starts after its end.
            if (found && entry.Kind == EntryKind.Direct && entry.First >= end) entry = new Entry(EntryKind.Unavailable, 0, 0);
            return found;
        }
    }

    private static (int Version, long SecondLineOffset) ValidateHeader(PdfSyntax syntax)
    {
        if (syntax.Length > MaxPdfBytes)
            throw new PdfException(PdfErrorCode.LimitExceeded, "PDF exceeds the input size limit.");
        if (syntax.Length < 9) throw Malformed("Missing PDF header.");
        var header = syntax.ReadSpan(0, 8);
        if (!header.StartsWith("%PDF-"u8) || header[6] != '.')
            throw Malformed("Invalid PDF header.");
        long secondLine = syntax.ReadHeaderEnd();
        if (!(header[5] == '1' && header[7] is >= (byte)'0' and <= (byte)'7') &&
            !(header[5] == '2' && header[7] == '0'))
            throw new PdfException(PdfErrorCode.UnsupportedFeature, "Unsupported PDF version.");
        return ((header[5] - '0') * 10 + header[7] - '0', secondLine);
    }

    private static Section ReadTable(PdfSyntax syntax, CancellationToken cancellationToken, ref int remainingEntries)
    {
        var local = new Dictionary<int, Entry>();
        int subsections = 0;
        while (!syntax.TryReadKeyword("trailer"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            long first = syntax.ReadInteger();
            long count = syntax.ReadInteger();
            if (first < 0 || count < 0 || first > int.MaxValue || count - 1 > int.MaxValue - first)
                throw Malformed("Invalid cross-reference subsection range.");
            ChargeEntries(count, ref remainingEntries);
            if (++subsections > MaxEntries)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Too many cross-reference subsections.");
            long rowOffset = AfterSubsectionHeader(syntax);
            int rowBytes = checked((int)count * 20);
            var rows = syntax.ReadSpan(rowOffset, rowBytes);
            for (int i = 0; i < (int)count; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                var row = rows.Slice(i * 20, 20);
                if (row[10] != ' ' || row[16] != ' ' || row[17] is not ((byte)'n' or (byte)'f') ||
                    !((row[18] == 13 && row[19] == 10) || (row[18] == ' ' && row[19] is 10 or 13)))
                    throw Malformed("Invalid cross-reference record.");
                long field = ReadDigits(row[..10]);
                int generation = (int)ReadDigits(row[11..16]);
                bool inUse = row[17] == 'n';
                // PyMuPDF's reserved free row. Never widen the generation range of a reference.
                if (first == 0 && i == 0 && !inUse && field == 0 && generation == 65536)
                    generation = ushort.MaxValue;
                if (generation > ushort.MaxValue || (inUse && (field < 9 || field >= syntax.Length)))
                    throw Malformed("Invalid cross-reference offset or generation.");
                var entry = new Entry(inUse ? EntryKind.Direct : EntryKind.Free, field, generation);
                if (!local.TryAdd((int)first + i, entry)) throw Malformed("Duplicate cross-reference entry.");
            }
            syntax.Position = rowOffset + rowBytes;
        }
        if (subsections == 0) throw Malformed("Cross-reference table has no subsection header.");
        if (syntax.ReadValue() is not PdfDictionary trailer) throw Malformed("Invalid trailer dictionary.");
        return new Section(trailer, local);
    }

    private static Section ReadXrefStream(PdfSyntax syntax, long offset, CancellationToken cancellationToken,
        ref int remainingEntries, bool allowEncryption = false)
    {
        var obj = syntax.ReadIndirect(offset);
        if (obj.StreamOffset == null || obj.Value is not PdfDictionary dict ||
            dict.Entries.GetValueOrDefault("Type") is not PdfName { Value: "XRef" })
            throw Malformed("Cross-reference offset does not identify an xref table or stream.");
        if (!allowEncryption && dict.Entries.GetValueOrDefault("Encrypt") is not (null or PdfNull)) throw Encrypted();
        long size = ReadSize(dict);
        if (dict.Entries.GetValueOrDefault("W") is not PdfArray { Items.Count: 3 } fields)
            throw Malformed("Cross-reference stream needs three field widths.");
        Span<int> widths = stackalloc int[3];
        for (int i = 0; i < widths.Length; i++)
        {
            if (fields.Items[i] is not PdfInteger { Value: >= 0 } width)
                throw Malformed("Invalid cross-reference field width.");
            if (width.Value > sizeof(ulong))
                throw new PdfException(PdfErrorCode.UnsupportedFeature, "Cross-reference fields wider than 64 bits are unsupported.");
            widths[i] = (int)width.Value;
        }
        int widthSum = widths[0] + widths[1] + widths[2];
        if (widthSum == 0) throw Malformed("Cross-reference stream has an empty record format.");

        var ranges = new List<ObjectRange>();
        if (dict.Entries.GetValueOrDefault("Index") is null or PdfNull)
        {
            ChargeEntries(size, ref remainingEntries);
            ranges.Add(new ObjectRange(0, (int)size));
        }
        else
        {
            if (dict.Entries["Index"] is not PdfArray index || index.Items.Count == 0 || index.Items.Count % 2 != 0)
                throw Malformed("Invalid cross-reference Index array.");
            long previousEnd = 0;
            for (int i = 0; i < index.Items.Count; i += 2)
            {
                if (index.Items[i] is not PdfInteger first || index.Items[i + 1] is not PdfInteger count ||
                    first.Value < previousEnd || first.Value > int.MaxValue || count.Value < 0 || count.Value > size - first.Value)
                    throw Malformed("Invalid or overlapping cross-reference Index ranges.");
                ChargeEntries(count.Value, ref remainingEntries);
                ranges.Add(new ObjectRange((int)first.Value, (int)count.Value));
                previousEnd = first.Value + count.Value;
            }
        }

        int recordCount = ranges.Sum(range => range.Count);
        byte[] bytes = PdfStreams.ReadXref(obj, syntax, widthSum, recordCount);
        if (bytes.Length != widthSum * recordCount)
            throw Malformed("Cross-reference stream length does not match its records.");
        var local = new Dictionary<int, Entry>(recordCount);
        int cursor = 0;
        foreach (var range in ranges)
        {
            for (int i = 0; i < range.Count; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                ulong type = widths[0] == 0 ? 1 : ReadField(bytes.AsSpan(cursor, widths[0]));
                ulong first = ReadField(bytes.AsSpan(cursor + widths[0], widths[1]));
                ulong second = ReadField(bytes.AsSpan(cursor + widths[0] + widths[1], widths[2]));
                var entry = type switch
                {
                    0 when first < (ulong)size && second <= ushort.MaxValue => new Entry(EntryKind.Free, (long)first, (int)second),
                    1 when first >= 9 && first < (ulong)syntax.Length && second <= ushort.MaxValue =>
                        new Entry(EntryKind.Direct, (long)first, (int)second),
                    2 when first > 0 && first < (ulong)size && second <= int.MaxValue =>
                        new Entry(EntryKind.Compressed, (long)first, (int)second),
                    0 or 1 or 2 => throw Malformed("Invalid cross-reference stream record."),
                    _ => new Entry(EntryKind.Unavailable, 0, 0)
                };
                local.Add(range.First + i, entry);
                cursor += widthSum;
            }
        }
        return new Section(dict, local, obj.Reference);
    }

    private static ulong ReadField(ReadOnlySpan<byte> bytes)
    {
        ulong value = 0;
        foreach (byte digit in bytes) value = (value << 8) | digit;
        return value;
    }

    private static void ChargeEntries(long count, ref int remainingEntries)
    {
        if (count > remainingEntries)
            throw new PdfException(PdfErrorCode.LimitExceeded, "Too many cross-reference entries across revisions.");
        remainingEntries -= (int)count;
    }

    // veraPDF Test Builder writes object N at the exact section pointer, but indexes only [0 N] or,
    // without object zero, [1 N-1]. Nothing resolves through object zero, so its row can stay absent.
    // Account for the stream's own missing row in its original revision, even after an append.
    private void AddOmittedStreamEntry(Section section, PdfRef stream, long offset, PdfSyntax syntax, ref int remaining)
    {
        ChargeEntries(1, ref remaining);
        if (!PdfSyntax.IsWhitespace(syntax.ReadSpan(offset - 1, 1)[0]))
            throw Malformed("Cross-reference pointer does not start at an object number.");

        // Check the nearest competing offset once. A later revision may repeat
        // the stream's own row, but cannot claim its header for a different object.
        long last = 0;
        int visited = 0;
        foreach (var revision in history.Append(section))
        {
            foreach (var (number, entry) in revision.Entries)
            {
                if ((visited++ & 1023) == 0) syntax.Cancellation.ThrowIfCancellationRequested();
                if (number == stream.Number)
                {
                    if (!MatchesStreamEntry(entry, stream, offset, syntax))
                        throw Malformed("Conflicting entry for an unindexed cross-reference stream.");
                }
                else if (entry.Kind == EntryKind.Direct && (entry.First <= offset || ReferenceEquals(revision, section)))
                    last = Math.Max(last, entry.First);
            }
        }
        if (last >= offset || (last != 0 && syntax.SkipWhitespace(last) == offset))
            throw Malformed("Conflicting offset for an unindexed cross-reference stream.");
        section.Entries.Add(stream.Number, new Entry(EntryKind.Direct, offset, 0));
    }

    private static void CheckStreamIdentity(PdfRef stream, long offset, Dictionary<int, Entry> revision,
        List<(PdfRef Object, long Offset)> unindexedStreams, PdfSyntax syntax)
    {
        if (!revision.TryGetValue(stream.Number, out var entry))
            unindexedStreams.Add((stream, offset));
        else if (!MatchesStreamEntry(entry, stream, offset, syntax))
            throw Malformed("Cross-reference stream identity mismatch.");
    }

    // The independently parsed section pointer is exact. Only its object row can point at padding.
    private static bool MatchesStreamEntry(Entry entry, PdfRef stream, long offset, PdfSyntax syntax) =>
        entry.Kind == EntryKind.Direct && entry.Second == stream.Generation &&
        (entry.First == offset || (entry.First < offset && syntax.SkipWhitespace(entry.First) == offset));

    private static PdfException Encrypted() =>
        new(PdfErrorCode.ProtectedDocument, "The PDF is encrypted.")
        {
            ProtectionReason = PdfProtectionReason.Encrypted
        };

    private static long ReadSize(PdfDictionary trailer)
    {
        if (trailer.Entries.GetValueOrDefault("Size") is not PdfInteger { Value: > 0 } size ||
            size.Value > (long)int.MaxValue + 1) throw Malformed("Invalid cross-reference trailer size.");
        return size.Value;
    }

    private static long? OptionalOffset(PdfDictionary dict, string key, long upperBound) =>
        dict.Entries.GetValueOrDefault(key) switch
        {
            null or PdfNull => null,
            PdfInteger { Value: >= 9 } offset when offset.Value < upperBound => offset.Value,
            _ => throw Malformed($"Invalid cross-reference {key} offset.")
        };

    private static void VerifyFirstPageSection(PdfSyntax syntax, long offset)
    {
        // Annex F places the first-page section directly after the linearization dictionary.
        long saved = syntax.Position;
        syntax.Position = 0;
        string number = syntax.ReadToken();
        var first = syntax.ReadIndirect(syntax.Position - number.Length);
        if (first.Value is not PdfDictionary dict || first.StreamOffset != null ||
            dict.Entries.GetValueOrDefault("Linearized") is not (PdfInteger { Value: 1 } or PdfReal { Value: 1 }))
            throw Malformed("Forward Prev outside a linearized first-page section.");
        string marker = syntax.ReadToken();
        if (syntax.Position - marker.Length != offset)
            throw Malformed("Forward Prev outside the first-page section.");
        syntax.Position = saved;
    }

    // Free rows mask historical definitions. Compressed objects always have generation zero.
    internal IEnumerable<PdfRef> LiveReferences() =>
        entries.Where(pair => pair.Value.Kind is EntryKind.Direct or EntryKind.Compressed)
            .OrderBy(pair => pair.Key)
            .Select(pair => new PdfRef(pair.Key, pair.Value.Kind == EntryKind.Direct ? pair.Value.Second : 0));

    /// <summary>False for a free or absent object. PDF defines a reference to one as null.</summary>
    internal bool IsDefined(PdfRef reference) => entries.TryGetValue(reference.Number, out var entry) && Defines(entry, reference);

    private static bool Defines(Entry entry, PdfRef reference) => entry.Kind == EntryKind.Direct
        ? entry.Second == reference.Generation : entry.Kind == EntryKind.Compressed && reference.Generation == 0;

    internal PdfIndirect Resolve(PdfRef reference, PdfSyntax syntax, Dictionary<int, PdfA3Delimiter>? invalidSpacing = null) =>
        Resolve(reference, syntax, current ??= entries.TryGetValue, invalidSpacing);

    private PdfIndirect Resolve(PdfRef reference, PdfSyntax syntax, EntryLookup lookup, Dictionary<int, PdfA3Delimiter>? invalidSpacing = null)
    {
        using var guard = syntax.EnterReference(reference);
        if (!lookup(reference.Number, out var entry))
            throw Malformed($"Unavailable object {reference.Number} {reference.Generation}.");
        if (entry.Kind == EntryKind.Direct && entry.Second == reference.Generation)
        {
            var obj = ReadDirect(reference, entry.First, syntax, invalidSpacing);
            if (invalidSpacing is not null && obj.StreamOffset is long offset)
            {
                // Use the declared stream length, never a search for keywords in the payload.
                long length = PdfStreams.Integer((PdfDictionary)obj.Value, "Length", target => Resolve(target, syntax, lookup));
                if (syntax.VerifyStreamEnd(offset, length, checkSpacing: true) is { } delimiter)
                    invalidSpacing[reference.Number] = delimiter;
            }
            return obj;
        }
        if (entry.Kind != EntryKind.Compressed || reference.Generation != 0)
            throw Malformed($"Unavailable object {reference.Number} {reference.Generation}.");

        var containerRef = new PdfRef((int)entry.First, 0);
        if (!lookup(containerRef.Number, out var container) || container.Kind != EntryKind.Direct || container.Second != 0)
            throw Malformed("Object-stream container must be a direct generation-zero object.");
        var stream = ReadDirect(containerRef, container.First, syntax);
        return PdfObjectStreams.Read(reference, entry.Second, stream, syntax, target => Resolve(target, syntax, lookup));
    }

    private PdfIndirect ReadDirect(PdfRef reference, long offset, PdfSyntax syntax, Dictionary<int, PdfA3Delimiter>? invalidSpacing = null)
    {
        var obj = syntax.ReadIndirect(syntax.SkipWhitespace(offset), invalidSpacing);
        if (obj.Reference != reference)
            throw Malformed($"Cross-reference identity mismatch for object {reference.Number} {reference.Generation}.");
        return Security?.OpenObject(obj, syntax) ?? obj;
    }

    /// <summary>Returns the physical range of an uncompressed object without a stream, or null for any other object.</summary>
    internal (long Start, long End)? LocateDirect(PdfRef reference, PdfSyntax syntax)
    {
        if (!entries.TryGetValue(reference.Number, out var entry) || entry.Kind != EntryKind.Direct) return null;
        long start = syntax.SkipWhitespace(entry.First);
        return syntax.ReadIndirect(start) is { StreamOffset: null } obj && obj.Reference == reference ? (start, syntax.Position) : null;
    }

    private static long AfterSubsectionHeader(PdfSyntax syntax)
    {
        // The first fixed-width row starts immediately after the subsection header's EOL.
        long start = syntax.Position;
        var prefix = syntax.ReadSpan(start, (int)Math.Min(256, syntax.Length - start));
        int i = 0;
        while (i < prefix.Length && prefix[i] is 9 or 32) i++;
        if (i == prefix.Length || prefix[i] is not (10 or 13))
            throw Malformed("Invalid cross-reference subsection header.");
        if (prefix[i++] == 13 && i < prefix.Length && prefix[i] == 10) i++;
        return start + i;
    }

    private static (long XrefOffset, long FooterOffset) ReadFooter(PdfSyntax syntax, long length)
    {
        // The supported slice requires a complete footer within the final 4 KiB.
        int count = (int)Math.Min(4096, length);
        long start = length - count;
        var tail = syntax.ReadSpan(start, count);
        int end = tail.Length;
        while (end > 0 && IsWhite(tail[end - 1])) end--;
        if (!tail[..end].EndsWith("%%EOF"u8)) throw Malformed("Missing final PDF EOF marker.");
        end -= 5;
        end = BeforeWhitespace(tail, end);
        int digitsEnd = end;
        while (end > 0 && tail[end - 1] is >= (byte)'0' and <= (byte)'9') end--;
        long offset = ReadDigits(tail[end..digitsEnd]);
        end = BeforeWhitespace(tail, end);
        if (!tail[..end].EndsWith("startxref"u8)) throw Malformed("Missing final startxref.");
        int marker = end - 9;
        if (start + marker == 0 ||
            !IsWhite(marker == 0 ? syntax.ReadSpan(start - 1, 1)[0] : tail[marker - 1]) ||
            offset < 9 || offset >= start + marker)
            throw new PdfException(PdfErrorCode.MalformedPdf, "Invalid startxref offset.") { IsInvalidFinalCrossReference = true };
        return (offset, start + marker);
    }

    private static int BeforeWhitespace(ReadOnlySpan<byte> bytes, int end)
    {
        int original = end;
        while (end > 0 && IsWhite(bytes[end - 1])) end--;
        return end < original ? end : throw Malformed("Invalid PDF footer separator.");
    }

    private static bool IsWhite(byte value) => value is 0 or 9 or 10 or 12 or 13 or 32;

    private static long ReadDigits(ReadOnlySpan<byte> digits)
    {
        if (digits.IsEmpty) throw Malformed("Missing decimal integer.");
        long result = 0;
        foreach (byte value in digits)
        {
            int digit = value - '0';
            if ((uint)digit > 9 || result > (long.MaxValue - digit) / 10)
                throw Malformed("Invalid decimal integer.");
            result = result * 10 + digit;
        }
        return result;
    }

    internal static PdfException Malformed(string message) => new(PdfErrorCode.MalformedPdf, message);
}
