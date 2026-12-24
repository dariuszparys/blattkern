using System.Globalization;
using System.Text.Json;
using Blattkern;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

try
{
    CancellationToken token = cancellation.Token;
    return args switch
    {
        ["list", "--json", var path] => ListJson(path, token),
        ["list", var path, "--json"] => ListJson(path, token),
        ["extract", "--index", var index, var path] => ExtractByIndex(path, index, token),
        ["extract", var path, "--index", var index] => ExtractByIndex(path, index, token),
        ["extract", "--index", _] => Usage(),
        ["extract", var path, var name] => ExtractByName(path, name, token),
        ["append", var path, var name, var mediaType, var payload, var output] =>
            Append(path, name, mediaType, payload, output, token),
        _ => Usage()
    };
}
catch (PdfException error)
{
    Console.Error.WriteLine($"{error.Code}: {error.Message}");
    return error.Code switch
    {
        PdfErrorCode.DuplicateAttachment => 3,
        PdfErrorCode.MalformedPdf => 4,
        _ => 5
    };
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine($"InputOutputError: {error.Message}");
    return 1;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return 130;
}

static int Usage()
{
    Console.Error.WriteLine("Usage: Blattkern.Cli list --json <input.pdf>");
    Console.Error.WriteLine("       Blattkern.Cli extract <input.pdf> <attachment-name>");
    Console.Error.WriteLine("       Blattkern.Cli extract --index <zero-based-index> <input.pdf>");
    Console.Error.WriteLine("       Blattkern.Cli append <input.pdf> <attachment-name> <media-type> <payload> <new-output.pdf>");
    return 2;
}

static int ListJson(string path, CancellationToken token)
{
    using var pdf = PdfDocument.Open(path, token);
    var attachments = pdf.ListAttachments(token);
    // Attachments stay listable when the page tree is damaged or exceeds a limit.
    Dictionary<PdfAttachmentHandle, List<int>>? pages = null;
    try
    {
        var linked = pdf.ListPageAttachments(token);
        attachments = [.. attachments, .. PageOnly(linked, attachments)];
        pages = attachments.ToDictionary(file => file.Handle, _ => new List<int>());
        foreach (var page in linked)
            foreach (var file in page.Attachments) pages[file.Handle].Add(page.Number);
    }
    catch (PdfException error)
    {
        Console.Error.WriteLine($"PagesUnavailable: {error.Code}: {error.Message}");
    }
    using var output = Console.OpenStandardOutput();
    using var json = new Utf8JsonWriter(output);
    json.WriteStartArray();
    for (int i = 0; i < attachments.Count; i++)
    {
        token.ThrowIfCancellationRequested();
        var attachment = attachments[i];
        json.WriteStartObject();
        json.WriteNumber("index", i);
        json.WriteString("displayName", attachment.DisplayName);
        json.WriteString("mediaType", attachment.MediaType);
        if (attachment.DeclaredSize is long size) json.WriteNumber("declaredSize", size);
        else json.WriteNull("declaredSize");
        json.WriteString("relationship", attachment.Relationship);
        if (pages is null) json.WriteNull("pages");
        else
        {
            json.WriteStartArray("pages");
            foreach (int number in pages[attachment.Handle]) json.WriteNumberValue(number);
            json.WriteEndArray();
        }
        json.WriteEndObject();
        if (json.BytesPending >= 64 * 1024) json.Flush();
    }
    json.WriteEndArray();
    return 0;
}

// Files that only pages refer to, by first page. They follow the document's attachments, whose indices stay the same.
static IEnumerable<PdfAttachment> PageOnly(IReadOnlyList<PdfPageAttachments> pages, IReadOnlyList<PdfAttachment> attachments)
{
    var known = attachments.Select(file => file.Handle).ToHashSet();
    return pages.SelectMany(page => page.Attachments).Where(file => known.Add(file.Handle));
}

static int ExtractByIndex(string path, string value, CancellationToken token)
{
    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
    {
        Console.Error.WriteLine("InvalidIndex: expected a non-negative integer.");
        return 2;
    }
    using var pdf = PdfDocument.Open(path, token);
    var attachments = pdf.ListAttachments(token);
    if (index >= attachments.Count)
        attachments = [.. attachments, .. PageOnly(pdf.ListPageAttachments(token), attachments)];
    if (index >= attachments.Count)
    {
        Console.Error.WriteLine("AttachmentNotFound: no attachment at this index.");
        return 3;
    }
    return Copy(pdf, attachments[index], token);
}

static int ExtractByName(string path, string name, CancellationToken token)
{
    using var pdf = PdfDocument.Open(path, token);
    var attachments = pdf.ListAttachments(token);
    var matches = Named(attachments);
    if (matches.Count == 0) matches = Named(PageOnly(pdf.ListPageAttachments(token), attachments));
    if (matches.Count == 0)
    {
        Console.Error.WriteLine("AttachmentNotFound: no file has this display name.");
        return 3;
    }
    if (matches.Count > 1)
    {
        Console.Error.WriteLine("AmbiguousAttachment: several files have this display name.");
        return 3;
    }
    return Copy(pdf, matches[0], token);

    List<PdfAttachment> Named(IEnumerable<PdfAttachment> files) =>
        [.. files.Where(file => string.Equals(file.DisplayName, name, StringComparison.Ordinal))];
}

static int Copy(PdfDocument pdf, PdfAttachment attachment, CancellationToken token)
{
    using var output = Console.OpenStandardOutput();
    pdf.CopyAttachmentTo(attachment.Handle, output, token);
    return 0;
}

static int Append(string path, string name, string mediaType, string payload, string output, CancellationToken token)
{
    using var pdf = PdfDocument.Open(path, token);
    using var content = File.OpenRead(payload);
    var request = new PdfAttachmentRequest(name, mediaType, content, content.Length);
    pdf.WriteWithAttachment(request, output, cancellationToken: token);
    return 0;
}
