using System.Globalization;
using System.Text;

namespace Blattkern;

public sealed partial class PdfDocument
{
    /// <summary>A checked attachment with its encoded name-tree key and filenames.</summary>
    private sealed record NewAttachment(AttachmentPayload Payload, PdfString Key, PdfString FileName, PdfString? UnicodeName);

    private readonly record struct NameTreeEntry(PdfString Key, PdfRef File, string DisplayName);

    private IReadOnlyList<PdfWriteObject> PlanAttachments(IReadOnlyList<AttachmentPayload> payloads, PdfWriteOptions options,
        PdfSyntax syntax, string parameter)
    {
        var catalog = Dictionary(index.Root, syntax);
        if (OptionalName(catalog, "Type", syntax) != "Catalog")
            throw Malformed("Invalid catalog type.");
        int version = index.HeaderVersion;
        if (catalog.Entries.GetValueOrDefault("Version") is { } declared and not PdfNull)
        {
            if (Value(declared, syntax) is not PdfName catalogVersion)
                throw Malformed("Invalid catalog version.");
            int number = catalogVersion.Value switch
            {
                "1.0" => 10, "1.1" => 11, "1.2" => 12, "1.3" => 13,
                "1.4" => 14, "1.5" => 15, "1.6" => 16, "1.7" => 17, "2.0" => 20,
                _ => throw Unsupported("Unsupported catalog version.")
            };
            version = Math.Max(version, number);
        }

        bool archival = options.IsPdfA3 || options.Conversion is not null;
        if (archival)
        {
            if (options.IsPdfA3 && version != 17) throw Unsupported("The PDF/A-3 workflow requires an effective PDF 1.7 carrier.");
            version = Math.Max(17, version);
        }
        else if (version < 14)
        {
            throw Unsupported("Ordinary attachments require PDF 1.4 or newer.");
        }

        var attachments = payloads.Select(payload => EncodeNames(payload, version, archival, parameter)).ToArray();
        var keys = attachments.OrderBy(attachment => attachment.Key, NameTreeKeyOrder).ToArray();
        for (int i = 1; i < keys.Length; i++)
            if (NameTreeKeyOrder.Compare(keys[i - 1].Key, keys[i].Key) == 0)
                throw DuplicateName(keys[i].Payload.Request.FileName, "is used by more than one attachment in this update");

        var plan = new AttachmentPlan(this, syntax);
        var linked = payloads.SelectMany(payload => payload.Request.PageNumbers).ToHashSet();
        var illustrated = payloads.SelectMany(payload => payload.Request.Figures).Select(figure => figure.PageNumber).ToHashSet();
        if (archival || linked.Count > 0)
        {
            int count = plan.PreparePages(catalog, archival, linked, illustrated);
            foreach (var (request, _, _) in payloads)
            {
                foreach (int number in request.PageNumbers)
                    if (number > count)
                        throw PageOutOfRange(request, number, FormattableString.Invariant($"The document's last page is {count}."), parameter);
                foreach (var figure in request.Figures)
                {
                    var (page, area) = plan.Place(figure);
                    if (!Contains(page, figure.Bounds))
                        throw FigureOutOfRange(request, figure,
                            FormattableString.Invariant($"The visible page measures {page.Right:0.######} by {page.Top:0.######} points."), parameter);
                    if (area.Left >= area.Right || area.Bottom >= area.Top)
                        throw FigureOutOfRange(request, figure, "It is empty after rounding.", parameter);
                }
            }
        }
        var objects = plan.Build(catalog, attachments, options);
        plan.CheckPageReferences();
        return objects;
    }

    // Rounding can move a figure that fills the page just beyond its edge.
    private static bool Contains(PdfPageBounds page, PdfPageBounds area) => area.Left >= 0 && area.Bottom >= 0 &&
        area.Right <= page.Right + 0.000001 && area.Top <= page.Top + 0.000001;

    private static readonly Comparer<PdfString> NameTreeKeyOrder =
        Comparer<PdfString>.Create((a, b) => a.Bytes.AsSpan().SequenceCompareTo(b.Bytes));

