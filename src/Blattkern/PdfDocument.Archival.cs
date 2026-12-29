using System.Text;

namespace Blattkern;

public sealed partial class PdfDocument
{
    private void CheckPdfA3ObjectSpacing(Dictionary<int, PdfA3Delimiter> invalidSpacing, IReadOnlyList<PdfWriteObject> revisions)
    {
        // Both attachment paths replace the catalog. Only definitions that survive the update matter.
        invalidSpacing.Remove(index.Root.Number);
        if (invalidSpacing.Count == 0) return;
        foreach (var obj in revisions) invalidSpacing.Remove(obj.Reference.Number);
        if (invalidSpacing.Count == 0) return;
        int number = invalidSpacing.Keys.Min();
        if (invalidSpacing[number] == PdfA3Delimiter.Stream)
            throw Unsupported(FormattableString.Invariant($"Stream {number} requires an end-of-line after its declared /Length and before endstream for PDF/A-3 (6.1.7.1)."));
        throw Unsupported(FormattableString.Invariant($"Object number {number} has spacing around its delimiters that PDF/A-3 forbids (6.1.9)."));
    }

    private sealed partial class AttachmentPlan
    {
        /// <summary>Revises pages for an archival update, sets aside the pages to link and returns the page count.</summary>
        public int PreparePages(PdfDictionary catalog, bool archival, HashSet<int> linked, HashSet<int> illustrated)
        {
            var shared = new Dictionary<PdfDictionary, PdfRef>(ReferenceEqualityComparer.Instance);
            var reader = new PdfInspectionObjects(document.index, syntax);
            var visited = new HashSet<PdfRef>();
            if (linked.Count > 0) pageDiscovery = new AttachmentDiscovery(document, syntax, syntax.Cancellation);
            int number = 0;
            foreach (var page in PdfA3ContentInspector.Pages(reader, catalog, visited))
            {
                bool link = linked.Contains(++number);
                var existing = pageDiscovery is null ? null : PageFiles(page.Dictionary, link);
                pageDiscovery?.ChargeVisits(existing?.Items.Count ?? 0);
                if (pageDiscovery is not null && !link) CheckUnlinkedPage(page.Dictionary, existing);
                bool hasFigure = illustrated.Contains(number);
                var annotations = illustrated.Count > 0 ? ReadAnnotations(page.Dictionary, hasFigure) : null;
                var resources = archival ? page.InheritedResources : null;
                if (resources is null && !link) continue;
                if (page.Token is not PdfRef pageRef) throw Malformed("Expected an indirect page.");
                var revised = page.Dictionary;
                if (resources is not null)
                {
                    // PDF/A-3 §6.2.2. Make the nearest inherited dictionary explicit without
                    // decoding page content or duplicating a direct dictionary for every sibling.
                    if (resources is PdfDictionary direct)
                    {
                        if (!shared.TryGetValue(direct, out var reference))
                        {
                            reference = Add(direct);
                            shared.Add(direct, reference);
                        }
                        resources = reference;
                    }
                    revised = Set(revised, "Resources", resources);
                }
                if (link) linkedPages.Add(number, new LinkedPage(pageRef, revised, AssociatedFiles(existing, archival),
                    hasFigure ? annotations : null, hasFigure ? Geometry(page) : null));
                else objects.Add(new PdfWriteObject(pageRef, revised));
            }
            CheckAnnotationFiles();
            pageDiscovery?.ChargeVisits(visited.Count);
            return number;
        }

        private PdfPageGeometry Geometry(PdfA3ContentInspector.Page page) => PdfPageGeometry.Create(key =>
        {
            for (var node = new PdfA3ContentInspector.TreeNode(page.Dictionary, page.Parent); node is not null; node = node.Parent)
                if (Entry(node.Dictionary, key) is { } entry && document.Value(entry, syntax) is var value and not PdfNull)
                    return value;
            return null;
        }, value => document.Value(value, syntax));

