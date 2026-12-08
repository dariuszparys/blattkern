namespace Blattkern;

public sealed partial class PdfDocument
{
    private sealed class AttachmentDiscovery(PdfDocument document, PdfSyntax syntax, CancellationToken cancellation,
        bool specifications = false)
    {
        private readonly HashSet<PdfRef> treeNodes = [];
        private readonly Dictionary<PdfRef, Candidate> byReference = [];
        private readonly List<Candidate> inDiscoveryOrder = [];
        private int remainingVisits = 250_000;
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
            var catalog = document.Dictionary(document.index.Root, syntax);
            if (catalog.Entries.GetValueOrDefault("Type") is not PdfName { Value: "Catalog" })
                throw Malformed("Invalid catalog type.");
            if (Entry(catalog, "Names") is { } names &&
                Entry(document.Dictionary(names, syntax), "EmbeddedFiles") is { } tree)
                VisitNode(tree, 1);
            if (Entry(catalog, "AF") is { } af)
            {
                foreach (var item in ArrayValue(af).Items)
                {
                    ChargeVisit();
                    if (item is PdfDictionary direct)
                    {
                        if (specifications) Register(direct).Sources |= PdfAttachmentSources.CatalogAf;
                        else if (Entry(direct, "EF") is not null) throw Malformed("Expected an indirect Filespec.");
                        continue;
                    }
                    if (item is not PdfRef reference)
                        throw Malformed("Expected a Filespec reference in the associated-files array.");
                    Register(reference).Sources |= PdfAttachmentSources.CatalogAf;
                }
            }

            var result = new List<PdfAttachment>(inDiscoveryOrder.Count);
            foreach (var candidate in inDiscoveryOrder)
            {
                cancellation.ThrowIfCancellationRequested();
                if (Describe(candidate) is { } attachment) result.Add(attachment);
            }
            return result.AsReadOnly();
        }

        public void ValidateTree(PdfValue tree) => VisitNode(tree, 1, collectAttachments: false);

        // Return the first key in this subtree. lastKey tracks its final key, even across siblings.
        private byte[]? VisitNode(PdfValue value, int depth, bool collectAttachments = true)
        {
            ChargeVisit();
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
                    var firstChildKey = VisitNode(child, depth + 1, collectAttachments);
                    firstKey ??= firstChildKey;
                }
            }
            else
            {
                var pairs = ArrayValue(names!).Items;
                if (pairs.Count % 2 != 0) throw Malformed("Unpaired EmbeddedFiles name-tree key.");
                for (int i = 0; i < pairs.Count; i += 2)
                {
                    ChargeVisit();
                    var fileSpec = pairs[i + 1];
                    if (pairs[i] is not PdfString key || !(fileSpec is PdfRef || specifications && fileSpec is PdfDictionary))
                        throw Malformed("Invalid EmbeddedFiles name-tree entry.");
                    if (!specifications && lastKey is not null && lastKey.AsSpan().SequenceCompareTo(key.Bytes) >= 0)
                        throw Malformed("EmbeddedFiles keys must be distinct and in byte order.");
                    firstKey ??= key.Bytes;
                    lastKey = key.Bytes;
                    if (!collectAttachments) continue;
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

            // Only inspect stream headers for metadata. Extraction validates the selected stream's data.
            string? mediaType = null;
            long? declaredSize = null;
            if (!specifications)
            {
                var streams = document.Dictionary(embedded!, syntax);
                var standard = OptionalRef(streams, "F");
                var unicode = OptionalRef(streams, "UF");
                var payload = unicode ?? standard;
                if (payload is not null && (standard is null || unicode is null || standard == unicode))
                {
                    var target = document.index.Resolve(payload, syntax);
                    if (target.StreamOffset is null || target.Value is not PdfDictionary header)
                        throw Malformed("Embedded-file reference does not identify a stream.");
                    mediaType = OptionalName(header, "Subtype");
                    if (Entry(header, "Params") is { } parameters &&
                        Entry(document.Dictionary(parameters, syntax), "Size") is { } size)
                        declaredSize = document.Value(size, syntax) is PdfInteger { Value: >= 0 } integer
                            ? integer.Value : throw Malformed("Invalid declared embedded-file size.");
                }
            }

            return new PdfAttachment(new PdfAttachmentHandle(document.handleOwner, candidate.Reference), display ?? string.Empty)
            {
                Sources = candidate.Sources,
                NameTreeKeys = candidate.Keys.AsReadOnly(),
                FileName = fileName,
                UnicodeFileName = unicodeName,
                Relationship = OptionalName(file, "AFRelationship"),
                MediaType = mediaType,
                DeclaredSize = declaredSize,
            };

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

        private string? OptionalName(PdfDictionary dict, string key) =>
            Entry(dict, key) is { } value
                ? (document.Value(value, syntax) as PdfName)?.Value ?? throw Malformed($"Invalid /{key} name.")
                : null;

        private void ChargeVisit()
        {
            cancellation.ThrowIfCancellationRequested();
            if (--remainingVisits < 0)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Attachment discovery exceeds the traversal limit.");
        }
    }
}
