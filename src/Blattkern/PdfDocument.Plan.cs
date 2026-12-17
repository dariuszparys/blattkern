using System.Globalization;
using System.Text;

namespace Blattkern;

public sealed partial class PdfDocument
{
    private IReadOnlyList<PdfWriteObject> PlanAttachment(PdfAttachmentRequest request, PdfWriteOptions options,
        ReadOnlyMemory<byte> content, PdfSyntax syntax, byte[]? checksum)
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
            if (request.Relationship is null || request.ModificationTime is null)
                throw new ArgumentException("The PDF/A-3 workflow requires a relationship and attachment modification time.", nameof(request));
            if (request.Relationship.Length > 127 || request.MediaType.Length > 127)
                throw new PdfException(PdfErrorCode.LimitExceeded, "PDF/A-3 name objects are limited to 127 bytes.");
        }
        else if (version < 14)
        {
            throw Unsupported("Ordinary attachments require PDF 1.4 or newer.");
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

        var plan = new AttachmentPlan(this, syntax);
        if (archival) plan.LocalizePageResources(catalog);
        return plan.Build(catalog, ascii ? fileName : unicodeName!, fileName, unicodeName, request, options, content, checksum);
    }

    private sealed partial class AttachmentPlan(PdfDocument document, PdfSyntax syntax)
    {
        private readonly List<PdfWriteObject> objects = [];
        private long nextNumber = document.index.Size;

        public IReadOnlyList<PdfWriteObject> Build(PdfDictionary catalog, PdfString key, PdfString fileName, PdfString? unicodeName,
            PdfAttachmentRequest request, PdfWriteOptions options, ReadOnlyMemory<byte> content, byte[]? checksum)
        {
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
                ["F"] = fileName,
                ["EF"] = new PdfDictionary(ef),
            };
            if (unicodeName != null)
            {
                file["UF"] = unicodeName;
                ef["UF"] = embedded;
            }
            if (request.Relationship != null) file["AFRelationship"] = new PdfName(request.Relationship);
            if (request.Description is { } description)
                file["Desc"] = new PdfString([0xfe, 0xff, .. UnicodeNameEncoding.GetBytes(description)]);
            var fileRef = Add(new PdfDictionary(file));

            if (options.Conversion is { } conversion)
                return ConvertCarrier(catalog, key, fileRef, conversion, options.ReplacementXmp!.Value);

            var originalNames = Entry(catalog, "Names");
            var names = originalNames == null ? new PdfDictionary(new Dictionary<string, PdfValue>()) : document.Dictionary(originalNames, syntax);
            var originalTree = Entry(names, "EmbeddedFiles");
            PdfValue updatedTree;
            if (originalTree == null)
            {
                updatedTree = Add(new PdfDictionary(new Dictionary<string, PdfValue> { ["Names"] = new PdfArray([key, fileRef]) }));
            }
            else
            {
                new AttachmentDiscovery(document, syntax, syntax.Cancellation).ValidateTree(originalTree, requireIndirect: options.IsPdfA3);
                updatedTree = Insert(originalTree, key, fileRef, root: true);
            }

            var changedCatalog = new Dictionary<string, PdfValue>(catalog.Entries);
            var changedNames = Set(names, "EmbeddedFiles", updatedTree);
            changedCatalog["Names"] = CopyOnWrite(originalNames, changedNames);
            if (request.Relationship != null)
            {
                var oldAf = Entry(catalog, "AF");
                var items = oldAf == null ? new List<PdfValue>() : Array(oldAf).Items.ToList();
                foreach (var item in items)
                {
                    syntax.Cancellation.ThrowIfCancellationRequested();
                    if (item is PdfDictionary direct && (!options.IsPdfA3 || Entry(direct, "EF") == null)) continue;
                    if (item is not PdfRef reference)
                        throw Malformed("Expected a Filespec reference in the associated-files array.");
                    _ = document.Dictionary(reference, syntax);
                }
                items.Add(fileRef);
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

        // Copy the chosen branch so other uses of shared indirect dictionaries and
        // arrays still see their original contents. Sibling references stay intact.
        private PdfValue Insert(PdfValue original, PdfString key, PdfRef fileRef, bool root)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            var node = document.Dictionary(original, syntax);
            if (root && Entry(node, "Limits") != null)
                throw Malformed("An EmbeddedFiles root cannot contain a Limits entry.");
            var changed = new Dictionary<string, PdfValue>(node.Entries);
            if (Entry(node, "Kids") is { } kids)
            {
                var children = Array(kids).Items.ToList();
                // The validation pass checked that child ranges are ordered and disjoint.
                int first = 0;
                int last = children.Count - 1;
                while (first < last)
                {
                    syntax.Cancellation.ThrowIfCancellationRequested();
                    int middle = first + (last - first) / 2;
                    var child = document.Dictionary(children[middle], syntax);
                    var (_, high) = Limits(child);
                    if (Compare(key, high) <= 0) last = middle;
                    else first = middle + 1;
                }
                children[first] = Insert(children[first], key, fileRef, root: false);
                changed["Kids"] = CopyOnWrite(kids, new PdfArray(children));
            }
            else
            {
                var names = Entry(node, "Names") ?? throw Malformed("Missing name-tree leaf entries.");
                var items = Array(names).Items.ToList();
                int i = 0;
                for (; i < items.Count; i += 2)
                {
                    if ((i & 255) == 0) syntax.Cancellation.ThrowIfCancellationRequested();
                    var other = (PdfString)items[i]; // Validated by attachment discovery.
                    int comparison = Compare(key, other);
                    if (comparison == 0)
                        throw new PdfException(PdfErrorCode.DuplicateAttachment, "The EmbeddedFiles tree already contains this key.");
                    if (comparison < 0) break;
                }
                items.InsertRange(i, [key, fileRef]);
                changed["Names"] = CopyOnWrite(names, new PdfArray(items));
            }
            if (!root)
            {
                var (low, high) = Limits(node);
                if (Compare(key, low) < 0 || Compare(key, high) > 0)
                    changed["Limits"] = CopyOnWrite(Entry(node, "Limits"),
                        new PdfArray([Compare(key, low) < 0 ? key : low, Compare(key, high) > 0 ? key : high]));
            }
            return CopyOnWrite(original, new PdfDictionary(changed));
        }

        private (PdfString Low, PdfString High) Limits(PdfDictionary node)
        {
            if (Entry(node, "Limits") is { } limits && Array(limits).Items is [PdfString low, PdfString high])
                return (low, high);
            throw Malformed("Missing or invalid EmbeddedFiles limits.");
        }

        private PdfArray Array(PdfValue value) =>
            document.Value(value, syntax) as PdfArray ?? throw Malformed("Expected a PDF array.");

        private static int Compare(PdfString a, PdfString b) => a.Bytes.AsSpan().SequenceCompareTo(b.Bytes);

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