        private IReadOnlyList<PdfWriteObject> ConvertCarrier(PdfDictionary catalog, IReadOnlyList<NameTreeEntry> additions,
            PdfA3ConversionOptions conversion, ReadOnlyMemory<byte> packet)
        {
            var changed = new Dictionary<string, PdfValue>(catalog.Entries);
            long availableForCopies = PdfIndex.MaxPdfBytes - syntax.Length - packet.Length -
                objects.Sum(obj => (long)(obj.Data?.Length ?? 0));
            var invalidSpacing = new Dictionary<int, PdfA3Delimiter>();
            var (associated, pairs, names) = NormalizeExistingFiles(catalog, availableForCopies, invalidSpacing);
            document.CheckPdfA3ObjectSpacing(invalidSpacing, objects);
            var oldAf = Entry(catalog, "AF");
            var oldNames = Entry(catalog, "Names");
            var tree = Entry(names, "EmbeddedFiles");
            pairs.AddRange(additions.Select(entry => (entry.Key, (PdfValue)entry.File)));
            pairs.Sort((a, b) => Compare(a.Key, b.Key));
            var sorted = new List<PdfValue>(checked(2 * pairs.Count));
            PdfString? previous = null;
            foreach (var pair in pairs)
            {
                syntax.Cancellation.ThrowIfCancellationRequested();
                if (previous is not null && Compare(previous, pair.Key) == 0)
                {
                    foreach (var entry in additions)
                        if (Compare(entry.Key, pair.Key) == 0) throw DuplicateName(entry.DisplayName, ExistingName);
                    throw new PdfException(PdfErrorCode.DuplicateAttachment, "A duplicate EmbeddedFiles key prevents archival registration.");
                }
                sorted.Add(pair.Key);
                sorted.Add(pair.File);
                previous = pair.Key;
            }

            var updatedTree = new PdfDictionary(new Dictionary<string, PdfValue> { ["Names"] = new PdfArray(sorted) });
            // The catalog's arrays, dictionaries and metadata stream can have unrelated owners.
            // Add invoice-specific entries only to private copies of those containers.
            var changedNames = Set(names, "EmbeddedFiles", CopyOnWrite(tree, updatedTree));
            changed["Names"] = CopyOnWrite(oldNames, changedNames);
            associated.AddRange(additions.Select(entry => (PdfValue)entry.File));
            // Conversion emits a single name-tree node and can register previously standalone files.
            pageDiscovery?.ChargeVisits(1 + pairs.Count + associated.Count);
            changed["AF"] = CopyOnWrite(oldAf, new PdfArray(associated));
            var metadata = new PdfDictionary(new Dictionary<string, PdfValue>
            {
                ["Type"] = new PdfName("Metadata"), ["Subtype"] = new PdfName("XML")
            });
            changed["Metadata"] = Add(metadata, packet);
            EnsureOutputIntent(changed, conversion);
            if (document.index.HeaderVersion < 17 && (Entry(catalog, "Version") is not { } version ||
                document.Value(version, syntax) is not PdfName { Value: "1.7" or "2.0" }))
                changed["Version"] = new PdfName("1.7");
            objects.Add(new PdfWriteObject(document.index.Root, new PdfDictionary(changed)));
            return objects;
        }

        public IReadOnlyList<PdfWriteObject> ExistingFileRevisions(IEnumerable<PdfValue> fileEntries)
        {
            NormalizeExistingFiles(document.Dictionary(document.index.Root, syntax), 0, preview: fileEntries);
            return objects;
        }

