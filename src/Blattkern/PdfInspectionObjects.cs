namespace Blattkern;

// All lookups and stream decodes in one inspection share the same operation budget.
internal sealed class PdfInspectionObjects(PdfIndex index, PdfSyntax syntax, Dictionary<int, PdfA3Delimiter>? invalidSpacing = null)
{
    internal PdfRef Root => index.Root;
    internal PdfSyntax Syntax => syntax;
    internal IEnumerable<PdfRef> LiveReferences() => index.LiveReferences();
    internal PdfIndirect Indirect(PdfRef reference) => index.Resolve(reference, syntax);
    internal List<PdfValue> EmbeddedFileEntries { get; } = [];

    internal PdfIndirect InspectObject(PdfRef reference)
    {
        var obj = index.Resolve(reference, syntax, invalidSpacing);
        // Conversion supplies missing relationships even on standalone Filespecs. Remember
        // just /EF for stream normalization, without rereading the file's other metadata.
        if (invalidSpacing is not null && obj.StreamOffset is null && obj.Value is PdfDictionary dictionary &&
            dictionary.Entries.GetValueOrDefault("EF") is { } files and not PdfNull)
        {
            if (dictionary.Entries.GetValueOrDefault("AFRelationship") is null or PdfNull)
                invalidSpacing.Remove(reference.Number);
            EmbeddedFileEntries.Add(files);
        }
        return obj;
    }

    internal PdfValue? Resolve(PdfValue? value) =>
        value is PdfRef reference ? Indirect(reference).Value : value;

    internal PdfIndirect? Stream(PdfValue? value) =>
        value is PdfRef reference && Indirect(reference) is { StreamOffset: not null } stream ? stream : null;

    internal PdfDictionary? Dictionary(PdfValue? value) => Resolve(value) as PdfDictionary;
    internal T? Get<T>(PdfDictionary? dictionary, string key) where T : PdfValue =>
        Resolve(dictionary?.Entries.GetValueOrDefault(key)) as T;
    internal string? Name(PdfDictionary? dictionary, string key) => Get<PdfName>(dictionary, key)?.Value;
    internal ReadOnlyMemory<byte> Decode(PdfIndirect stream) => PdfStreams.DecodeEmbedded(stream, syntax, Indirect);

    // Page streams are concatenated before parsing. Operands can continue in the next stream.
    internal ReadOnlyMemory<byte> DecodeContents(PdfArray array, Func<PdfIndirect, bool>? skip = null,
        List<PdfWidthCorrection.Part>? parts = null)
    {
        using var joined = new MemoryStream();
        foreach (var entry in array.Items)
        {
            syntax.Cancellation.ThrowIfCancellationRequested();
            if (Stream(entry) is not { } part)
            {
                if (skip is not null) continue;
                throw new PdfException(PdfErrorCode.MalformedPdf, "Page Contents array contains a non-stream.");
            }
            if (skip?.Invoke(part) == true) continue;
            var data = Decode(part);
            if (joined.Length + data.Length + 1 > PdfStreams.MaxDecodedBytes)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Combined page contents exceed the size limit.");
            parts?.Add(new(part.Reference, (int)joined.Length, data.Length, PdfWidthCorrection.IsContent(part)));
            joined.Write(data.Span);
            joined.WriteByte((byte)'\n');
        }
        return joined.GetBuffer().AsMemory(0, (int)joined.Length);
    }
}