    private static PdfException DuplicateName(string fileName, string reason) =>
        new(PdfErrorCode.DuplicateAttachment, $"The filename \"{fileName}\" {reason}.");

    private static NewAttachment EncodeNames(AttachmentPayload payload, int version, bool archival, string parameter)
    {
        var request = payload.Request;
        if (archival)
        {
            if (request.Relationship is null || request.ModificationTime is null)
                throw new ArgumentException("The PDF/A-3 workflow requires a relationship and attachment modification time.", parameter);
            if (request.Relationship.Length > 127 || request.MediaType.Length > 127)
                throw new PdfException(PdfErrorCode.LimitExceeded, "PDF/A-3 name objects are limited to 127 bytes.");
        }
        else if (request.Relationship != null && version < 20)
        {
            throw Unsupported("This PDF version supports plain attachments only.");
        }
        if (request.Relationship == "EncryptedPayload")
            throw Unsupported("Creating an encrypted payload wrapper is unsupported.");

        bool ascii = request.FileName.All(ch => ch is >= ' ' and <= '~');
        if (version < 17 && !ascii)
            throw Unsupported("PDF 1.4–1.6 attachments require a printable ASCII filename.");
        var fallback = new StringBuilder(request.FileName.Length);
        foreach (var rune in request.FileName.EnumerateRunes())
            fallback.Append(rune.IsAscii ? (char)rune.Value : '_');
        var fileName = new PdfString(Encoding.ASCII.GetBytes(fallback.ToString()));
        PdfString? unicodeName = null;
        if (version >= 17)
        {
            int byteLength = 2 + UnicodeNameEncoding.GetByteCount(request.FileName);
            if (byteLength > (archival ? 32_767 : PdfSyntax.MaxStringLength))
                throw new PdfException(PdfErrorCode.LimitExceeded, "Encoded Unicode filename exceeds the PDF string limit.");
            var bytes = new byte[byteLength];
            bytes[0] = 0xfe;
            bytes[1] = 0xff;
            UnicodeNameEncoding.GetBytes(request.FileName, bytes.AsSpan(2));
            unicodeName = new PdfString(bytes);
        }

        return new NewAttachment(payload, ascii ? fileName : unicodeName!, fileName, unicodeName);
    }

    private sealed partial class AttachmentPlan(PdfDocument document, PdfSyntax syntax)
    {
        private readonly List<PdfWriteObject> objects = [];
        private readonly Dictionary<int, LinkedPage> linkedPages = [];
        private readonly Dictionary<PdfRef, PdfArray?> pageArrays = [];
        private readonly HashSet<PdfValue> checkedFiles = [];
        private readonly HashSet<PdfValue> unlinkedFiles = [];
        private readonly List<PdfValue> annotationFiles = [];
        private AttachmentDiscovery? pageDiscovery;
        private long nextNumber = document.index.Size;
        private long firstDanglingPageReference = long.MaxValue;

        /// <param name="Annotations">The page's annotations, or null for a page without a new figure.</param>
        /// <param name="Geometry">Null for a page without a new figure.</param>
        private sealed record LinkedPage(PdfRef Reference, PdfDictionary Page, List<PdfValue> Files,
            PageAnnotationList? Annotations, PdfPageGeometry? Geometry);

        /// <param name="Areas">The position and rectangle of each file attachment annotation on a page with a new figure.</param>
        private sealed record PageAnnotationList(IReadOnlyList<PdfValue> Items, List<(int Position, PdfPageBounds Area)> Areas);

        /// <summary>Returns the visible page and the figure's rounded area in the page's user space.</summary>
        public (PdfPageBounds Page, PdfPageBounds Area) Place(PdfFigure figure)
        {
            var geometry = linkedPages[figure.PageNumber].Geometry!.Value;
            var area = geometry.UserSpace(figure.Bounds);
            return (geometry.Bounds, new(Round(area.Left), Round(area.Bottom), Round(area.Right), Round(area.Top)));
        }