        private (List<PdfValue> Associated, List<(PdfString Key, PdfValue File)> Pairs, PdfDictionary Names)
            NormalizeExistingFiles(PdfDictionary catalog, long availableForCopies, Dictionary<int, PdfA3Delimiter>? invalidSpacing = null,
                IEnumerable<PdfValue>? preview = null)
        {
            var fixedSpecs = new HashSet<PdfRef>();
            var fixedStreams = new HashSet<PdfRef>();
            var treeNodes = new HashSet<PdfRef>();
            var pairs = new List<(PdfString Key, PdfValue File)>();
            var oldAf = Entry(catalog, "AF");
            List<PdfValue> associated = CatalogFiles(oldAf)?.Items.ToList() ?? [];
            var registered = associated.OfType<PdfRef>().ToHashSet();

            bool promotedAssociation = false;
            for (int i = 0; i < associated.Count; i++)
            {
                if (associated[i] is PdfDictionary direct && Entry(direct, "EF") is not null)
                {
                    associated[i] = Add(Normalize(direct));
                    promotedAssociation = true;
                }
            }
            if (promotedAssociation && oldAf is PdfRef afReference)
                objects.Add(new PdfWriteObject(afReference, new PdfArray(associated.ToArray())));

            var oldNames = Entry(catalog, "Names");
            var names = oldNames is null ? new PdfDictionary(new Dictionary<string, PdfValue>()) : document.Dictionary(oldNames, syntax);
            var tree = Entry(names, "EmbeddedFiles");
            if (tree is not null)
            {
                var normalized = VisitTree(tree, 1);
                if (!ReferenceEquals(normalized, tree) && oldNames is PdfRef namesReference)
                    objects.Add(new PdfWriteObject(namesReference, Set(names, "EmbeddedFiles", normalized)));
            }

            // Inspection has already visited every indirect file specification. Reuse its /EF entries.
            if (preview is not null)
            {
                foreach (var entry in preview) NormalizeStreams(entry);
            }
            else
            {
                // Include Filespecs reachable through annotations and standalone Filespecs.
                foreach (var reference in document.index.LiveReferences())
                {
                    syntax.Cancellation.ThrowIfCancellationRequested();
                    if (fixedSpecs.Contains(reference)) continue;
                    var obj = document.index.Resolve(reference, syntax, invalidSpacing);
                    if (obj.StreamOffset is null && obj.Value is PdfDictionary spec && Entry(spec, "EF") is not null)
                        Associate(Fix(reference, spec));
                }
            }

            return (associated, pairs, names);

            void Associate(PdfRef reference)
            {
                if (registered.Add(reference)) associated.Add(reference);
            }

            PdfRef Fix(PdfRef reference, PdfDictionary spec)
            {
                if (fixedSpecs.Add(reference))
                {
                    var normalized = Normalize(spec);
                    if (!ReferenceEquals(normalized, spec)) objects.Add(new PdfWriteObject(reference, normalized));
                }
                return reference;
            }

            PdfDictionary Normalize(PdfDictionary spec)
            {
                NormalizeStreams(Entry(spec, "EF")!);
                return Entry(spec, "AFRelationship") is null ? Set(spec, "AFRelationship", new PdfName("Unspecified")) : spec;
            }

            void NormalizeStreams(PdfValue entry)
            {
                syntax.Cancellation.ThrowIfCancellationRequested();
                var files = document.Dictionary(entry, syntax);
                foreach (var stream in files.Entries.Values.OfType<PdfRef>())
                {
                    syntax.Cancellation.ThrowIfCancellationRequested();
                    if (!fixedStreams.Add(stream)) continue;
                    var obj = document.index.Resolve(stream, syntax);
                    if (obj.StreamOffset is not { } offset || obj.Value is not PdfDictionary header)
                        throw Malformed("An embedded file is not a stream.");
                    if (Entry(header, "F") is not null) throw Unsupported("External embedded-file data is unsupported.");
                    if (Entry(header, "Subtype") is not null) continue;
                    var replacement = Set(header, "Subtype", new PdfName("application/octet-stream"));
                    if (preview is not null)
                    {
                        // Inspection needs the object number only. Never copy embedded data for a preview.
                        objects.Add(new PdfWriteObject(stream, replacement));
                        continue;
                    }
                    long size = PdfStreams.Integer(header, "Length", r => document.index.Resolve(r, syntax));
                    if (size < 0) throw Malformed("Negative embedded stream length.");
                    if (size > PdfStreams.MaxDecodedBytes || size > availableForCopies)
                        throw new PdfException(PdfErrorCode.LimitExceeded, "Embedded stream exceeds the archival copy limit.");
                    availableForCopies -= size;
                    syntax.VerifyStreamEnd(offset, size);
                    syntax.ChargeEncoded(size);
                    var encoded = document.input is ReadOnlyPdfMemory borrowed
                        ? borrowed.Bytes.Slice(checked((int)offset), (int)size)
                        : syntax.ReadBytes(offset, (int)size);
                    objects.Add(new PdfWriteObject(stream, replacement, encoded));
                }
            }

            PdfValue VisitTree(PdfValue token, int depth)
            {
                syntax.Cancellation.ThrowIfCancellationRequested();
                if (depth > PdfSyntax.MaxDepth)
                    throw new PdfException(PdfErrorCode.LimitExceeded, "EmbeddedFiles tree exceeds the nesting limit.");
                if (token is PdfRef reference && !treeNodes.Add(reference)) throw Malformed("Repeated EmbeddedFiles node.");
                var original = document.Dictionary(token, syntax);
                var node = original;
                if (Entry(node, "Kids") is { } kids)
                {
                    var children = Array(kids).Items;
                    PdfValue[]? normalizedKids = null;
                    for (int i = 0; i < children.Count; i++)
                    {
                        var child = VisitTree(children[i], depth + 1);
                        if (!ReferenceEquals(child, children[i]))
                        {
                            normalizedKids ??= children.ToArray();
                            normalizedKids[i] = child;
                        }
                    }
                    NormalizeArray("Kids", kids, normalizedKids);
                }

                if (Entry(node, "Names") is { } leaf)
                    NormalizeArray("Names", leaf, CollectFiles(Array(leaf).Items));
                if (ReferenceEquals(node, original)) return token;
                if (token is not PdfRef nodeReference) return node;
                objects.Add(new PdfWriteObject(nodeReference, node));
                return token;

                // Keep old keys and child nodes available to other owners. Only promote legacy
                // direct Filespecs to references, so even the old tree points at registered files.
                void NormalizeArray(string name, PdfValue originalArray, PdfValue[]? normalized)
                {
                    if (normalized is null) return;
                    var replacement = new PdfArray(normalized);
                    if (originalArray is PdfRef reference)
                        objects.Add(new PdfWriteObject(reference, replacement));
                    else
                        node = Set(node, name, replacement);
                }
            }

            PdfValue[]? CollectFiles(IReadOnlyList<PdfValue> items)
            {
                if (items.Count % 2 != 0) throw Malformed("Unpaired EmbeddedFiles entries.");
                PdfValue[]? normalizedItems = null;
                for (int i = 0; i < items.Count; i += 2)
                {
                    syntax.Cancellation.ThrowIfCancellationRequested();
                    if (pairs.Count >= PdfSyntax.MaxValueCount / 2 - 1)
                        throw new PdfException(PdfErrorCode.LimitExceeded, "Flattened EmbeddedFiles tree exceeds the object item limit.");
                    if (items[i] is not PdfString name) throw Malformed("Expected an EmbeddedFiles key string.");
                    var file = items[i + 1];
                    if (preview is not null && file is PdfRef) continue;
                    var spec = document.Dictionary(file, syntax, invalidSpacing);
                    if (Entry(spec, "EF") is not null)
                    {
                        var shared = file is PdfRef existing ? Fix(existing, spec) : Add(Normalize(spec));
                        Associate(shared);
                        if (file is PdfDictionary)
                        {
                            normalizedItems ??= items.ToArray();
                            normalizedItems[i + 1] = shared;
                        }
                        file = shared;
                    }
                    pairs.Add((name, file));
                }

                return normalizedItems;
            }
        }

