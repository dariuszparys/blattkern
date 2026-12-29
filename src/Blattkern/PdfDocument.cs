using System.Text;

namespace Blattkern;

public sealed class PdfAttachmentHandle
{
    internal PdfAttachmentHandle(object owner, PdfValue reference) => (Owner, Reference) = (owner, reference);
    internal object Owner { get; }
    internal PdfValue Reference { get; }
}

public sealed partial class PdfDocument : IDisposable
{
    private readonly Stream input;
    private readonly bool leaveOpen;
    private readonly bool readOnly;
    private readonly int maximumParsedValues;
    private readonly PdfIndex index;
    private readonly object handleOwner = new();
    private readonly Dictionary<PdfRef, PdfAttachmentHandle> handles = [];
    private IReadOnlyList<PdfAttachment>? attachments;
    private IReadOnlyList<PdfPageAttachments>? pageAttachments;
    private IReadOnlyList<PdfFigureAttachments>? figureAttachments;
    private bool disposed;

    private PdfDocument(Stream input, bool leaveOpen, CancellationToken cancellationToken, PdfOpenOptions? options,
        bool allowEmptyPassword = false)
    {
        this.input = input;
        this.leaveOpen = leaveOpen;
        readOnly = allowEmptyPassword;
        maximumParsedValues = (options ?? PdfOpenOptions.Default).MaximumParsedValues;
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = CreateSyntax(cancellationToken);
        index = new PdfIndex(syntax, cancellationToken, allowEmptyPassword);
    }

    /// <summary>Whether this document was opened from an encrypted PDF after authentication.</summary>
    public bool IsEncrypted => index.Security is not null;

    private PdfSyntax CreateSyntax(CancellationToken cancellationToken) => new(input, maximumParsedValues, cancellationToken);

    // Keep the original open signatures callable by consumers compiled against earlier releases.
    public static PdfDocument Open(string path, CancellationToken cancellationToken) =>
        Open(path, cancellationToken, options: null);

    public static PdfDocument Open(string path, CancellationToken cancellationToken = default, PdfOpenOptions? options = null)
    {
        var stream = File.OpenRead(path);
        try { return new PdfDocument(stream, false, cancellationToken, options); }
        catch { stream.Dispose(); throw; }
    }

    public static PdfDocument Open(ReadOnlyMemory<byte> input, CancellationToken cancellationToken) =>
        Open(input, cancellationToken, options: null);

    public static PdfDocument Open(ReadOnlyMemory<byte> input, CancellationToken cancellationToken = default,
        PdfOpenOptions? options = null) =>
        new(new ReadOnlyPdfMemory(input), false, cancellationToken, options);

    public static PdfDocument OpenReadOnlyWithEmptyPassword(ReadOnlyMemory<byte> input, CancellationToken cancellationToken) =>
        OpenReadOnlyWithEmptyPassword(input, cancellationToken, options: null);

    /// <summary>
    /// Opens a read-only document, authenticating the empty user password when encrypted. The supported
    /// profile uses one classic xref, Standard revision 6, AESV3 for strings and all streams, and permits extraction.
    /// </summary>
    public static PdfDocument OpenReadOnlyWithEmptyPassword(ReadOnlyMemory<byte> input, CancellationToken cancellationToken = default,
        PdfOpenOptions? options = null) =>
        new(new ReadOnlyPdfMemory(input), false, cancellationToken, options, allowEmptyPassword: true);

    public static PdfDocument Open(Stream input, bool leaveOpen, CancellationToken cancellationToken) =>
        Open(input, leaveOpen, cancellationToken, options: null);