        public IReadOnlyList<PdfWriteObject> Build(PdfDictionary catalog, IReadOnlyList<NewAttachment> attachments, PdfWriteOptions options)
        {
            var entries = new NameTreeEntry[attachments.Count];
            for (int i = 0; i < entries.Length; i++)
                entries[i] = new NameTreeEntry(attachments[i].Key, AddFile(attachments[i]), attachments[i].Payload.Request.FileName);
            LinkPages(attachments, entries);
            if (options.Conversion is { } conversion)
                return ConvertCarrier(catalog, entries, conversion, options.ReplacementXmp!.Value);

            var originalNames = Entry(catalog, "Names");
            var names = originalNames == null ? new PdfDictionary(new Dictionary<string, PdfValue>()) : document.Dictionary(originalNames, syntax);
            var originalTree = Entry(names, "EmbeddedFiles");
            var sorted = entries.OrderBy(entry => entry.Key, NameTreeKeyOrder).ToArray();
            PdfValue updatedTree;
            pageDiscovery?.ChargeVisits(entries.Length);
            if (originalTree == null)
            {
                pageDiscovery?.ChargeVisits();
                updatedTree = Add(new PdfDictionary(new Dictionary<string, PdfValue>
                {
                    ["Names"] = new PdfArray(sorted.SelectMany(entry => new PdfValue[] { entry.Key, entry.File }).ToArray())
                }));
            }
            else
            {
                // Insertion preserves the existing nodes and keys. ValidateTree charges both.
                var discovery = pageDiscovery ?? new AttachmentDiscovery(document, syntax, syntax.Cancellation);
                var ranges = discovery.ValidateTree(originalTree, requireIndirect: options.IsPdfA3);
                updatedTree = Insert(originalTree, sorted, ranges, root: true);
            }

            var changedCatalog = new Dictionary<string, PdfValue>(catalog.Entries);
            var changedNames = Set(names, "EmbeddedFiles", updatedTree);
            changedCatalog["Names"] = CopyOnWrite(originalNames, changedNames);
            var associated = attachments.Zip(entries, (attachment, entry) => (attachment.Payload.Request.Relationship, entry.File))
                .Where(file => file.Relationship != null).Select(file => file.File).ToArray();
            if (associated.Length > 0)
            {
                var oldAf = Entry(catalog, "AF");
                var items = AssociatedFiles(CatalogFiles(oldAf), options.IsPdfA3);
                items.AddRange(associated);
                pageDiscovery?.ChargeVisits(items.Count);
                changedCatalog["AF"] = CopyOnWrite(oldAf, new PdfArray(items));
            }
            if (options.ReplacementXmp is { } xmp)
            {
                changedCatalog["Metadata"] = Add(new PdfDictionary(new Dictionary<string, PdfValue>
                {
                    ["Type"] = new PdfName("Metadata"), ["Subtype"] = new PdfName("XML"),
                }), xmp);
            }
            objects.Add(new PdfWriteObject(document.index.Root, new PdfDictionary(changedCatalog)));
            return objects;
        }

        // The catalog can share a page's array. Only pages treat an indirect null as absent.
        private PdfArray? CatalogFiles(PdfValue? value)
        {
            if (value is null) return null;
            if (value is PdfRef reference && pageArrays.TryGetValue(reference, out var array))
                return array ?? throw Malformed("Expected a PDF array.");
            return Array(value);
        }

        // Count shared arrays once per page, but parse them only once per update.
        private PdfArray? PageFiles(PdfDictionary page, bool link)
        {
            var value = Entry(page, "AF");
            if (value is null) return null;
            try
            {
                if (value is not PdfRef reference) return Array(value);
                if (pageArrays.TryGetValue(reference, out var cached)) return cached;
                var resolved = document.Value(reference, syntax);
                var array = resolved is PdfNull ? null : resolved as PdfArray ?? throw Malformed("Expected a PDF array.");
                pageArrays.Add(reference, array);
                return array;
            }
            catch (PdfException error) when (!link && error.Code is PdfErrorCode.MalformedPdf or PdfErrorCode.UnsupportedFeature)
            {
                // An invalid entry on an untouched page does not prevent linking another page.
                return null;
            }
        }

