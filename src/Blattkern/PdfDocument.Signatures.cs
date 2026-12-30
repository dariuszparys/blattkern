using System.Security.Cryptography;

namespace Blattkern;

public sealed partial class PdfDocument
{
    private const int MaxSignatures = 256;
    private const long MaxHashedBytes = 4L << 30;
    private const int MaxFieldNameLength = 32_767;

    private sealed record FieldName(FieldName? Parent, string Part);

    /// <summary>Lists the signatures and document timestamps of the current revision, and checks whether the content that
    /// each one covers is unchanged.</summary>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <remarks><para>The result does not say whether to trust the signer. Anyone can create a certificate in any name, so
    /// check <see cref="PdfSignature.SignerCertificate"/> yourself. No network access takes place.</para>
    /// <para>A signature covers one revision of the file. Later revisions can add content. See
    /// <see cref="PdfSignature.CoversWholeDocument"/>.</para>
    /// <para>The method reads the form fields and the certification in the catalog, in this order. It does not return a
    /// signature that a later revision removed, or one that only a page annotation refers to. A document can hold up to
    /// 256 signatures, and one call hashes up to 4 GiB.</para></remarks>
    /// <exception cref="PdfException">The form is damaged or exceeds a limit. A damaged signature is reported in its
    /// <see cref="PdfSignature.Integrity"/> instead.</exception>
    public IReadOnlyList<PdfSignature> ReadSignatures(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = CreateSyntax(cancellationToken);
        var catalog = Dictionary(index.Root, syntax);
        var certification = Optional(catalog, "Perms") is PdfDictionary permissions
            ? permissions.Entries.GetValueOrDefault("DocMDP") : null;
        // A dictionary that is stored directly belongs to the innermost object around it.
        var permissionsContainer = catalog.Entries.GetValueOrDefault("Perms") as PdfRef ?? index.Root;
        var formContainer = catalog.Entries.GetValueOrDefault("AcroForm") as PdfRef ?? index.Root;
        var result = new List<PdfSignature>();
        var fields = new HashSet<PdfRef>();
        var signatures = new HashSet<PdfRef>();
        // One object can contain many signatures, so parse it once.
        var located = new Dictionary<PdfRef, (long Start, long End)?>();
        long hashed = 0;

        if (Optional(catalog, "AcroForm") is { } form)
        {
            if (form is not PdfDictionary { } entries) throw Malformed("Invalid interactive form.");
            if (Optional(entries, "Fields") is { } list)
                foreach (var field in (list as PdfArray ?? throw Malformed("Invalid form field list.")).Items)
                    ReadField(field, entries.Entries.GetValueOrDefault("Fields") as PdfRef ?? formContainer, null, false, 1);
        }
        // The certification normally belongs to a field.
        if (certification is not (null or PdfNull)) Add(certification, permissionsContainer, null);
        return result.AsReadOnly();

        PdfValue? Optional(PdfDictionary dictionary, string key) =>
            dictionary.Entries.GetValueOrDefault(key) is { } value && !IsMissing(value) && Value(value, syntax) is var resolved and not PdfNull
                ? resolved : null;

        // PDF defines a reference to a free or absent object as null.
        bool IsMissing(PdfValue value) => value is PdfRef reference && !index.IsDefined(reference);

        void ReadField(PdfValue field, PdfRef container, FieldName? parent, bool isSignature, int depth)
        {
            syntax.ChargeWorkItem();
            cancellationToken.ThrowIfCancellationRequested();
            if (depth > PdfSyntax.MaxDepth) throw new PdfException(PdfErrorCode.LimitExceeded, "Form field depth exceeds the limit.");
            if (IsMissing(field) || Value(field, syntax) is var resolved && resolved is PdfNull) return;
            if (field is PdfRef reference)
            {
                if (!fields.Add(reference)) throw Malformed("A form field occurs more than once.");
                container = reference;
            }
            var node = resolved as PdfDictionary ?? throw Malformed("Invalid form field.");
            var name = ReadableText(node, "T", syntax) is { } part ? new FieldName(parent, part) : parent;
            if (Optional(node, "FT") is { } type) isSignature = type is PdfName { Value: "Sig" };
            if (node.Entries.GetValueOrDefault("V") is { } value && value is not PdfNull &&
                (isSignature || TryValue(value, out _) is { } dictionary && PdfWriteProtection.IsSignatureDictionary(dictionary)))
                Add(value, container, name);
            if (Optional(node, "Kids") is { } kids)
                foreach (var kid in (kids as PdfArray ?? throw Malformed("Invalid form field children.")).Items)
                    ReadField(kid, node.Entries.GetValueOrDefault("Kids") as PdfRef ?? container, name, isSignature, depth + 1);
        }

        void Add(PdfValue value, PdfRef container, FieldName? field)
        {
            if (IsMissing(value)) return;
            if (value is PdfRef reference)
            {
                if (!signatures.Add(reference)) return;
                container = reference;
            }
            var resolved = TryValue(value, out var error);
            if (resolved is PdfNull) return;
            if (result.Count == MaxSignatures) throw new PdfException(PdfErrorCode.LimitExceeded, "The document has too many signatures.");
            string? name = Join(field);
            // An unreadable signature that certifies the document could permit anything, so report the strictest level.
            PdfCertificationLevel? level = value == certification ? PdfCertificationLevel.NoChanges : null;
            result.Add(resolved is PdfDictionary dictionary ? ReadSignature(dictionary, container, name, syntax, located, ref hashed) :
                error is PdfErrorCode.UnsupportedFeature or PdfErrorCode.LimitExceeded
                    ? new PdfSignature { FieldName = name, Certification = level, Integrity = PdfSignatureIntegrity.NotChecked, IntegrityMessage = "The signature is stored in an unsupported way or exceeds a limit." }
                    : new PdfSignature { FieldName = name, Certification = level, Integrity = PdfSignatureIntegrity.Invalid, IntegrityMessage = "The signature cannot be read." });
        }

        // Join the parts only for a signature. A long name with many children would otherwise be copied for each of them.
        static string? Join(FieldName? name)
        {
            var parts = new List<string>();
            int length = -1;
            for (; name is not null; name = name.Parent)
            {
                if ((length += name.Part.Length + 1) > MaxFieldNameLength) return null;
                parts.Add(name.Part);
            }
            parts.Reverse();
            return parts.Count == 0 ? null : string.Join('.', parts);
        }

        // One damaged signature must not hide the others.
        PdfValue? TryValue(PdfValue value, out PdfErrorCode? code)
        {
            code = null;
            try { return Value(value, syntax); }
            catch (PdfException error) when (syntax.IsLocal(error)) { code = error.Code; return null; }
        }
    }

