using System.Text;

namespace Blattkern;

public sealed record PdfAttachment(PdfAttachmentHandle Handle, string DisplayName);

public sealed class PdfAttachmentHandle
{
    internal PdfAttachmentHandle(object owner, PdfRef reference) => (Owner, Reference) = (owner, reference);
    internal object Owner { get; }
    internal PdfRef Reference { get; }
}

public sealed class PdfDocument : IDisposable
{
    private const int MaxAttachmentBytes = 64 * 1024 * 1024;
    private readonly Stream input;
    private readonly bool leaveOpen;
    private readonly ClassicIndex index;
    private readonly object handleOwner = new();
    private IReadOnlyList<PdfAttachment>? attachments;
    private bool disposed;

    private PdfDocument(Stream input, bool leaveOpen, CancellationToken cancellationToken)
    {
        this.input = input;
        this.leaveOpen = leaveOpen;
        cancellationToken.ThrowIfCancellationRequested();
        index = new ClassicIndex(new PdfSyntax(input, cancellationToken), cancellationToken);
    }

    public static PdfDocument Open(string path, CancellationToken cancellationToken = default)
    {
        var stream = File.OpenRead(path);
        try { return new PdfDocument(stream, false, cancellationToken); }
        catch { stream.Dispose(); throw; }
    }

    public static PdfDocument Open(ReadOnlyMemory<byte> input, CancellationToken cancellationToken = default) =>
        new(new ReadOnlyPdfMemory(input), false, cancellationToken);