        // New objects get consecutive generation-zero numbers starting at /Size. A page must
        // not acquire a file through an old reference to a new array, Filespec or payload.
        private void RememberDanglingReference(PdfValue? value)
        {
            if (value is PdfRef { Generation: 0 } reference && reference.Number >= document.index.Size)
                firstDanglingPageReference = Math.Min(firstDanglingPageReference, reference.Number);
        }

        public void CheckPageReferences()
        {
            // The revision writer allocates the cross-reference stream after the planned objects.
            long size = nextNumber + (document.index.UsesXrefStream ? 1 : 0);
            if (firstDanglingPageReference < size)
                throw Malformed("A page has a dangling associated-file reference into the new revision.");
        }

        private void CheckUnlinkedPage(PdfDictionary page, PdfArray? existing)
        {
            RememberDanglingReference(Entry(page, "AF"));
            if (existing is null) return;
            foreach (var item in existing.Items) CheckUnlinkedFile(item);
        }

        private void CheckUnlinkedFile(PdfValue? item)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            if (item is not (PdfRef or PdfDictionary) || checkedFiles.Contains(item) || !unlinkedFiles.Add(item)) return;
            RememberDanglingReference(item);
            try
            {
                InspectPageFileStreams(document.Dictionary(item, syntax));
            }
            catch (PdfException error) when (error.Code is PdfErrorCode.MalformedPdf or PdfErrorCode.UnsupportedFeature)
            {
                // Leave unrelated damage alone. If a selected page shares this file, check it there.
            }
        }

        // Check the files after the page walk. A PDF that keeps annotations and file specifications
        // in different object streams would otherwise decode both for each annotation.
        private void CheckAnnotationFiles()
        {
            foreach (var file in annotationFiles) CheckUnlinkedFile(file);
        }

        // An old figure must not acquire a new file. PdfWriteProtection has already refused annotations
        // that are missing or not dictionaries. Count every visit that ListFigureAttachments makes.
        private PageAnnotationList ReadAnnotations(PdfDictionary page, bool hasFigure)
        {
            if (Entry(page, "Annots") is not { } entry || document.Value(entry, syntax) is not PdfArray annotations) return new([], []);
            var areas = new List<(int, PdfPageBounds)>();
            for (int i = 0; i < annotations.Items.Count; i++)
            {
                pageDiscovery!.ChargeVisits();
                var annotation = document.Dictionary(annotations.Items[i], syntax);
                if (hasFigure && AttachmentArea(annotation) is { } area) areas.Add((i, area));
                if (Entry(annotation, "FS") is { } file and not PdfString)
                {
                    pageDiscovery.ChargeVisits();
                    annotationFiles.Add(file);
                }
                var files = AnnotationFiles(annotation);
                pageDiscovery.ChargeVisits(files.Count);
                annotationFiles.AddRange(files);
            }
            return new(annotations.Items, areas);
        }

        private PdfPageBounds? AttachmentArea(PdfDictionary annotation)
        {
            if (Entry(annotation, "Subtype") is not { } subtype ||
                document.Value(subtype, syntax) is not PdfName { Value: "FileAttachment" }) return null;
            try
            {
                return PdfPageGeometry.Box(Entry(annotation, "Rect") is { } rect ? document.Value(rect, syntax) : null,
                    value => document.Value(value, syntax));
            }
            catch (PdfException error) when (error.Code is PdfErrorCode.MalformedPdf or PdfErrorCode.UnsupportedFeature)
            {
                return null; // Without a readable rectangle, the annotation cannot enclose the new figure.
            }
        }

        private IReadOnlyList<PdfValue> AnnotationFiles(PdfDictionary annotation)
        {
            if (Entry(annotation, "AF") is not { } associated) return [];
            RememberDanglingReference(associated);
            try
            {
                return document.Value(associated, syntax) is PdfArray files ? files.Items : [];
            }
            catch (PdfException error) when (error.Code is PdfErrorCode.MalformedPdf or PdfErrorCode.UnsupportedFeature)
            {
                // The update keeps the annotation as it is, including any damage.
                return [];
            }
        }

