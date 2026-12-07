using Blattkern;

if (args is not ["extract", _, _] and not ["append", _, _, _, _, _])
{
    Console.Error.WriteLine("Usage: Blattkern.Cli extract <input.pdf> <attachment-name>");
    Console.Error.WriteLine("       Blattkern.Cli append <input.pdf> <attachment-name> <media-type> <payload> <new-output.pdf>");
    return 2;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

try
{
    using var pdf = PdfDocument.Open(args[1], cancellation.Token);
    string fileName = args[2];
    if (args[0] == "append")
    {
        using var content = File.OpenRead(args[4]);
        var request = new PdfAttachmentRequest(fileName, args[3], content, content.Length);
        pdf.WriteWithAttachment(request, args[5], cancellationToken: cancellation.Token);
        return 0;
    }
    PdfAttachment? selected = null;
    foreach (var attachment in pdf.ListAttachments(cancellation.Token))
    {
        if (!string.Equals(attachment.DisplayName, fileName, StringComparison.Ordinal))
            continue;
        if (selected is not null)
        {
            Console.Error.WriteLine("AmbiguousAttachment: several files have this display name.");
            return 3;
        }
        selected = attachment;
    }

    if (selected is null)
    {
        Console.Error.WriteLine("AttachmentNotFound: no file has this display name.");
        return 3;
    }

    using var output = Console.OpenStandardOutput();
    pdf.CopyAttachmentTo(selected.Handle, output, cancellation.Token);
    return 0;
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