    public static PdfDocument Open(Stream input, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead || !input.CanSeek)
            throw new ArgumentException("PDF input must support reading and seeking.", nameof(input));
        // Ownership transfers only after a document has been opened successfully.
        return new PdfDocument(input, leaveOpen, cancellationToken);
    }

    public IReadOnlyList<PdfAttachment> ListAttachments(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (attachments != null) return attachments;

        var syntax = new PdfSyntax(input, cancellationToken);
        var catalog = Dictionary(index.Root, syntax);
        if (catalog.Entries.GetValueOrDefault("Type") is not PdfName { Value: "Catalog" })
            throw Malformed("Invalid catalog type.");
        if (catalog.Entries.GetValueOrDefault("AF") is not (null or PdfNull or PdfArray { Items.Count: 0 }))
            throw Unsupported("Catalog associated files are unsupported in the classic-reader slice.");
        if (catalog.Entries.GetValueOrDefault("Names") is not { } names || names is PdfNull)
            return attachments = Array.Empty<PdfAttachment>();
        var namesDict = Dictionary(names, syntax);
        if (namesDict.Entries.GetValueOrDefault("EmbeddedFiles") is not { } tree || tree is PdfNull)
            return attachments = Array.Empty<PdfAttachment>();
        var leaf = Dictionary(tree, syntax);
        if (leaf.Entries.GetValueOrDefault("Kids") is not (null or PdfNull))
            throw Unsupported("Nested EmbeddedFiles name trees are unsupported in the classic-reader slice.");
        if (leaf.Entries.GetValueOrDefault("Names") is not { } pairs ||
            Value(pairs, syntax) is not PdfArray array || array.Items.Count % 2 != 0)
            throw Malformed("Invalid EmbeddedFiles name-tree leaf.");

        List<PdfAttachment> found = [];
        HashSet<PdfRef> visited = [];
        byte[]? previous = null;
        for (int i = 0; i < array.Items.Count; i += 2)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (array.Items[i] is not PdfString key || array.Items[i + 1] is not PdfRef fileSpec)
                throw Malformed("Invalid EmbeddedFiles name-tree entry.");
            if (previous != null && previous.AsSpan().SequenceCompareTo(key.Bytes) >= 0)
                throw Malformed("EmbeddedFiles name-tree keys must be distinct and ordered.");
            previous = key.Bytes;
            if (!visited.Add(fileSpec)) continue;
            var file = Dictionary(fileSpec, syntax);
            if (file.Entries.GetValueOrDefault("EF") is null or PdfNull) continue;
            var name = OptionalString(file, "UF", syntax) ?? OptionalString(file, "F", syntax) ?? key;
            found.Add(new PdfAttachment(new PdfAttachmentHandle(handleOwner, fileSpec), DecodeName(name.Bytes)));
        }
        return attachments = found.AsReadOnly();
    }

    public void CopyAttachmentTo(PdfAttachmentHandle handle, Stream destination, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(destination);
        if (!ReferenceEquals(handle.Owner, handleOwner))
            throw new ArgumentException("The handle belongs to another document.", nameof(handle));
        if (!destination.CanWrite || IsSource(destination))
            throw new ArgumentException("Destination must be writable and separate from the PDF source.", nameof(destination));
        cancellationToken.ThrowIfCancellationRequested();
        var syntax = new PdfSyntax(input, cancellationToken);
        var file = Dictionary(handle.Reference, syntax);
        if (file.Entries.GetValueOrDefault("EF") is not { } embedded)
            throw Malformed("Missing embedded-file dictionary.");
        var streams = Dictionary(embedded, syntax);
        PdfRef? standard = OptionalRef(streams, "F");
        PdfRef? unicode = OptionalRef(streams, "UF");
        if (unicode != null && standard != null && unicode != standard)
            throw Unsupported("Filespec selects different embedded streams for F and UF.");
        var target = index.Resolve(unicode ?? standard ?? throw Malformed("Missing embedded-file stream reference."), syntax);
        if (target.StreamOffset is not long offset || target.Value is not PdfDictionary dict)
            throw Malformed("Embedded-file reference does not identify a stream.");
        if (dict.Entries.GetValueOrDefault("F") is not (null or PdfNull))
            throw Unsupported("External stream data is unsupported.");
        if (dict.Entries.GetValueOrDefault("Filter") is not (null or PdfNull))
            throw Unsupported("Filtered embedded streams are unsupported in the classic-reader slice.");
        if (dict.Entries.GetValueOrDefault("Length") is not { } lengthValue ||
            Value(lengthValue, syntax) is not PdfInteger length || length.Value < 0)
            throw Malformed("Invalid embedded-file stream length.");
        if (length.Value > MaxAttachmentBytes)
            throw new PdfException(PdfErrorCode.LimitExceeded, "Embedded file exceeds the extraction size limit.");
        syntax.VerifyStreamEnd(offset, length.Value);
        syntax.CopyBytesTo(offset, length.Value, destination, cancellationToken);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        attachments = null;
        if (!leaveOpen) input.Dispose();
    }

    private PdfValue Value(PdfValue value, PdfSyntax syntax)
    {
        if (value is not PdfRef reference) return value;
        var obj = index.Resolve(reference, syntax);
        if (obj.StreamOffset.HasValue) throw Malformed("Unexpected stream object.");
        return obj.Value;
    }

    private PdfDictionary Dictionary(PdfValue value, PdfSyntax syntax) =>
        Value(value, syntax) as PdfDictionary ?? throw Malformed("Expected a PDF dictionary.");

    private PdfString? OptionalString(PdfDictionary dict, string key, PdfSyntax syntax) =>
        dict.Entries.GetValueOrDefault(key) is { } value && value is not PdfNull
            ? Value(value, syntax) as PdfString ?? throw Malformed("Invalid Filespec filename.")
            : null;

    private static PdfRef? OptionalRef(PdfDictionary dict, string key) => dict.Entries.GetValueOrDefault(key) switch
    {
        null or PdfNull => null,
        PdfRef reference => reference,
        _ => throw Malformed("Invalid embedded-file stream reference.")
    };

    private bool IsSource(Stream destination)
    {
        if (ReferenceEquals(input, destination)) return true;
        if (destination is MemoryStream targetMemory && targetMemory.TryGetBuffer(out var target))
        {
            if (input is ReadOnlyPdfMemory borrowed && borrowed.Overlaps(target.Array!)) return true;
            if (input is MemoryStream sourceMemory && sourceMemory.TryGetBuffer(out var source))
                return ReferenceEquals(source.Array, target.Array);
        }
        if (input is FileStream sourceFile && destination is FileStream targetFile && Path.IsPathFullyQualified(sourceFile.Name))
            return string.Equals(sourceFile.Name, targetFile.Name,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        return false;
    }

    private static string DecodeName(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xfe, 0xff]))
        {
            try { return new UnicodeEncoding(true, false, true).GetString(bytes[2..]); }
            catch (DecoderFallbackException) { throw Malformed("Invalid UTF-16BE filename."); }
        }
        foreach (byte value in bytes)
            if (value is < 32 or > 126) throw Unsupported("This reader supports printable ASCII and UTF-16BE filenames.");
        return Encoding.ASCII.GetString(bytes);
    }

    private static PdfException Malformed(string message) => new(PdfErrorCode.MalformedPdf, message);
    private static PdfException Unsupported(string message) => new(PdfErrorCode.UnsupportedFeature, message);
}