        private PdfDictionary? InspectPageFileStreams(PdfDictionary file)
        {
            if (Entry(file, "EF") is not { } embedded) return null;
            RememberDanglingReference(embedded);
            var streams = document.Dictionary(embedded, syntax);
            RememberDanglingReference(Entry(streams, "F"));
            RememberDanglingReference(Entry(streams, "UF"));
            return streams;
        }

        private void LinkPages(IReadOnlyList<NewAttachment> attachments, NameTreeEntry[] entries)
        {
            if (pageDiscovery is null) return;
            for (int i = 0; i < entries.Length; i++)
                foreach (int number in attachments[i].Payload.Request.PageNumbers)
                {
                    pageDiscovery.ChargeVisits();
                    linkedPages[number].Files.Add(entries[i].File);
                }
            AddFigures(attachments, entries);
            foreach (var (reference, page, files, annotations, _) in linkedPages.Values)
            {
                var revised = Set(page, "AF", CopyOnWrite(Entry(page, "AF"), new PdfArray(files)));
                if (annotations is not null) revised = Set(revised, "Annots", CopyOnWrite(Entry(page, "Annots"), new PdfArray(annotations.Items)));
                objects.Add(new PdfWriteObject(reference, revised));
            }
        }

        private void AddFigures(IReadOnlyList<NewAttachment> attachments, NameTreeEntry[] entries)
        {
            // Grouping keeps the order in which the requests name the figures and their files.
            var figures = attachments.Zip(entries, (attachment, entry) =>
                    attachment.Payload.Request.Figures.Select(figure => (Figure: figure, entry.File)))
                .SelectMany(pair => pair).GroupBy(pair => pair.Figure, pair => (PdfValue)pair.File);
            PdfDictionary? appearance = null;
            var added = new Dictionary<int, List<(int Position, PdfRef Annotation)>>();
            foreach (var figure in figures)
            {
                syntax.Cancellation.ThrowIfCancellationRequested();
                var files = figure.ToArray();
                pageDiscovery!.ChargeVisits(2 + files.Length);
                // PDF/A-3 §6.3.3 requires an appearance. An empty one leaves the page as it looks.
                appearance ??= new PdfDictionary(new Dictionary<string, PdfValue>
                {
                    ["N"] = Add(new PdfDictionary(new Dictionary<string, PdfValue>
                    {
                        ["Type"] = new PdfName("XObject"), ["Subtype"] = new PdfName("Form"),
                        ["BBox"] = Rectangle(new PdfPageBounds(0, 0, 1, 1)),
                    }), ReadOnlyMemory<byte>.Empty)
                });
                var area = Place(figure.Key).Area;
                var annotation = new Dictionary<string, PdfValue>
                {
                    ["Type"] = new PdfName("Annot"),
                    ["Subtype"] = new PdfName("FileAttachment"),
                    ["Rect"] = Rectangle(area),
                    ["F"] = new PdfInteger(4), // Print, which PDF/A requires.
                    ["AP"] = appearance,
                    ["FS"] = files[0],
                    ["AF"] = new PdfArray(files),
                };
                // Chrome shows /Contents in a note that covers the page around the figure.
                if (figure.Key.Title is { } title)
                    annotation["Subj"] = new PdfString([0xfe, 0xff, .. UnicodeNameEncoding.GetBytes(title)]);
                if (!added.TryGetValue(figure.Key.PageNumber, out var annotations))
                    added.Add(figure.Key.PageNumber, annotations = []);
                // Viewers stack annotations in array order. Put the figure above an old one that encloses it, and otherwise
                // below everything, so that links, form fields and attachment icons inside the figure keep working.
                int position = linkedPages[figure.Key.PageNumber].Annotations!.Areas
                    .Where(old => Encloses(old.Area, area)).Select(old => old.Position + 1).LastOrDefault();
                annotations.Add((position, Add(new PdfDictionary(annotation))));
            }
            foreach (var (number, annotations) in added)
            {
                var existing = linkedPages[number].Annotations!.Items;
                var positions = annotations.ToLookup(item => item.Position, item => item.Annotation);
                var items = new List<PdfValue>(existing.Count + annotations.Count);
                for (int i = 0; i <= existing.Count; i++)
                {
                    items.AddRange(positions[i]);
                    if (i < existing.Count) items.Add(existing[i]);
                }
                linkedPages[number] = linkedPages[number] with { Annotations = new(items, []) };
            }
        }

