namespace Blattkern;

public sealed partial class PdfDocument
{
    private sealed class AttachmentDiscovery(PdfDocument document, PdfSyntax syntax, CancellationToken cancellation,
        bool specifications = false)
    {
        private readonly HashSet<PdfRef> treeNodes = [];
        private readonly HashSet<PdfRef> pageNodes = [];
        private readonly Dictionary<PdfRef, Candidate> byReference = [];
        private readonly List<Candidate> inDiscoveryOrder = [];
        private readonly Dictionary<Candidate, PdfAttachment?> described = [];
        public const int MaxVisits = 250_000;
        private int remainingVisits = MaxVisits;
        private int keyPosition;
        private byte[]? lastKey;

        private sealed class Candidate(PdfValue reference)
        {
            public PdfValue Reference { get; } = reference;
            public List<PdfAttachmentKey> Keys { get; } = [];
            public PdfAttachmentSources Sources { get; set; }
        }

        public IReadOnlyList<PdfAttachment> Read()
        {
            RegisterDocumentFiles();
            return DescribeAll(inDiscoveryOrder);
        }

        // Register the document's files first, so a file it shares with a page keeps its tree keys and sources.
        public IReadOnlyList<PdfPageAttachments> ReadPages()
        {
            var catalog = RegisterDocumentFiles();
            var pages = new List<List<Candidate>>();
            VisitPageNode(Entry(catalog, "Pages") ?? throw Malformed("Missing page tree."), null, 0, page => pages.Add(PageFiles(page.Dictionary)));
            var result = new List<PdfPageAttachments>(pages.Count);
            foreach (var page in pages)
                result.Add(new PdfPageAttachments(result.Count + 1, DescribeAll(page)));
            return result.AsReadOnly();
        }

        // Page /AF arrays are not read, so damage there does not hide the figures.
        public IReadOnlyList<PdfFigureAttachments> ReadFigures()
        {
            var catalog = RegisterDocumentFiles();
            var annotations = new List<(PageNode Page, int Number, PdfDictionary Annotation, List<Candidate> Files)>();
            int number = 0;
            VisitPageNode(Entry(catalog, "Pages") ?? throw Malformed("Missing page tree."), null, 0, page =>
            {
                number++;
                if (Entry(page.Dictionary, "Annots") is not { } entry || Defined(entry) is not { } value) return;
                foreach (var item in ArrayValue(value).Items)
                {
                    ChargeVisits();
                    if (Defined(item) is not { } target) continue;
                    var annotation = target as PdfDictionary ?? throw Malformed("Expected an annotation dictionary.");
                    if (AnnotationFiles(annotation) is { Count: > 0 } files) annotations.Add((page, number, annotation, files));
                }
            });

            // Read the files after the walk. Sources then includes every place that refers to a file, and a PDF that keeps
            // annotations and file specifications in different object streams does not decode both for each figure.
            var embedded = new Dictionary<Candidate, bool>();
            var figures = new List<(int Index, IReadOnlyList<PdfAttachment> Attachments)>();
            for (int i = 0; i < annotations.Count; i++)
                if (DescribeAll(annotations[i].Files.FindAll(IsEmbedded)) is { Count: > 0 } attachments)
                    figures.Add((i, attachments));

            // Damaged geometry matters only for an area with embedded files.
            var result = new List<PdfFigureAttachments>(figures.Count);
            foreach (var (index, attachments) in figures)
            {
                cancellation.ThrowIfCancellationRequested();
                var (page, pageNumber, annotation, _) = annotations[index];
                var rectangle = Entry(annotation, "Rect") is { } rect ? document.Value(rect, syntax) : null;
                result.Add(new PdfFigureAttachments(pageNumber, page.Geometry.Display(PdfPageGeometry.Box(rectangle, page.Resolve)),
                    Title(annotation, "Contents") ?? Title(annotation, "Subj"), attachments));
            }
            return result.AsReadOnly();

            // Editors can delete an annotation and leave a reference behind. PDF defines it as null.
            PdfValue? Defined(PdfValue value) =>
                value is PdfRef reference && !document.index.IsDefined(reference) ? null
                    : document.Value(value, syntax) is var target and not PdfNull ? target : null;

            // A string refers to a file outside the PDF.
            bool IsEmbedded(Candidate file)
            {
                if (!embedded.TryGetValue(file, out bool result))
                    embedded.Add(file, result = document.Value(file.Reference, syntax) switch
                    {
                        PdfDictionary specification => Entry(specification, "EF") is not null,
                        PdfString or PdfNull => false,
                        _ => throw Malformed("Expected a Filespec dictionary for an annotation.")
                    });
                return result;
            }

            string? Title(PdfDictionary annotation, string key) =>
                document.ReadableText(annotation, key, syntax) is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;
        }

        // Only a file attachment annotation defines /FS as its file.
        private List<Candidate> AnnotationFiles(PdfDictionary annotation)
        {
            var files = new List<Candidate>();
            if (Entry(annotation, "FS") is { } file and not PdfString &&
                document.OptionalName(annotation, "Subtype", syntax) == "FileAttachment")
                files.Add(RegisterAssociated(file, PdfAttachmentSources.Annotation, "Expected a Filespec in the file attachment annotation."));
            AddAssociated(annotation, PdfAttachmentSources.Annotation, files);
            return files;
        }

        private List<Candidate> PageFiles(PdfDictionary page)
        {
            var files = new List<Candidate>();
            AddAssociated(page, PdfAttachmentSources.PageAf, files);
            return files;
        }

        private void AddAssociated(PdfDictionary owner, PdfAttachmentSources source, List<Candidate> files)
        {
            if (Entry(owner, "AF") is not { } af || document.Value(af, syntax) is not (var associated and not PdfNull)) return;
            var known = files.ToHashSet();
            foreach (var item in ArrayValue(associated).Items)
                if (RegisterAssociated(item, source) is var file && known.Add(file))
                    files.Add(file);
        }

        private sealed record PageNode(PdfDocument Document, PdfSyntax Syntax, PdfDictionary Dictionary, PageNode? Parent)
        {
            private readonly Dictionary<string, PdfValue?> inherited = [];
            private PdfPageGeometry? geometry;

            public PdfPageGeometry Geometry => geometry ??= PdfPageGeometry.Create(Inherited, Resolve);
            public PdfValue Resolve(PdfValue value) => Document.Value(value, Syntax);

            /// <summary>Resolves an inheritable entry once per node. As in ReadPageEvidence, a null defers to the parent.</summary>
            public PdfValue? Inherited(string key)
            {
                if (inherited.TryGetValue(key, out var known)) return known;
                var value = Entry(Dictionary, key) is { } entry && Document.Value(entry, Syntax) is var own and not PdfNull
                    ? own : Parent?.Inherited(key);
                inherited.Add(key, value);
                return value;
            }
        }

        private PdfDictionary RegisterDocumentFiles()
        {
            var catalog = document.Dictionary(document.index.Root, syntax);
            if (document.OptionalName(catalog, "Type", syntax) != "Catalog")
                throw Malformed("Invalid catalog type.");
            if (Entry(catalog, "Names") is { } names &&
                Entry(document.Dictionary(names, syntax), "EmbeddedFiles") is { } tree)
                VisitNode(tree, 1);
            if (Entry(catalog, "AF") is { } af)
                foreach (var item in ArrayValue(af).Items)
                    RegisterAssociated(item, PdfAttachmentSources.CatalogAf);
            return catalog;
        }

        // Number pages like ReadPageEvidence. /AF is not inheritable, so ignore it on intermediate nodes.
        private void VisitPageNode(PdfValue value, PageNode? parent, int depth, Action<PageNode> visit)
        {
            ChargeVisits();
            if (depth > PdfSyntax.MaxDepth)
                throw new PdfException(PdfErrorCode.LimitExceeded, $"Page tree exceeds {PdfSyntax.MaxDepth} levels.");
            if (value is not PdfRef reference || !pageNodes.Add(reference))
                throw Malformed("Invalid or repeated page reference.");
            var node = document.Dictionary(value, syntax);
            var current = new PageNode(document, syntax, node, parent);
            switch (document.OptionalName(node, "Type", syntax))
            {
                case "Pages":
                    foreach (var kid in ArrayValue(Entry(node, "Kids") ?? throw Malformed("Missing page tree children.")).Items)
                        VisitPageNode(kid, current, depth + 1, visit);
                    break;
                case "Page":
                    visit(current);
                    break;
                default:
                    throw Malformed("Invalid page tree node.");
            }
        }

        private Candidate RegisterAssociated(PdfValue item, PdfAttachmentSources source,
            string error = "Expected a Filespec in the associated-files array.")
        {
            ChargeVisits();
            if (item is not (PdfRef or PdfDictionary)) throw Malformed(error);
            var candidate = Register(item);
            candidate.Sources |= source;
            return candidate;
        }

        private IReadOnlyList<PdfAttachment> DescribeAll(List<Candidate> candidates)
        {
            var result = new List<PdfAttachment>(candidates.Count);
            foreach (var candidate in candidates)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!described.TryGetValue(candidate, out var attachment))
                    described.Add(candidate, attachment = Describe(candidate));
                if (attachment is not null) result.Add(attachment);
            }
            return result.AsReadOnly();
        }

        public Dictionary<PdfRef, (PdfString Low, PdfString High)> ValidateTree(PdfValue tree, bool requireIndirect)
        {
            var ranges = new Dictionary<PdfRef, (PdfString Low, PdfString High)>();
            VisitNode(tree, 1, ranges, requireIndirect);
            return ranges;
        }

        // Return the first key in this subtree. lastKey tracks its final key, even across siblings.
        private byte[]? VisitNode(PdfValue value, int depth,
            Dictionary<PdfRef, (PdfString Low, PdfString High)>? ranges = null, bool requireIndirect = false)
        {
            ChargeVisits();
            if (depth > 64)
                throw new PdfException(PdfErrorCode.LimitExceeded, "EmbeddedFiles tree exceeds 64 levels.");
            if (value is PdfRef reference && !treeNodes.Add(reference))
                throw Malformed("Repeated or cyclic EmbeddedFiles tree node.");
            var node = document.Dictionary(value, syntax);
            var kids = Entry(node, "Kids");
            var names = Entry(node, "Names");
            if ((kids is null) == (names is null))
                throw Malformed("An EmbeddedFiles node must contain exactly one of Kids and Names.");

            byte[]? firstKey = null;
            if (kids is not null)
            {
                var children = ArrayValue(kids);
                if (children.Items.Count == 0) throw Malformed("Empty EmbeddedFiles Kids array.");
                foreach (var child in children.Items)
                {
                    if (child is not PdfRef) throw Malformed("Expected an indirect EmbeddedFiles child.");
                    var firstChildKey = VisitNode(child, depth + 1, ranges, requireIndirect);
                    firstKey ??= firstChildKey;
                }
            }
            else
            {
                var pairs = ArrayValue(names!).Items;
                if (pairs.Count % 2 != 0) throw Malformed("Unpaired EmbeddedFiles name-tree key.");
                for (int i = 0; i < pairs.Count; i += 2)
                {
                    ChargeVisits();
                    var fileSpec = pairs[i + 1];
                    if (pairs[i] is not PdfString key || !(fileSpec is PdfRef || !requireIndirect && fileSpec is PdfDictionary))
                        throw Malformed("Invalid EmbeddedFiles name-tree entry.");
                    if (!specifications && lastKey is not null && lastKey.AsSpan().SequenceCompareTo(key.Bytes) >= 0)
                        throw Malformed("EmbeddedFiles keys must be distinct and in byte order.");
                    firstKey ??= key.Bytes;
                    lastKey = key.Bytes;
                    if (ranges is not null) continue;
                    var candidate = Register(fileSpec);
                    candidate.Sources |= PdfAttachmentSources.EmbeddedFiles;
                    candidate.Keys.Add(new PdfAttachmentKey(key.Bytes, specifications ? DecodeTextString(key.Bytes) : TryDecodeText(key.Bytes), keyPosition++));
                }
            }

            var limits = Entry(node, "Limits");
            if (!specifications && (depth > 1 || limits is not null))
            {
                if (limits is null || firstKey is null ||
                    ArrayValue(limits).Items is not [PdfString lower, PdfString upper] ||
                    !firstKey.AsSpan().SequenceEqual(lower.Bytes) || !lastKey.AsSpan().SequenceEqual(upper.Bytes))
                    throw Malformed("EmbeddedFiles Limits must match the subtree's first and last keys.");
                // Every non-root child is indirect. Keep only the checked bounds for insertion.
                if (depth > 1) ranges?.Add((PdfRef)value, (lower, upper));
            }
            return firstKey;
        }

        private PdfAttachment? Describe(Candidate candidate)
        {
            var file = document.Dictionary(candidate.Reference, syntax);
            var embedded = Entry(file, "EF");
            if (embedded is null && !specifications) return null;
            var f = document.OptionalString(file, "F", syntax);
            var uf = document.OptionalString(file, "UF", syntax);
            string? unicodeName = uf is null ? null : specifications ? DecodeTextString(uf.Bytes) : DecodeName(uf.Bytes);
            string? fileName = f is null ? null : specifications ? DecodeTextString(f.Bytes) : TryDecodeText(f.Bytes);
            if (unicodeName is null && fileName is null && f is not null)
                fileName = DecodeName(f.Bytes);
            string? display = unicodeName ?? fileName ?? candidate.Keys.FirstOrDefault()?.Text;
            if (display is null && !specifications) throw Unsupported("The Filespec has no supported display name.");

            var metadata = specifications ? default : ReadEmbeddedMetadata(document.Dictionary(embedded!, syntax));
            return new PdfAttachment(document.Handle(candidate.Reference), display ?? string.Empty)
            {
                Sources = candidate.Sources,
                NameTreeKeys = candidate.Keys.AsReadOnly(),
                FileName = fileName,
                UnicodeFileName = unicodeName,
                Relationship = document.OptionalName(file, "AFRelationship", syntax),
                MediaType = metadata.MediaType,
                DeclaredSize = metadata.DeclaredSize,
                Description = document.ReadableText(file, "Desc", syntax),
                CreationTime = metadata.CreationTime,
                ModificationTime = metadata.ModificationTime,
            };
        }

        // Listing and linked updates inspect only stream headers. Extraction validates the data.
        public (string? MediaType, long? DeclaredSize, DateTimeOffset? CreationTime, DateTimeOffset? ModificationTime)
            ReadEmbeddedMetadata(PdfDictionary streams)
        {
            var standard = OptionalRef(streams, "F");
            var unicode = OptionalRef(streams, "UF");
            var payload = unicode ?? standard;
            if (payload is null || (standard is not null && unicode is not null && standard != unicode))
                return default;

            var target = document.index.Resolve(payload, syntax);
            if (target.StreamOffset is null || target.Value is not PdfDictionary header)
                throw Malformed("Embedded-file reference does not identify a stream.");
            var mediaType = document.OptionalName(header, "Subtype", syntax);
            if (Entry(header, "Params") is not { } entry) return (mediaType, null, null, null);
            var parameters = document.Dictionary(entry, syntax);
            long? declaredSize = null;
            if (Entry(parameters, "Size") is { } size)
                declaredSize = document.Value(size, syntax) is PdfInteger { Value: >= 0 } integer
                    ? integer.Value : throw Malformed("Invalid declared embedded-file size.");
            return (mediaType, declaredSize, ParseDate(document.ReadableText(parameters, "CreationDate", syntax)),
                ParseDate(document.ReadableText(parameters, "ModDate", syntax)));
        }

        private Candidate Register(PdfValue reference)
        {
            if (reference is PdfRef key && byReference.TryGetValue(key, out var existing)) return existing;
            var candidate = new Candidate(reference);
            if (reference is PdfRef indirect) byReference.Add(indirect, candidate);
            inDiscoveryOrder.Add(candidate);
            return candidate;
        }

        private static PdfValue? Entry(PdfDictionary dict, string key) =>
            dict.Entries.GetValueOrDefault(key) is { } value and not PdfNull ? value : null;

        private PdfArray ArrayValue(PdfValue value) =>
            document.Value(value, syntax) as PdfArray ?? throw Malformed("Expected a PDF array.");

        // A linked write accounts for the same walk as ReadPages, including repeated entries.
        public void ChargeVisits(int count = 1)
        {
            cancellation.ThrowIfCancellationRequested();
            if (count > remainingVisits)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Attachment discovery exceeds the traversal limit.");
            remainingVisits -= count;
        }
    }
}
