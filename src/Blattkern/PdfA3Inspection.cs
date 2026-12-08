using System.Text;

namespace Blattkern;

/// <summary>Content features incompatible with PDF/A-3b or an attachment update.</summary>
public enum PdfA3FindingKind
{
    UnsupportedAttachment, FontNotEmbedded, DeviceColourNotCovered, ForbiddenFilter, ForbiddenXObject,
    ForbiddenGraphicsState, ForbiddenAction, ForbiddenAnnotation, ForbiddenFormSetting, Encrypted,
}

/// <summary>A finding from inspecting a carrier's existing PDF objects and page operations.</summary>
public sealed record PdfA3Finding(PdfA3FindingKind Kind, string Message);

/// <summary>PDF facts relevant to an incremental PDF/A-3b update, in traversal order.</summary>
public sealed record PdfA3Inspection(string Header, bool HasPdfA3Header,
    IReadOnlyList<PdfA3Finding> Findings);

public sealed partial class PdfDocument
{
    /// <summary>
    /// Inspects the carrier header, existing files, page resources, drawing operations and indexed objects.
    /// The default output intent for a carrier without a reusable profile is RGB.
    /// </summary>
    public PdfA3Inspection InspectPdfA3Carrier(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = new PdfSyntax(input, cancellationToken);
        var objects = new PdfInspectionObjects(index, syntax);
        var start = syntax.ReadSpan(0, (int)Math.Min(16, syntax.Length));
        var version = Encoding.ASCII.GetString(start[..8]);
        int pos = start[8] == 13 && start.Length > 9 && start[9] == 10 ? 10 : 9;
        bool validHeader = index.HeaderVersion < 20 && pos + 5 <= start.Length && start[pos] == '%' &&
            start.Slice(pos + 1, 4).IndexOfAnyInRange((byte)0, (byte)127) < 0;

        var check = new PdfA3ContentInspector(objects);
        var findings = check.InspectContent(check.HandledFilespecOwners());
        if (IsEncrypted)
        {
            findings = [new PdfA3Finding(PdfA3FindingKind.Encrypted, "The PDF is encrypted; PDF/A forbids encryption."), .. findings];
        }
        return new PdfA3Inspection(version, validHeader, findings);
    }
}