        private static bool Encloses(PdfPageBounds outer, PdfPageBounds inner) => outer.Left <= inner.Left &&
            outer.Bottom <= inner.Bottom && outer.Right >= inner.Right && outer.Top >= inner.Top;

        private static PdfArray Rectangle(PdfPageBounds box) => new([Number(box.Left), Number(box.Bottom), Number(box.Right), Number(box.Top)]);

        private static PdfReal Number(double value) => new(value) { Lexeme = value.ToString("0.######", CultureInfo.InvariantCulture) };

        private List<PdfValue> AssociatedFiles(PdfArray? original, bool requireIndirect)
        {
            List<PdfValue> items = original is null ? [] : [.. original.Items];
            foreach (var item in items)
            {
                syntax.Cancellation.ThrowIfCancellationRequested();
                if (item is not (PdfRef or PdfDictionary) ||
                    (requireIndirect && item is PdfDictionary direct && Entry(direct, "EF") is not null))
                    throw Malformed("Expected a Filespec reference in the associated-files array.");
                if (pageDiscovery is not null && !checkedFiles.Add(item)) continue;
                var file = document.Dictionary(item, syntax);
                if (pageDiscovery is not null && InspectPageFileStreams(file) is { } streams)
                    pageDiscovery.ReadEmbeddedMetadata(streams);
            }
            return items;
        }

        private PdfRef AddFile(NewAttachment attachment)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            var (request, content, checksum) = attachment.Payload;
            var stream = new Dictionary<string, PdfValue>
            {
                ["Type"] = new PdfName("EmbeddedFile"),
                ["Subtype"] = new PdfName(request.MediaType),
            };
            if (request.ModificationTime is { } date)
            {
                var offset = date.Offset.Duration();
                string stamp = checksum is null
                    ? date.UtcDateTime.ToString("'D:'yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture)
                    : string.Create(CultureInfo.InvariantCulture, $"D:{date:yyyyMMddHHmmss}{(date.Offset < TimeSpan.Zero ? '-' : '+')}{offset.Hours:D2}'{offset.Minutes:D2}'");
                var parameters = new Dictionary<string, PdfValue>
                {
                    ["Size"] = new PdfInteger(content.Length),
                    ["ModDate"] = new PdfString(Encoding.ASCII.GetBytes(stamp)),
                };
                if (checksum is not null) parameters["CheckSum"] = new PdfString(checksum);
                stream["Params"] = new PdfDictionary(parameters);
            }
            else if (request.Relationship == null)
            {
                stream["Params"] = new PdfDictionary(new Dictionary<string, PdfValue> { ["Size"] = new PdfInteger(content.Length) });
            }
            var embedded = Add(new PdfDictionary(stream), content);
            var ef = new Dictionary<string, PdfValue> { ["F"] = embedded };
            var file = new Dictionary<string, PdfValue>
            {
                ["Type"] = new PdfName("Filespec"),
                ["F"] = attachment.FileName,
                ["EF"] = new PdfDictionary(ef),
            };
            if (attachment.UnicodeName is { } unicodeName)
            {
                file["UF"] = unicodeName;
                ef["UF"] = embedded;
            }
            if (request.Relationship != null) file["AFRelationship"] = new PdfName(request.Relationship);
            if (request.Description is { } description)
                file["Desc"] = new PdfString([0xfe, 0xff, .. UnicodeNameEncoding.GetBytes(description)]);
            return Add(new PdfDictionary(file));
        }

