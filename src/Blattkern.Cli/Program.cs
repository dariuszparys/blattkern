using Blattkern;

if (args is not ["extract", var inputPath, var fileName])
{
    Console.Error.WriteLine("Usage: Blattkern.Cli extract <input.pdf> <attachment-name>");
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
    using var pdf = PdfDocument.Open(inputPath, cancellation.Token);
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
    return error.Code == PdfErrorCode.MalformedPdf ? 4 : 5;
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
