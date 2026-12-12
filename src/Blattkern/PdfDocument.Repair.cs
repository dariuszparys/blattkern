namespace Blattkern;

public sealed partial class PdfDocument
{
    /// <summary>Applies selected repairs and inspects the result. With no applicable changes the returned bytes
    /// match the input. Signed or encrypted documents cannot be updated.</summary>
    public PdfCarrierRepairResult RepairPdfA3Carrier(PdfCarrierRepairOptions options, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(options);
        const PdfCarrierRepairs supported = PdfCarrierRepairs.ImageInterpolation | PdfCarrierRepairs.AnnotationPrintFlag | PdfCarrierRepairs.Actions | PdfCarrierRepairs.EmbedTrueTypeFonts;
        if ((options.Repairs & ~supported) != 0) throw new ArgumentOutOfRangeException(nameof(options));
        EnsureWritable();
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = CreateSyntax(cancellationToken);
        var fieldsWithAdditionalActions = new HashSet<PdfRef?>();
        PdfWriteProtection.Check(index, syntax, options.Repairs.HasFlag(PdfCarrierRepairs.Actions) ? fieldsWithAdditionalActions : null);
        var plan = new CarrierRepairPlan(this, syntax, options, fieldsWithAdditionalActions);
        plan.Build();
        if (plan.Objects.Count == 0)
            return new(syntax.ReadBytes(0, checked((int)syntax.Length)), plan.Applied.AsReadOnly(), InspectPdfA3Carrier(cancellationToken)) { Fonts = plan.Fonts.AsReadOnly() };

        using var output = new MemoryStream();
        PdfRevisionWriter.Write(index, syntax, plan.Objects.Values.ToArray(), output, PdfWriteOptions.Default);
        var bytes = output.GetBuffer().AsMemory(0, checked((int)output.Length));
        using var updated = Open(bytes, cancellationToken, new PdfOpenOptions { MaximumParsedValues = maximumParsedValues });
        return new(bytes, plan.Applied.AsReadOnly(), updated.InspectPdfA3Carrier(cancellationToken)) { Fonts = plan.Fonts.AsReadOnly() };
    }