        private void EnsureOutputIntent(Dictionary<string, PdfValue> catalog, PdfA3ConversionOptions conversion)
        {
            var original = catalog.GetValueOrDefault("OutputIntents");
            List<PdfValue> intents = original is null or PdfNull ? [] : Array(original).Items.ToList();
            PdfDictionary? donor = null;
            foreach (var value in intents)
            {
                var intent = document.Dictionary(value, syntax);
                if (Entry(intent, "S") is PdfName { Value: "GTS_PDFA1" }) return;
                if (Entry(intent, "DestOutputProfile") is not null) donor ??= intent;
            }
            var fields = new Dictionary<string, PdfValue>
            {
                ["Type"] = new PdfName("OutputIntent"), ["S"] = new PdfName("GTS_PDFA1")
            };
            if (donor is not null)
            {
                foreach (string field in (string[])["DestOutputProfile", "OutputConditionIdentifier", "OutputCondition", "RegistryName", "Info"])
                    if (Entry(donor, field) is { } value) fields[field] = value;
            }
            else
            {
                if (conversion.FallbackSrgbProfile.IsEmpty)
                    throw new ArgumentException("This carrier requires a fallback sRGB ICC profile.", nameof(conversion));
                var profile = new PdfDictionary(new Dictionary<string, PdfValue> { ["N"] = new PdfInteger(3) });
                fields["DestOutputProfile"] = Add(profile, conversion.FallbackSrgbProfile);
                fields["Info"] = fields["OutputConditionIdentifier"] = new PdfString(Encoding.ASCII.GetBytes("sRGB IEC61966-2.1"));
            }
            intents.Add(Add(new PdfDictionary(fields)));
            catalog["OutputIntents"] = CopyOnWrite(original, new PdfArray(intents));
        }
    }
}