    private PdfSignature ReadSignature(PdfDictionary dictionary, PdfRef container, string? name,
        PdfSyntax syntax, Dictionary<PdfRef, (long Start, long End)?> located, ref long hashed)
    {
        string? problem = FindRange(dictionary, container, syntax, located, out long gapStart, out long gapEnd, out long end);
        Func<PdfRef, PdfIndirect?>? revision = null;
        bool opened = false;
        string? format = (Signed(dictionary, "SubFilter") as PdfName)?.Value;
        bool timestamp = Signed(dictionary, "Type") is PdfName { Value: "DocTimeStamp" } || format == "ETSI.RFC3161";
        CmsVerifier? check = null;
        var integrity = PdfSignatureIntegrity.Invalid;
        if (problem is null && !(timestamp ? format == "ETSI.RFC3161" : format is "adbe.pkcs7.detached" or "ETSI.CAdES.detached"))
            (integrity, problem) = (PdfSignatureIntegrity.NotChecked, $"Signature format {format ?? "without a name"} is not supported.");
        if (problem is null)
        {
            hashed += gapStart + end - gapEnd;
            if (hashed > MaxHashedBytes) throw new PdfException(PdfErrorCode.LimitExceeded, "The signed content exceeds the operation limit.");
            check = CmsVerifier.Verify(((PdfString)dictionary.Entries["Contents"]).Bytes, hash =>
            {
                using var content = IncrementalHash.CreateHash(hash);
                Append(content, 0, gapStart);
                Append(content, gapEnd, end);
                return content.GetHashAndReset();
            }, timestamp);
            (integrity, problem) = (check.Integrity, check.Message);
        }
        var result = new PdfSignature
        {
            FieldName = name, Kind = timestamp ? PdfSignatureKind.DocumentTimestamp : PdfSignatureKind.Signature, Format = format,
            Certification = ReadCertification(),
            Name = Text("Name"), Reason = Text("Reason"),
            Location = Text("Location"), ContactInfo = Text("ContactInfo"),
            ClaimedSigningTime = check?.SigningTime ?? ParseDate(Text("M")),
            Integrity = integrity, IntegrityMessage = problem,
            CoveredLength = end, CoversWholeDocument = end == syntax.Length,
            SignerCertificate = check?.Signer, Certificates = check?.Certificates.AsReadOnly() ?? (IReadOnlyList<ReadOnlyMemory<byte>>)[],
            Timestamp = timestamp ? check?.ToTimestamp() : check?.SignatureTimestamp
        };
        // The next signature reads the current revision again.
        if (revision is not null) syntax.CachedContainer = null;
        return result;

        string? Text(string key) => Signed(dictionary, key) is PdfString text ? DecodeTextString(text.Bytes) : null;

        PdfValue? Signed(PdfDictionary owner, string key) => TrySigned(owner.Entries.GetValueOrDefault(key), out var value) ? value : null;

        // A later revision can replace an indirect value, so read the one that was signed. False means that it is unknown.
        bool TrySigned(PdfValue? stored, out PdfValue? value)
        {
            value = stored is PdfNull ? null : stored;
            if (stored is not PdfRef reference) return true;
            value = null;
            if (!opened) (revision, opened) = (end > 0 ? index.OpenRevision(end, syntax) : null, true);
            try
            {
                if (revision is null) return false;
                if (revision(reference) is not { } target) return true;
                if (target.StreamOffset is not null) return false;
                value = target.Value is PdfNull ? null : target.Value;
                return true;
            }
            catch (PdfException error) when (syntax.IsLocal(error)) { return false; }
        }

        // The signature itself states the level. A later revision can drop the catalog entry that points to it.
        // Whatever is unusable or unknown could be a certification, so report the strictest level for it.
        PdfCertificationLevel? ReadCertification()
        {
            const PdfCertificationLevel strictest = PdfCertificationLevel.NoChanges;
            if (!TrySigned(dictionary.Entries.GetValueOrDefault("Reference"), out var list)) return strictest;
            if (list is null) return null;
            if (list is not PdfArray references) return strictest;
            foreach (var item in references.Items)
            {
                if (!TrySigned(item, out var entry)) return strictest;
                if (entry is null) continue;
                if (entry is not PdfDictionary reference) return strictest;
                if (!TrySigned(reference.Entries.GetValueOrDefault("TransformMethod"), out var method)) return strictest;
                if (method is not PdfName { Value: "DocMDP" }) continue;
                // ISO 32000-1, Table 254 sets level 2 for a missing value.
                if (!TrySigned(reference.Entries.GetValueOrDefault("TransformParams"), out var stated)) return strictest;
                if (stated is null) return PdfCertificationLevel.FormFilling;
                if (stated is not PdfDictionary parameters || !TrySigned(parameters.Entries.GetValueOrDefault("P"), out var level)) return strictest;
                return level is null ? PdfCertificationLevel.FormFilling :
                    level is PdfInteger { Value: >= 1 and <= 3 } permitted ? (PdfCertificationLevel)permitted.Value : strictest;
            }
            return null;
        }

        void Append(IncrementalHash content, long position, long limit)
        {
            Span<byte> chunk = stackalloc byte[8192];
            for (int count; position < limit; position += count)
            {
                count = (int)Math.Min(chunk.Length, limit - position);
                syntax.ReadBytes(position, chunk[..count]);
                content.AppendData(chunk[..count]);
            }
        }
    }

