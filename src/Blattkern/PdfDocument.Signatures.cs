using System.Security.Cryptography;

namespace Blattkern;

public sealed partial class PdfDocument
{
    private const int MaxSignatures = 256;
    private const long MaxHashedBytes = 4L << 30;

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
        var result = new List<PdfSignature>();
        var fields = new HashSet<PdfRef>();
        var signatures = new HashSet<PdfRef>();
        long hashed = 0;

        if (Optional(catalog, "AcroForm") is { } form)
        {
            if (form is not PdfDictionary { } entries) throw Malformed("Invalid interactive form.");
            if (Optional(entries, "Fields") is { } list)
                foreach (var field in (list as PdfArray ?? throw Malformed("Invalid form field list.")).Items)
                    ReadField(field, null, null, false, 1);
        }
        // The certification normally belongs to a field.
        if (certification is not (null or PdfNull)) Add(certification, null, null);
        return result.AsReadOnly();

        PdfValue? Optional(PdfDictionary dictionary, string key) =>
            dictionary.Entries.GetValueOrDefault(key) is { } value && Value(value, syntax) is var resolved and not PdfNull ? resolved : null;

        void ReadField(PdfValue field, PdfRef? container, string? parentName, bool isSignature, int depth)
        {
            syntax.ChargeWorkItem();
            cancellationToken.ThrowIfCancellationRequested();
            if (depth > PdfSyntax.MaxDepth) throw new PdfException(PdfErrorCode.LimitExceeded, "Form field depth exceeds the limit.");
            if (field is PdfRef reference)
            {
                if (!fields.Add(reference)) throw Malformed("A form field occurs more than once.");
                container = reference;
            }
            var node = Dictionary(field, syntax);
            string? name = ReadableText(node, "T", syntax) is { } part ? parentName is null ? part : $"{parentName}.{part}" : parentName;
            if (Optional(node, "FT") is { } type) isSignature = type is PdfName { Value: "Sig" };
            if (node.Entries.GetValueOrDefault("V") is { } value && value is not PdfNull &&
                (isSignature || Value(value, syntax) is PdfDictionary dictionary && dictionary.Entries.ContainsKey("ByteRange")))
                Add(value, container, name);
            if (Optional(node, "Kids") is { } kids)
                foreach (var kid in (kids as PdfArray ?? throw Malformed("Invalid form field children.")).Items)
                    ReadField(kid, container, name, isSignature, depth + 1);
        }

        void Add(PdfValue value, PdfRef? container, string? name)
        {
            if (value is PdfRef reference)
            {
                if (!signatures.Add(reference)) return;
                container = reference;
            }
            var resolved = Value(value, syntax);
            if (resolved is PdfNull) return;
            if (result.Count == MaxSignatures) throw new PdfException(PdfErrorCode.LimitExceeded, "The document has too many signatures.");
            result.Add(ReadSignature(resolved as PdfDictionary ?? throw Malformed("Invalid signature value."), container, name,
                value is PdfRef && value == certification, syntax, ref hashed));
        }
    }

    private PdfSignature ReadSignature(PdfDictionary dictionary, PdfRef? container, string? name, bool certifies,
        PdfSyntax syntax, ref long hashed)
    {
        string? format = (Direct("SubFilter") as PdfName)?.Value;
        bool timestamp = Direct("Type") is PdfName { Value: "DocTimeStamp" } || format == "ETSI.RFC3161";
        string? problem = FindRange(dictionary, container, syntax, out long gapStart, out long gapEnd, out long end);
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
        return new PdfSignature
        {
            FieldName = name, Kind = timestamp ? PdfSignatureKind.DocumentTimestamp : PdfSignatureKind.Signature, Format = format,
            Certification = certifies ? ReadCertification(dictionary, syntax) : null,
            Name = ReadableText(dictionary, "Name", syntax), Reason = ReadableText(dictionary, "Reason", syntax),
            Location = ReadableText(dictionary, "Location", syntax), ContactInfo = ReadableText(dictionary, "ContactInfo", syntax),
            ClaimedSigningTime = check?.SigningTime ?? ParseDate(ReadableText(dictionary, "M", syntax)),
            Integrity = integrity, IntegrityMessage = problem,
            CoveredLength = end, CoversWholeDocument = end == syntax.Length,
            SignerCertificate = check?.Signer, Certificates = check?.Certificates.AsReadOnly() ?? (IReadOnlyList<ReadOnlyMemory<byte>>)[],
            Timestamp = timestamp ? check?.ToTimestamp() : check?.SignatureTimestamp
        };

        PdfValue? Direct(string key) => dictionary.Entries.GetValueOrDefault(key) is { } value ? Value(value, syntax) : null;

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
    private string? FindRange(PdfDictionary dictionary, PdfRef? container, PdfSyntax syntax, out long gapStart, out long gapEnd, out long end)
    {
        (gapStart, gapEnd, end) = (0, 0, 0);
        if (dictionary.Entries.GetValueOrDefault("ByteRange") is not PdfArray { Items:
                [PdfInteger { Value: 0 }, PdfInteger { Value: > 0 } first, PdfInteger { Value: > 0 } second, PdfInteger { Value: >= 0 } rest] } ||
            dictionary.Entries.GetValueOrDefault("Contents") is not PdfString contents ||
            second.Value <= first.Value || second.Value > syntax.Length || rest.Value > syntax.Length - second.Value)
            return "The signature does not state a usable byte range.";

        // The dictionary itself has to be inside the range. Otherwise a new dictionary could borrow an old signature.
        const string misplaced = "The signature leaves out content other than its own value.";
        if (container is null || index.LocateDirect(container, syntax) is not { } location ||
            location.Start >= first.Value || location.End < second.Value) return misplaced;
        long length = second.Value - first.Value;
        if (length < 2 || length > 2L * PdfSyntax.MaxStringLength + 2) return misplaced;
        var gap = syntax.ReadBytes(first.Value, (int)length).AsSpan();
        if (gap[0] != '<' || gap[^1] != '>') return misplaced;
        var hex = gap[1..^1];
        if (hex.Length != contents.Bytes.Length * 2) return misplaced;
        var decoded = new byte[contents.Bytes.Length];
        if (Convert.FromHexString(System.Text.Encoding.Latin1.GetString(hex), decoded, out _, out _) != System.Buffers.OperationStatus.Done ||
            !decoded.AsSpan().SequenceEqual(contents.Bytes)) return misplaced;
        (gapStart, gapEnd, end) = (first.Value, second.Value, second.Value + rest.Value);
        return null;
    }

    private PdfCertificationLevel? ReadCertification(PdfDictionary signature, PdfSyntax syntax)
    {
        if (Entry(signature, "Reference") is not PdfArray references) return null;
        foreach (var item in references.Items)
            if (Value(item, syntax) is PdfDictionary reference && Entry(reference, "TransformMethod") is PdfName { Value: "DocMDP" })
                return Entry(reference, "TransformParams") is not PdfDictionary parameters ? PdfCertificationLevel.FormFilling :
                    Entry(parameters, "P") switch
                    {
                        // ISO 32000-1, Table 254.
                        null or PdfNull => PdfCertificationLevel.FormFilling,
                        PdfInteger { Value: >= 1 and <= 3 } level => (PdfCertificationLevel)level.Value,
                        _ => null
                    };
        return null;

        PdfValue? Entry(PdfDictionary dictionary, string key) =>
            dictionary.Entries.GetValueOrDefault(key) is { } value ? Value(value, syntax) : null;
    }
}