    private sealed partial class CarrierRepairPlan(PdfDocument document, PdfSyntax syntax, PdfCarrierRepairOptions options,
        HashSet<PdfRef?> fieldsWithAdditionalActions)
    {
        internal readonly Dictionary<PdfRef, PdfWriteObject> Objects = [];
        internal readonly List<PdfAppliedRepair> Applied = [];
        private readonly PdfInspectionObjects reader = new(document.index, syntax);
        private readonly Dictionary<PdfRef, (int Page, PdfPageObjectKind Kind)> locations = [];
        private readonly HashSet<PdfRef> removedAdditional = [];
        private readonly HashSet<PdfRef> removedActions = [];
        private long remainingCopyBytes = PdfIndex.MaxPdfBytes - syntax.Length;

        internal void Build()
        {
            if (options.Repairs == PdfCarrierRepairs.None) return;
            var usage = options.Repairs.HasFlag(PdfCarrierRepairs.EmbedTrueTypeFonts) ? new Dictionary<PdfRef, HashSet<byte>>() : null;
            new PdfA3ContentInspector(reader, (r, page, kind) => locations.TryAdd(r, (page, kind)), usage).CheckPages();
            foreach (var reference in reader.LiveReferences())
            {
                var obj = reader.Indirect(reference);
                if (obj.Value is PdfDictionary dictionary) RepairDictionary(obj, dictionary);
            }
            // An unreferenced live action can still fail PDF/A. Retire only objects whose last use was removed.
            RetireUnused(removedAdditional);
            RetireUnused(removedActions);
            if (usage is not null) EmbedFonts(usage);
        }

        private void RepairDictionary(PdfIndirect obj, PdfDictionary dictionary)
        {
            var fields = dictionary.Entries;
            var located = locations.TryGetValue(obj.Reference, out var location);
            bool annotation = located && location.Kind == PdfPageObjectKind.Annotation;
            bool page = located && location.Kind == PdfPageObjectKind.Page;
            bool catalog = obj.Reference == reader.Root;
            Dictionary<string, PdfValue>? edits = null;
            PdfCarrierRepairs changes = PdfCarrierRepairs.None;
            if (options.Repairs.HasFlag(PdfCarrierRepairs.ImageInterpolation) && obj.StreamOffset.HasValue &&
                reader.Name(dictionary, "Subtype") == "Image" && reader.Get<PdfBoolean>(dictionary, "Interpolate") is { Value: true })
            {
                (edits ??= new(fields))["Interpolate"] = new PdfBoolean(false);
                changes |= PdfCarrierRepairs.ImageInterpolation;
            }
            if (options.Repairs.HasFlag(PdfCarrierRepairs.AnnotationPrintFlag) && annotation &&
                reader.Name(dictionary, "Subtype") != "Popup")
            {
                var flags = reader.Resolve(fields.GetValueOrDefault("F"));
                long bits = (flags as PdfInteger)?.Value ?? 0;
                if (flags is (null or PdfInteger) && (bits & 4) == 0)
                {
                    (edits ??= new(fields))["F"] = new PdfInteger(bits | 4);
                    changes |= PdfCarrierRepairs.AnnotationPrintFlag;
                }
            }
            if (options.Repairs.HasFlag(PdfCarrierRepairs.Actions))
            {
                if ((catalog || page || annotation || fieldsWithAdditionalActions.Contains(obj.Reference)) && fields.TryGetValue("AA", out var aa) &&
                    reader.Dictionary(aa) is { } additional)
                {
                    (edits ??= new(fields)).Remove("AA");
                    if (aa is PdfRef container) removedAdditional.Add(container);
                    foreach (var target in additional.Entries.Values) TrackAction(target);
                    changes |= PdfCarrierRepairs.Actions;
                }
                string? key = catalog ? "OpenAction" : annotation ? "A" : null;
                if (key is not null && fields.TryGetValue(key, out var action) && IsRemovable(action, out var actionReferences))
                {
                    (edits ??= new(fields)).Remove(key);
                    removedActions.UnionWith(actionReferences);
                    changes |= PdfCarrierRepairs.Actions;
                }
            }
            if (edits is null) return;
            ReadOnlyMemory<byte>? data = null;
            if (obj.StreamOffset is { } offset)
            {
                long length = PdfStreams.Integer(dictionary, "Length", reader.Indirect);
                if (length < 0) throw Malformed("Negative stream length.");
                if (length > remainingCopyBytes) throw new PdfException(PdfErrorCode.LimitExceeded, "Repaired streams exceed the output limit.");
                syntax.VerifyStreamEnd(offset, length);
                syntax.ChargeEncoded(length);
                remainingCopyBytes -= length;
                data = document.input is ReadOnlyPdfMemory memory
                    ? memory.Bytes.Slice(checked((int)offset), (int)length) : syntax.ReadBytes(offset, (int)length);
            }
            Objects.Add(obj.Reference, new(obj.Reference, new PdfDictionary(edits), data));
            foreach (var kind in new[] { PdfCarrierRepairs.ImageInterpolation, PdfCarrierRepairs.AnnotationPrintFlag, PdfCarrierRepairs.Actions })
                if ((changes & kind) != 0) Record(obj.Reference, kind);
        }

        private bool IsRemovable(PdfValue value, out HashSet<PdfRef> references)
        {
            references = [];
            return InspectAction(value, false, [], references, 0);
        }

        private void TrackAction(PdfValue target)
        {
            if (IsRemovable(target, out var references)) removedActions.UnionWith(references);
        }

        private bool InspectAction(PdfValue token, bool allowArray, HashSet<PdfRef> visited,
            HashSet<PdfRef> references, int depth)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            if (depth > PdfSyntax.MaxDepth)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Action chain exceeds the nesting limit.");

            PdfRef? reference = token as PdfRef;
            if (reference is not null && !visited.Add(reference)) return false;
            var resolved = reader.Resolve(token);
            if (allowArray && resolved is PdfArray actions)
            {
                if (reference is not null) references.Add(reference);
                var removable = false;
                foreach (var action in actions.Items)
                    removable |= InspectAction(action, false, visited, references, depth + 1);
                return removable;
            }
            if (resolved is not PdfDictionary dictionary) return false;
            if (reference is not null) references.Add(reference);

            var result = reader.Name(dictionary, "S") is "JavaScript" or "Launch";
            if (dictionary.Entries.TryGetValue("Next", out var next))
                result |= InspectAction(next, true, visited, references, depth + 1);
            return result;
        }

        private void RetireUnused(HashSet<PdfRef> candidates)
        {
            if (candidates.Count == 0) return;
            var preserved = new HashSet<PdfRef>();
            Preserve(document.index.Trailer);
            foreach (var reference in reader.LiveReferences())
            {
                if (candidates.Contains(reference)) continue;
                Preserve(Objects.TryGetValue(reference, out var updated) ? updated.Value : reader.Indirect(reference).Value);
            }
            foreach (var reference in candidates.Except(preserved).OrderBy(r => r.Number))
            {
                Objects[reference] = new(reference, new PdfNull());
                Record(reference, PdfCarrierRepairs.Actions);
            }

            void Preserve(PdfValue value)
            {
                switch (value)
                {
                    case PdfRef reference when candidates.Contains(reference):
                        if (preserved.Add(reference))
                            Preserve(Objects.TryGetValue(reference, out var updated) ? updated.Value : reader.Indirect(reference).Value);
                        break;
                    case PdfDictionary dictionary:
                        foreach (var item in dictionary.Entries.Values) Preserve(item);
                        break;
                    case PdfArray array:
                        foreach (var item in array.Items) Preserve(item);
                        break;
                }
            }
        }

        private void Record(PdfRef reference, PdfCarrierRepairs kind) =>
            Applied.Add(new(kind, reference.Number, reference.Generation, locations.TryGetValue(reference, out var location) ? location.Page : null));
    }
}
