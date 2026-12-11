using Blattkern;

/// <summary>A result the reader must never produce for any input bytes.</summary>
internal sealed class FuzzDefect(string stage, string kind, string detail) : Exception($"{stage}: {kind}: {detail}")
{
    /// <summary>Identifies the defect across inputs, without offsets or other input-specific text.</summary>
    internal string Signature { get; } = $"{stage}: {kind}";
}

/// <summary>Counts per stage how often it succeeded or raised each <see cref="PdfErrorCode"/>.</summary>
internal sealed class FuzzTally
{
    internal static readonly string[] Outcomes = ["ok", .. Enum.GetNames<PdfErrorCode>()];
    private readonly long[,] counts = new long[FuzzTarget.Stages.Length, Outcomes.Length];

    internal long Glyphs { get; set; }
    internal long PayloadBytes { get; set; }
    internal long this[int stage, int outcome] => counts[stage, outcome];
    internal void Count(int stage, int outcome) => counts[stage, outcome]++;
}

/// <summary>
/// Runs one input through the public reader operations and the incremental writer's planning.
/// Only a <see cref="PdfException"/> is an acceptable failure.
/// </summary>
internal static class FuzzTarget
{
    internal static readonly string[] Stages =
    [
        "Open", "OpenReadOnlyWithEmptyPassword", "ListAttachments", "ReadAttachment + CopyAttachmentTo",
        "ListFileSpecifications", "ReadEmbeddedFile", "TryCopyCatalogXmpTo", "ReadInformation", "ReadPageEvidence",
        "InspectPdfA3Carrier", "WriteWithAttachment",
    ];

    /// <summary>Four times the documented decoded-byte budget of one operation.</summary>
    internal const long AllocationLimit = 1L << 30;
    private const int FilesPerCase = 8;
    private static readonly byte[] Added = "added by the fuzz run\n"u8.ToArray();

    internal static void Run(byte[] data, bool fromStream, FuzzTally tally)
    {
        PdfDocument? pdf = null;
        int opened = Stage(0, tally, () =>
            pdf = fromStream ? PdfDocument.Open(new MemoryStream(data, writable: false)) : PdfDocument.Open(data));
        if (opened == 1 + (int)PdfErrorCode.ProtectedDocument)
            Stage(1, tally, () => pdf = PdfDocument.OpenReadOnlyWithEmptyPassword(data));
        if (pdf is null) return;

        using (pdf)
        {
            IReadOnlyList<PdfAttachment>? files = null;
            if (Stage(2, tally, () => files = pdf.ListAttachments()) == 0)
                foreach (var file in files!.Take(FilesPerCase))
                    Stage(3, tally, () =>
                    {
                        var payload = pdf.ReadAttachment(file.Handle);
                        using var copy = new MemoryStream();
                        pdf.CopyAttachmentTo(file.Handle, copy);
                        if (!copy.GetBuffer().AsSpan(0, (int)copy.Length).SequenceEqual(payload.Span))
                            throw new FuzzDefect(Stages[3], "different payloads", "ReadAttachment and CopyAttachmentTo disagree");
                        tally.PayloadBytes += payload.Length;
                    });

            IReadOnlyList<PdfAttachment>? specifications = null;
            if (Stage(4, tally, () => specifications = pdf.ListFileSpecifications()) == 0)
                foreach (var file in specifications!.Take(FilesPerCase))
                    Stage(5, tally, () => pdf.ReadEmbeddedFile(file.Handle));

            Stage(6, tally, () => pdf.TryCopyCatalogXmpTo(new MemoryStream()));
            Stage(7, tally, () => pdf.ReadInformation());
            Stage(8, tally, () => tally.Glyphs += pdf.ReadPageEvidence().Sum(page => page.Glyphs.Count));
            Stage(9, tally, () => pdf.InspectPdfA3Carrier());
            Stage(10, tally, () => Append(pdf, data, files));
        }
    }

    /// <summary>
    /// An accepted update must keep the input as its exact prefix. When the input's attachments were listable,
    /// the result must list them plus the new one and return its bytes.
    /// </summary>
    private static void Append(PdfDocument pdf, byte[] data, IReadOnlyList<PdfAttachment>? files)
    {
        using var output = new MemoryStream();
        pdf.WriteWithAttachment(new PdfAttachmentRequest("fuzz-added.txt", "text/plain", new MemoryStream(Added), Added.Length), output);
        byte[] written = output.ToArray();
        if (written.Length <= data.Length || !written.AsSpan(0, data.Length).SequenceEqual(data))
            throw new FuzzDefect(Stages[10], "changed input bytes", "the output does not start with the unchanged input");
        if (files is null) return;
        try
        {
            using var reopened = PdfDocument.Open(written);
            var after = reopened.ListAttachments();
            var added = after.Where(file => file.DisplayName == "fuzz-added.txt").ToList();
            if (after.Count != files.Count + 1 || added.Count != 1 || !reopened.ReadAttachment(added[0].Handle).Span.SequenceEqual(Added))
                throw new FuzzDefect(Stages[10], "lost attachment", $"{files.Count} attachments before, {after.Count} after");
        }
        catch (PdfException error)
        {
            throw new FuzzDefect(Stages[10], "unreadable output", $"{error.Code}: {error.Message}");
        }
    }

    private static int Stage(int stage, FuzzTally tally, Action operation)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        int outcome = 0;
        try { operation(); }
        catch (PdfException error) { outcome = 1 + (int)error.Code; }
        catch (FuzzDefect) { throw; }
        catch (Exception error)
        {
            throw new FuzzDefect(Stages[stage], $"{error.GetType().Name} in {Origin(error)}", error.Message);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        if (allocated > AllocationLimit)
            throw new FuzzDefect(Stages[stage], "allocation above the documented budget", $"{allocated} bytes");
        tally.Count(stage, outcome);
        return outcome;
    }

    /// <summary>The innermost library method on the stack, without line numbers.</summary>
    private static string Origin(Exception error)
    {
        foreach (string line in (error.StackTrace ?? "").Split('\n'))
        {
            int start = line.IndexOf("Blattkern.", StringComparison.Ordinal);
            if (start < 0) continue;
            int end = line.IndexOf('(', start);
            return line[start..(end < 0 ? line.Length : end)].Trim();
        }
        return "the runtime";
    }
}