    public static PdfDocument Open(Stream input, bool leaveOpen = false, CancellationToken cancellationToken = default,
        PdfOpenOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead || !input.CanSeek)
            throw new ArgumentException("PDF input must support reading and seeking.", nameof(input));
        // Ownership transfers only after a document has been opened successfully.
        return new PdfDocument(input, leaveOpen, cancellationToken, options);
    }

    public IReadOnlyList<PdfAttachment> ListAttachments(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (attachments != null) return attachments;

        using var syntax = CreateSyntax(cancellationToken);
        return attachments = new AttachmentDiscovery(this, syntax, cancellationToken).Read();
    }

    /// <summary>Lists the embedded files in the /AF array of every page, with an empty list for a page without one.
    /// Includes files that ListAttachments omits because only a page refers to them.</summary>
    /// <remarks>A file has the same handle here and in ListAttachments, so match files by handle.
    /// Sources combines all places that refer to the file, including PageAf. A file linked from several pages is
    /// listed on each, and a repeated reference on one page is listed once. Entries on page tree nodes are not
    /// inherited, and links from page content, annotations or structure elements are not read.</remarks>
    public IReadOnlyList<PdfPageAttachments> ListPageAttachments(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (pageAttachments != null) return pageAttachments;

        using var syntax = CreateSyntax(cancellationToken);
        return pageAttachments = new AttachmentDiscovery(this, syntax, cancellationToken).ReadPages();
    }

    /// <summary>Lists the areas of pages, such as charts and tables, that have their own embedded files.
    /// Reads the file attachment annotations and the /AF arrays of all annotations, in page order and then in
    /// the order of the annotations.</summary>
    /// <remarks>A file has the same handle here and in the other listings. Sources combines Annotation with the
    /// places in the document that refer to the file, but leaves out PageAf. Annotations without embedded files are skipped.
    /// Links from page content, images or structure elements are not read.</remarks>
    public IReadOnlyList<PdfFigureAttachments> ListFigureAttachments(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (figureAttachments != null) return figureAttachments;

        using var syntax = CreateSyntax(cancellationToken);
        return figureAttachments = new AttachmentDiscovery(this, syntax, cancellationToken).ReadFigures();
    }

    /// <summary>Lists all document-level file specifications, including direct dictionaries and references
    /// without embedded data. Tree key positions follow stored traversal order even in an unsorted tree.
    /// Payload and media metadata are not resolved during this operation.</summary>
    public IReadOnlyList<PdfAttachment> ListFileSpecifications(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = CreateSyntax(cancellationToken);
        return new AttachmentDiscovery(this, syntax, cancellationToken, specifications: true).Read();
    }

    /// <summary>Reads the Unicode embedded payload when present, then the standard one. Returns null when
    /// the specification has no embedded stream. The returned bytes are owned by the caller.</summary>
    public ReadOnlyMemory<byte>? ReadEmbeddedFile(PdfAttachmentHandle handle, CancellationToken cancellationToken = default)
    {
        ValidateHandle(handle);
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = CreateSyntax(cancellationToken);
        var file = Dictionary(handle.Reference, syntax);
        if (file.Entries.GetValueOrDefault("EF") is not { } entry || Value(entry, syntax) is not PdfDictionary embedded)
            return null;
        var stream = Stream("UF") ?? Stream("F");
        return stream is null ? (ReadOnlyMemory<byte>?)null : PdfStreams.DecodeEmbedded(stream, syntax, r => index.Resolve(r, syntax));

        PdfIndirect? Stream(string key)
        {
            if (embedded.Entries.GetValueOrDefault(key) is not PdfRef reference) return null;
            var target = index.Resolve(reference, syntax);
            return target.StreamOffset.HasValue ? target : null;
        }
    }

    public void CopyAttachmentTo(PdfAttachmentHandle handle, Stream destination, CancellationToken cancellationToken = default)
    {
        ValidateHandle(handle);
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite || IsSource(destination))
            throw new ArgumentException("Destination must be writable and separate from the PDF source.", nameof(destination));
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = CreateSyntax(cancellationToken);
        var target = AttachmentStream(handle, syntax);
        PdfStreams.DecodeEmbedded(target, syntax, r => index.Resolve(r, syntax), destination);
    }

    /// <summary>Returns owned, decoded attachment bytes that remain valid after the document is disposed.</summary>
    public ReadOnlyMemory<byte> ReadAttachment(PdfAttachmentHandle handle, CancellationToken cancellationToken = default)
    {
        ValidateHandle(handle);
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = CreateSyntax(cancellationToken);
        var target = AttachmentStream(handle, syntax);
        return PdfStreams.DecodeEmbedded(target, syntax, r => index.Resolve(r, syntax));
    }

    // Every listing returns the same handle for an indirect Filespec. Each direct dictionary is its own occurrence.
    private PdfAttachmentHandle Handle(PdfValue reference)
    {
        if (reference is not PdfRef key) return new PdfAttachmentHandle(handleOwner, reference);
        if (!handles.TryGetValue(key, out var handle))
            handles.Add(key, handle = new PdfAttachmentHandle(handleOwner, key));
        return handle;
    }

    private void ValidateHandle(PdfAttachmentHandle handle)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(handle);
        if (!ReferenceEquals(handle.Owner, handleOwner))
            throw new ArgumentException("The handle belongs to another document.", nameof(handle));
    }

    private PdfIndirect AttachmentStream(PdfAttachmentHandle handle, PdfSyntax syntax)
    {
        var file = Dictionary(handle.Reference, syntax);
        if (file.Entries.GetValueOrDefault("EF") is not { } embedded)
            throw Malformed("Missing embedded-file dictionary.");
        var streams = Dictionary(embedded, syntax);
        PdfRef? standard = OptionalRef(streams, "F");
        PdfRef? unicode = OptionalRef(streams, "UF");
        if (unicode != null && standard != null && unicode != standard)
            throw Unsupported("Filespec selects different embedded streams for F and UF.");
        var reference = unicode ?? standard ?? throw Malformed("Missing embedded-file stream reference.");
        return index.Resolve(reference, syntax);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        attachments = null;
        pageAttachments = null;
        figureAttachments = null;
        handles.Clear();
        index.Security?.Dispose();
        if (!leaveOpen) input.Dispose();
    }

    private PdfValue Value(PdfValue value, PdfSyntax syntax, Dictionary<int, PdfA3Delimiter>? invalidSpacing = null)
    {
        if (value is not PdfRef reference) return value;
        var obj = index.Resolve(reference, syntax, invalidSpacing);
        if (obj.StreamOffset.HasValue) throw Malformed("Unexpected stream object.");
        return obj.Value;
    }

    private PdfDictionary Dictionary(PdfValue value, PdfSyntax syntax, Dictionary<int, PdfA3Delimiter>? invalidSpacing = null) =>
        Value(value, syntax, invalidSpacing) as PdfDictionary ?? throw Malformed("Expected a PDF dictionary.");

    private string? OptionalName(PdfDictionary dict, string key, PdfSyntax syntax) =>
        dict.Entries.GetValueOrDefault(key) is { } value and not PdfNull
            ? (Value(value, syntax) as PdfName)?.Value ?? throw Malformed($"Invalid /{key} name.")
            : null;

    private PdfString? OptionalString(PdfDictionary dict, string key, PdfSyntax syntax) =>
        dict.Entries.GetValueOrDefault(key) is { } value && value is not PdfNull
            ? Value(value, syntax) as PdfString ?? throw Malformed("Invalid Filespec filename.")
            : null;

    // Descriptions and dates only help a person choose a file. A damaged or oversized one must not hide the file,
    // but an operation that has used up its budget still fails.
    private string? ReadableText(PdfDictionary dict, string key, PdfSyntax syntax)
    {
        if (dict.Entries.GetValueOrDefault(key) is not { } value) return null;
        try { return Value(value, syntax) is PdfString text ? DecodeTextString(text.Bytes) : null; }
        catch (PdfException error) when (error.Code is PdfErrorCode.MalformedPdf or PdfErrorCode.UnsupportedFeature ||
            error.Code is PdfErrorCode.LimitExceeded && !syntax.IsExhausted) { return null; }
    }

    private static PdfRef? OptionalRef(PdfDictionary dict, string key) => dict.Entries.GetValueOrDefault(key) switch
    {
        null or PdfNull => null,
        PdfRef reference => reference,
        _ => throw Malformed("Invalid embedded-file stream reference.")
    };

    private bool IsSource(Stream destination) => ShareStorage(input, destination);

    private static bool ShareStorage(Stream input, Stream destination)
    {
        if (ReferenceEquals(input, destination)) return true;
        if (destination is MemoryStream targetMemory && targetMemory.TryGetBuffer(out var target))
        {
            if (input is ReadOnlyPdfMemory borrowed && borrowed.Overlaps(target.Array!)) return true;
            // Independent expandable streams can share Array.Empty<byte>() until their first write.
            if (input is MemoryStream sourceMemory && sourceMemory.TryGetBuffer(out var source))
                return target.Array is { Length: > 0 } && ReferenceEquals(source.Array, target.Array);
        }
        if (input is FileStream sourceFile && destination is FileStream targetFile && Path.IsPathFullyQualified(sourceFile.Name))
            return string.Equals(sourceFile.Name, targetFile.Name,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        return false;
    }

    private static readonly UnicodeEncoding UnicodeNameEncoding = new(true, false, true);

    private static string? TryDecodeText(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xfe, 0xff]))
        {
            try { return UnicodeNameEncoding.GetString(bytes[2..]); }
            catch (DecoderFallbackException) { return null; }
        }
        foreach (byte value in bytes)
            if (value is < 32 or > 126) return null;
        return Encoding.ASCII.GetString(bytes);
    }

    private static string DecodeName(ReadOnlySpan<byte> bytes) =>
        TryDecodeText(bytes) ?? throw (bytes.StartsWith((ReadOnlySpan<byte>)[0xfe, 0xff])
            ? Malformed("Invalid UTF-16BE filename.")
            : Unsupported("This reader supports printable ASCII and UTF-16BE filenames."));

    private static PdfException Malformed(string message) => new(PdfErrorCode.MalformedPdf, message);
    private static PdfException Unsupported(string message) => new(PdfErrorCode.UnsupportedFeature, message);
}