        // Copy each chosen branch once so other uses of shared indirect dictionaries and
        // arrays still see their original contents. Sibling references stay intact.
        private PdfValue Insert(PdfValue original, ReadOnlySpan<NameTreeEntry> entries,
            Dictionary<PdfRef, (PdfString Low, PdfString High)> ranges, bool root)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            var node = document.Dictionary(original, syntax);
            if (root && Entry(node, "Limits") != null)
                throw Malformed("An EmbeddedFiles root cannot contain a Limits entry.");
            var changed = new Dictionary<string, PdfValue>(node.Entries);
            if (Entry(node, "Kids") is { } kids)
            {
                var children = Array(kids).Items.ToList();
                // The validation pass checked that child ranges are ordered and disjoint, and the entries are
                // sorted. Each child takes the keys up to its upper limit. The last one also takes all greater keys.
                int start = 0;
                for (int child = 0; start < entries.Length; child++)
                {
                    syntax.Cancellation.ThrowIfCancellationRequested();
                    var reference = (PdfRef)children[child];
                    var high = ranges[reference].High;
                    int end = child == children.Count - 1 ? entries.Length : start;
                    while (end < entries.Length && Compare(entries[end].Key, high) <= 0) end++;
                    if (end == start) continue;
                    children[child] = Insert(reference, entries[start..end], ranges, root: false);
                    start = end;
                }
                changed["Kids"] = CopyOnWrite(kids, new PdfArray(children));
            }
            else
            {
                var names = Entry(node, "Names") ?? throw Malformed("Missing name-tree leaf entries.");
                var items = Array(names).Items; // Validated by attachment discovery.
                var merged = new List<PdfValue>(checked(items.Count + 2 * entries.Length));
                int next = 0;
                for (int i = 0; i < items.Count; i += 2)
                {
                    if ((i & 255) == 0) syntax.Cancellation.ThrowIfCancellationRequested();
                    var other = (PdfString)items[i];
                    for (; next < entries.Length; next++)
                    {
                        int comparison = Compare(entries[next].Key, other);
                        if (comparison == 0) throw DuplicateName(entries[next].DisplayName, ExistingName);
                        if (comparison > 0) break;
                        merged.AddRange([entries[next].Key, entries[next].File]);
                    }
                    merged.AddRange([other, items[i + 1]]);
                }
                foreach (var entry in entries[next..]) merged.AddRange([entry.Key, entry.File]);
                changed["Names"] = CopyOnWrite(names, new PdfArray(merged));
            }
            if (!root)
            {
                var (low, high) = ranges[(PdfRef)original];
                var (first, last) = (entries[0].Key, entries[^1].Key);
                if (Compare(first, low) < 0 || Compare(last, high) > 0)
                    changed["Limits"] = CopyOnWrite(Entry(node, "Limits"),
                        new PdfArray([Compare(first, low) < 0 ? first : low, Compare(last, high) > 0 ? last : high]));
            }
            return CopyOnWrite(original, new PdfDictionary(changed));
        }

        private const string ExistingName = "already identifies an attachment in this PDF";

        private PdfArray Array(PdfValue value) =>
            document.Value(value, syntax) as PdfArray ?? throw Malformed("Expected a PDF array.");

        private static int Compare(PdfString a, PdfString b) => NameTreeKeyOrder.Compare(a, b);

        private static PdfValue? Entry(PdfDictionary dict, string name) =>
            dict.Entries.GetValueOrDefault(name) is { } value and not PdfNull ? value : null;

        private static PdfDictionary Set(PdfDictionary dictionary, string name, PdfValue value) =>
            new(new Dictionary<string, PdfValue>(dictionary.Entries) { [name] = value });

        private PdfValue CopyOnWrite(PdfValue? original, PdfValue changed) => original is PdfRef ? Add(changed) : changed;

        private PdfRef Add(PdfValue value, ReadOnlyMemory<byte>? data = null)
        {
            if (nextNumber > int.MaxValue)
                throw new PdfException(PdfErrorCode.LimitExceeded, "No supported object number is available for the attachment.");
            var reference = new PdfRef((int)nextNumber++, 0);
            objects.Add(new PdfWriteObject(reference, value, data));
            return reference;
        }
    }
}
