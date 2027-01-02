using System.Buffers;
using System.Text;
using System.Security.Cryptography;

namespace Blattkern;

public sealed partial class PdfDocument
{
    private const long MaxAddedContentBytes = 256L << 20;

    private sealed record AttachmentPayload(PdfAttachmentRequest Request, byte[] Content, byte[]? Checksum);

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
        CancellationToken cancellationToken = default) =>
        WriteAttachments([request], destination, options, cancellationToken, nameof(request));

    /// <summary>Writes a set of files in one incremental update to an empty destination. All caller streams stay open.</summary>
    /// <remarks>Every request is checked before any content is read. Each needs its own content stream. The files can
    /// contain up to 64 MiB each and 256 MiB together. A filename that repeats within the set or matches an existing
    /// name-tree key raises <see cref="PdfErrorCode.DuplicateAttachment"/>.</remarks>
    public void WriteWithAttachments(IReadOnlyList<PdfAttachmentRequest> requests, Stream destination, PdfWriteOptions? options = null,
        CancellationToken cancellationToken = default) =>
        WriteAttachments(requests, destination, options, cancellationToken, nameof(requests));

    private void WriteAttachments(IReadOnlyList<PdfAttachmentRequest> requests, Stream destination, PdfWriteOptions? options,
        CancellationToken cancellationToken, string parameter)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        EnsureWritable();
        ArgumentNullException.ThrowIfNull(requests, parameter);
        ArgumentNullException.ThrowIfNull(destination);
        var batch = requests.ToArray();
        if (batch.Length == 0) throw new ArgumentException("Expected at least one attachment.", parameter);
        var contents = new HashSet<Stream>(ReferenceEqualityComparer.Instance);
        foreach (var request in batch)
        {
            ArgumentNullException.ThrowIfNull(request, parameter);
            ArgumentNullException.ThrowIfNull(request.Content);
            if (!request.Content.CanRead || IsSource(request.Content))
                throw new ArgumentException("Attachment content must be readable and separate from the PDF source.", parameter);
            if (!contents.Add(request.Content))
                throw new ArgumentException("Each attachment requires its own content stream.", parameter);
        }
        if (!destination.CanWrite || IsSource(destination) || contents.Any(content => ShareStorage(content, destination)) ||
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
        ValidateRequests(batch, options, parameter, cancellationToken);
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
            // Only the actual conversion plan knows which page objects the links will replace.
            // ConvertCarrier checks the delimiters of every definition that survives the update.
            var inspection = InspectPdfA3Carrier(syntax, checkSpacing: false);
            if (inspection.Findings.Count != 0)
                throw Unsupported(inspection.Findings[0].Message);
        }
        var payloads = batch.Select(request => new AttachmentPayload(request, new byte[(int)request.ContentLength],
            options.Conversion is null ? null : new byte[Md5Checksum.Size])).ToArray();
        // The content and checksum buffers have their final lengths before any input is read.
        var objects = PlanAttachments(payloads, options, syntax, parameter);
        if (options.IsPdfA3)
        {
            var invalidSpacing = new Dictionary<int, PdfA3Delimiter>();
            index.CheckPdfA3ObjectSpacing(syntax, invalidSpacing);
            CheckPdfA3ObjectSpacing(invalidSpacing, objects);
        }
        PdfRevisionWriter.Write(index, syntax, objects, destination, options, () => ReadAttachments(payloads, cancellationToken));
    }

    private static void ReadAttachments(AttachmentPayload[] payloads, CancellationToken cancellationToken)
    {
        foreach (var (request, content, checksum) in payloads)
        {
            for (int position = 0; position < content.Length;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = request.Content.Read(content, position, Math.Min(64 * 1024, content.Length - position));
                if (count == 0) throw new EndOfStreamException("The attachment ended before its declared length.");
                position += count;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (checksum is null) continue;
            // ISO 32000-1 Table 46 specifies MD5 for the optional embedded-file /CheckSum field.
            if (OperatingSystem.IsBrowser()) Md5Checksum.Compute(content, checksum);
            else MD5.HashData(content, checksum);
        }
    }

    /// <summary>Publishes a new PDF at the destination path. An existing file is never overwritten.</summary>
    public void WriteWithAttachment(PdfAttachmentRequest request, string destination, PdfWriteOptions? options = null,
        CancellationToken cancellationToken = default) =>
        PublishAttachments([request], destination, options, cancellationToken, nameof(request));

    /// <summary>Publishes a new PDF with a set of files added in one incremental update. An existing file is never
    /// overwritten, and a failed or cancelled update publishes nothing.</summary>
    /// <remarks>Every request is checked before any content is read. Each needs its own content stream. The files can
    /// contain up to 64 MiB each and 256 MiB together. A filename that repeats within the set or matches an existing
    /// name-tree key raises <see cref="PdfErrorCode.DuplicateAttachment"/>.</remarks>
    public void WriteWithAttachments(IReadOnlyList<PdfAttachmentRequest> requests, string destination, PdfWriteOptions? options = null,
        CancellationToken cancellationToken = default) =>
        PublishAttachments(requests, destination, options, cancellationToken, nameof(requests));

    private void PublishAttachments(IReadOnlyList<PdfAttachmentRequest> requests, string destination, PdfWriteOptions? options,
        CancellationToken cancellationToken, string parameter)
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
            using (output) WriteAttachments(requests, output, options, cancellationToken, parameter);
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

    private void ValidateRequests(PdfAttachmentRequest[] requests, PdfWriteOptions options, string parameter,
        CancellationToken cancellationToken)
    {
        if (options.Conversion is { } conversion)
        {
            if (options.IsPdfA3 || options.ReplacementXmp is null)
                throw new ArgumentException("Archival conversion requires metadata or replacement XMP and cannot be combined with prevalidated PDF/A mode.", nameof(options));
            if (conversion.FallbackSrgbProfile.Length > PdfStreams.MaxDecodedBytes)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Fallback ICC profile exceeds the stream limit.");
        }
        long total = 0;
        int remainingLinks = AttachmentDiscovery.MaxVisits;
        var titles = new Dictionary<(int, PdfPageBounds), string?>();
        for (int i = 0; i < requests.Length; i++)
        {
            var request = requests[i];
            ValidateRequest(request, parameter);
            total += request.ContentLength;
            if (total > MaxAddedContentBytes)
                throw new PdfException(PdfErrorCode.LimitExceeded, "The attachments exceed the combined size limit of 256 MiB.");

            // IReadOnlyList can wrap a mutable list. Source stream callbacks must not change the
            // selection between validation and writing. Snapshot each distinct link just once.
            ArgumentNullException.ThrowIfNull(request.PageNumbers, parameter);
            ArgumentNullException.ThrowIfNull(request.Figures, parameter);
            if (request.PageNumbers is int[] { Length: 0 } && request.Figures is PdfFigure[] { Length: 0 }) continue;
            var seen = new HashSet<int>();
            var pages = new List<int>();
            foreach (int number in request.PageNumbers) LinkPage(number);
            var figures = new List<PdfFigure>();
            var distinct = new HashSet<PdfFigure>();
            foreach (var requested in request.Figures)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var figure = CheckFigure(request, requested, parameter);
                if (!distinct.Add(figure)) continue;
                ChargeLink();
                if (!titles.TryAdd((figure.PageNumber, figure.Bounds), figure.Title) &&
                    titles[(figure.PageNumber, figure.Bounds)] != figure.Title)
                    throw new ArgumentException($"The file \"{request.FileName}\" gives a figure on page {figure.PageNumber} a second title.", parameter);
                LinkPage(figure.PageNumber);
                figures.Add(figure);
            }
            if (pages.Count > 0 && request.Relationship is null)
                throw new ArgumentException("A file linked to a page requires a relationship.", parameter);
            requests[i] = request with { PageNumbers = pages, Figures = figures };

            void LinkPage(int number)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (number < 1) throw PageOutOfRange(request, number, "Page numbers start at 1.", parameter);
                if (!seen.Add(number)) return;
                ChargeLink();
                pages.Add(number);
            }
        }

        void ChargeLink()
        {
            if (--remainingLinks < 0)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Attachment discovery exceeds the traversal limit.");
        }

        if (options.ReplacementXmp?.Length > PdfA3Metadata.MaxPacketBytes ||
            input.Length + total + (options.ReplacementXmp?.Length ?? 0) > PdfIndex.MaxPdfBytes)
            throw new PdfException(PdfErrorCode.LimitExceeded, "The metadata or output exceeds the write limit.");
    }

    private static void ValidateRequest(PdfAttachmentRequest request, string parameter)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(request.ContentLength);
        if (request.ContentLength > PdfStreams.MaxDecodedBytes)
            throw new PdfException(PdfErrorCode.LimitExceeded, "The attachment exceeds the size limit of 64 MiB.");
        if (request.Description?.Length > 16_382)
            throw new PdfException(PdfErrorCode.LimitExceeded, "Attachment description exceeds the archival text string limit.");
        ArgumentException.ThrowIfNullOrEmpty(request.FileName);
        if (request.FileName.Length > 1 << 20)
            throw new PdfException(PdfErrorCode.LimitExceeded, "Attachment filename exceeds the PDF string limit.");
        var name = request.FileName.AsSpan();
        while (!name.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(name, out var scalar, out int consumed) != OperationStatus.Done || Rune.IsControl(scalar))
                throw new ArgumentException("Filename contains a control character or invalid Unicode.", parameter);
            name = name[consumed..];
        }

        ArgumentException.ThrowIfNullOrEmpty(request.MediaType);
        int slash = request.MediaType.IndexOf('/');
        if (slash < 1 || !IsMediaTypePart(request.MediaType.AsSpan(0, slash)) ||
            !IsMediaTypePart(request.MediaType.AsSpan(slash + 1)))
            throw new ArgumentException("Expected a parameter-free MIME type, such as text/xml.", parameter);
        if (request.Relationship is { } relationship &&
            (relationship.Length == 0 || relationship.Any(ch => ch < '!' || ch > '~' || ch == '/')))
            throw new ArgumentException("Expected an associated-file relationship name without a leading slash.", parameter);
    }

    private static ArgumentOutOfRangeException PageOutOfRange(PdfAttachmentRequest request, int number, string reason, string parameter) =>
        new(parameter, number, $"The file \"{request.FileName}\" is linked to a page that does not exist. {reason}");

    private static ArgumentOutOfRangeException FigureOutOfRange(PdfAttachmentRequest request, PdfFigure figure, string reason, string parameter) =>
        new(parameter, figure.Bounds, FormattableString.Invariant(
            $"The file \"{request.FileName}\" is linked to an invalid area of page {figure.PageNumber}. {reason}"));

    /// <summary>Returns the figure with the coordinates that the PDF will contain, apart from the page's own offset.</summary>
    private static PdfFigure CheckFigure(PdfAttachmentRequest request, PdfFigure? figure, string parameter)
    {
        ArgumentNullException.ThrowIfNull(figure, parameter);
        if (figure.Title is { } title)
        {
            if (string.IsNullOrWhiteSpace(title))
                throw new ArgumentException("A figure title cannot be blank. Use null for a figure without a title.", parameter);
            if (title.Length > 16_382)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Figure title exceeds the archival text string limit.");
            try { _ = UnicodeNameEncoding.GetByteCount(title); }
            catch (EncoderFallbackException error) { throw new ArgumentException("A figure title contains invalid Unicode.", parameter, error); }
        }
        var (left, bottom, right, top) = figure.Bounds;
        if (!double.IsFinite(left) || !double.IsFinite(bottom) || !double.IsFinite(right) || !double.IsFinite(top))
            throw FigureOutOfRange(request, figure, "Its coordinates must be finite.", parameter);
        var bounds = new PdfPageBounds(Round(left), Round(bottom), Round(right), Round(top));
        return bounds.Left < bounds.Right && bounds.Bottom < bounds.Top ? figure with { Bounds = bounds }
            : throw FigureOutOfRange(request, figure, "Its right and top edges must lie beyond its left and bottom edges.", parameter);
    }

    // Adding zero turns a negative zero into a positive one.
    private static double Round(double value) => PdfRounding.Round(value, 6) + 0.0;

    private static bool IsMediaTypePart(ReadOnlySpan<char> value)
    {
        if (value.Length is 0 or > 127 || !char.IsAsciiLetterOrDigit(value[0])) return false;
        foreach (char ch in value)
            if (!char.IsAsciiLetterOrDigit(ch) && !"!$&-^_.+".Contains(ch)) return false;
        return true;
    }
}
