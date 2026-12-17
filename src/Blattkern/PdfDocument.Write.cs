using System.Buffers;
using System.Text;
using System.Security.Cryptography;

namespace Blattkern;

public sealed partial class PdfDocument
{
    public bool TryCopyCatalogXmpTo(Stream destination, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite || IsSource(destination))
            throw new ArgumentException("XMP destination must be writable and separate from the source.", nameof(destination));
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = CreateSyntax(cancellationToken);
        var catalog = Dictionary(index.Root, syntax);
        if (OptionalRef(catalog, "Metadata") is not { } reference) return false;
        var metadata = index.Resolve(reference, syntax);
        if (metadata.Value is not PdfDictionary header ||
            OptionalName(header, "Type", syntax) != "Metadata" || OptionalName(header, "Subtype", syntax) != "XML")
            throw Malformed("Invalid catalog metadata stream.");
        PdfStreams.CopyDecoded(metadata, syntax, r => index.Resolve(r, syntax), destination);
        return true;
    }

    /// <summary>Writes an incremental update to an empty destination. All caller streams stay open.</summary>
    public void WriteWithAttachment(PdfAttachmentRequest request, Stream destination, PdfWriteOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        EnsureWritable();
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(request.Content);
        if (!request.Content.CanRead || IsSource(request.Content))
            throw new ArgumentException("Attachment content must be readable and separate from the PDF source.", nameof(request));
        if (!destination.CanWrite || IsSource(destination) || ShareStorage(request.Content, destination) ||
            (destination.CanSeek && (destination.Position != 0 || destination.Length != 0)))
            throw new ArgumentException("The whole-PDF destination must be empty, at offset zero, writable and separate from the inputs.", nameof(destination));

        options ??= PdfWriteOptions.Default;
        if (options.ReplacementXmp is { } packet)
        {
            if (packet.IsEmpty) throw new ArgumentException("Expected a complete replacement XMP packet.", nameof(options));
            if (destination is MemoryStream target && target.TryGetBuffer(out var storage) &&
                packet.Span.Overlaps(storage.Array))
                throw new ArgumentException("Destination shares storage with the replacement XMP.", nameof(destination));
        }
        if (options.Conversion is { } conversion && destination is MemoryStream targetMemory &&
            targetMemory.TryGetBuffer(out var targetBuffer) && conversion.FallbackSrgbProfile.Span.Overlaps(targetBuffer.Array))
            throw new ArgumentException("Destination shares storage with the fallback ICC profile.", nameof(destination));
        cancellationToken.ThrowIfCancellationRequested();
        if (options.Conversion?.Metadata is { } metadata)
        {
            if (options.ReplacementXmp is not null || options.IsPdfA3)
                throw new ArgumentException("Generated metadata cannot be combined with replacement XMP or prevalidated PDF/A mode.", nameof(options));
            options = options with { ReplacementXmp = metadata.CreateXmp() };
        }
        ValidateRequest(request, options);
        using var syntax = CreateSyntax(cancellationToken);
        PdfWriteProtection.Check(index, syntax);
        bool archival = options.IsPdfA3 || options.Conversion is not null;
        if (archival && !index.HasPdfA3Header(syntax))
            throw Unsupported("PDF/A-3 requires %PDF-1.0 through %PDF-1.7 immediately followed by one line ending and a comment starting with four binary bytes.");
        if (options.Conversion?.Metadata is not null)
        {
            var catalog = Dictionary(index.Root, syntax);
            if (catalog.Entries.GetValueOrDefault("Metadata") is not (null or PdfNull) ||
                index.Trailer.Entries.GetValueOrDefault("Info") is not (null or PdfNull))
                throw Unsupported("The carrier already has metadata or document information. Supply a complete replacement XMP packet.");
            var inspection = InspectPdfA3Carrier(cancellationToken);
            if (inspection.Findings.Count != 0)
                throw Unsupported(inspection.Findings[0].Message);
        }
        var content = new byte[(int)request.ContentLength];
        byte[]? checksum = options.Conversion is null ? null : new byte[16];
        var objects = PlanAttachment(request, options, content, syntax, checksum);
        if (options.IsPdfA3)
        {
            var invalidSpacing = new Dictionary<int, PdfA3Delimiter>();
            index.CheckPdfA3ObjectSpacing(syntax, invalidSpacing);
            CheckPdfA3ObjectSpacing(invalidSpacing, objects);
        }
        for (int position = 0; position < content.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = request.Content.Read(content, position, Math.Min(64 * 1024, content.Length - position));
            if (count == 0) throw new EndOfStreamException("The attachment ended before its declared length.");
            position += count;
        }
        cancellationToken.ThrowIfCancellationRequested();
        // ISO 32000-1 Table 46 specifies MD5 for the optional embedded-file /CheckSum field.
        if (checksum is not null) MD5.HashData(content, checksum);
        PdfRevisionWriter.Write(index, syntax, objects, destination, options);
    }

    /// <summary>Publishes a new PDF at the destination path. An existing file is never overwritten.</summary>
    public void WriteWithAttachment(PdfAttachmentRequest request, string destination, PdfWriteOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        EnsureWritable();
        ArgumentException.ThrowIfNullOrEmpty(destination);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(destination);
        if (File.Exists(path)) throw new IOException("The PDF destination already exists.");
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".blattkern-{Guid.NewGuid():N}.tmp");
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output) WriteWithAttachment(request, output, options, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            PdfFilePublication.Publish(temporary, path);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private void EnsureWritable()
    {
        if (readOnly) throw new PdfException(PdfErrorCode.ProtectedDocument, "This document was opened for reading only.");
    }

    private void ValidateRequest(PdfAttachmentRequest request, PdfWriteOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(request.ContentLength);
        if (options.Conversion is { } conversion)
        {
            if (options.IsPdfA3 || options.ReplacementXmp is null)
                throw new ArgumentException("Archival conversion requires metadata or replacement XMP and cannot be combined with prevalidated PDF/A mode.", nameof(options));
            if (conversion.FallbackSrgbProfile.Length > PdfStreams.MaxDecodedBytes)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Fallback ICC profile exceeds the stream limit.");
        }
        if (request.Description?.Length > 16_382)
            throw new PdfException(PdfErrorCode.LimitExceeded, "Attachment description exceeds the archival text string limit.");
        if (request.ContentLength > PdfStreams.MaxDecodedBytes || options.ReplacementXmp?.Length > PdfA3Metadata.MaxPacketBytes ||
            input.Length + request.ContentLength + (options.ReplacementXmp?.Length ?? 0) > PdfIndex.MaxPdfBytes)
            throw new PdfException(PdfErrorCode.LimitExceeded, "The attachment, metadata or output exceeds the write limit.");
        ArgumentException.ThrowIfNullOrEmpty(request.FileName);
        if (request.FileName.Length > 1 << 20)
            throw new PdfException(PdfErrorCode.LimitExceeded, "Attachment filename exceeds the PDF string limit.");
        var name = request.FileName.AsSpan();
        while (!name.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(name, out var scalar, out int consumed) != OperationStatus.Done || Rune.IsControl(scalar))
                throw new ArgumentException("Filename contains a control character or invalid Unicode.", nameof(request));
            name = name[consumed..];
        }

        ArgumentException.ThrowIfNullOrEmpty(request.MediaType);
        int slash = request.MediaType.IndexOf('/');
        if (slash < 1 || !IsMediaTypePart(request.MediaType.AsSpan(0, slash)) ||
            !IsMediaTypePart(request.MediaType.AsSpan(slash + 1)))
            throw new ArgumentException("Expected a parameter-free MIME type, such as text/xml.", nameof(request));
        if (request.Relationship is { } relationship &&
            (relationship.Length == 0 || relationship.Any(ch => ch < '!' || ch > '~' || ch == '/')))
            throw new ArgumentException("Expected an associated-file relationship name without a leading slash.", nameof(request));
    }

    private static bool IsMediaTypePart(ReadOnlySpan<char> value)
    {
        if (value.Length is 0 or > 127 || !char.IsAsciiLetterOrDigit(value[0])) return false;
        foreach (char ch in value)
            if (!char.IsAsciiLetterOrDigit(ch) && !"!$&-^_.+".Contains(ch)) return false;
        return true;
    }
}