    /// <summary>Returns why the byte range is unusable, or null if it covers the file from its start to
    /// <paramref name="end"/> except for exactly the signature value in this dictionary.</summary>
    private string? FindRange(PdfDictionary dictionary, PdfRef container, PdfSyntax syntax,
        Dictionary<PdfRef, (long Start, long End)?> located, out long gapStart, out long gapEnd, out long end)
    {
        (gapStart, gapEnd, end) = (0, 0, 0);
        if (dictionary.Entries.GetValueOrDefault("ByteRange") is not PdfArray { Items:
                [PdfInteger { Value: 0 }, PdfInteger { Value: > 0 } first, PdfInteger { Value: > 0 } second, PdfInteger { Value: >= 0 } rest] } ||
            dictionary.Entries.GetValueOrDefault("Contents") is not PdfString contents ||
            second.Value <= first.Value || second.Value > syntax.Length || rest.Value > syntax.Length - second.Value)
            return "The signature does not state a usable byte range.";

        // The dictionary itself has to be inside the range. Otherwise a new dictionary could borrow an old signature.
        const string misplaced = "The signature leaves out content other than its own value.";
        if (Locate(container) is not { } location ||
            location.Start >= first.Value || location.End < second.Value || location.End > second.Value + rest.Value) return misplaced;
        long length = second.Value - first.Value;
        if (length < 2 || length > PdfSyntax.MaxObjectSyntaxLength) return misplaced;
        // The gap has to be this one hexadecimal string, which can contain white space.
        if (syntax.ReadSpan(first.Value, 1)[0] != '<') return misplaced;
        syntax.Position = first.Value;
        try
        {
            if (syntax.ReadValue() is not PdfString value || syntax.Position != second.Value ||
                !value.Bytes.AsSpan().SequenceEqual(contents.Bytes)) return misplaced;
        }
        catch (PdfException error) when (syntax.IsLocal(error)) { return misplaced; }
        (gapStart, gapEnd, end) = (first.Value, second.Value, second.Value + rest.Value);
        return null;

        (long Start, long End)? Locate(PdfRef reference) =>
            located.TryGetValue(reference, out var known) ? known : located[reference] = index.LocateDirect(reference, syntax);
    }
}
