using System.Text;

namespace Blattkern;

/// <summary>Content features incompatible with PDF/A-3b or an attachment update.</summary>
public enum PdfA3FindingKind
{
    UnsupportedAttachment, FontNotEmbedded, DeviceColourNotCovered, ForbiddenFilter, ForbiddenXObject,
    ForbiddenGraphicsState, ForbiddenAction, ForbiddenAnnotation, ForbiddenFormSetting, Encrypted,

    /// <summary>
    /// A revision has a certification signature, a document timestamp or a signed signature field, or its signature
    /// status cannot be established. The writer refuses such a carrier with <see cref="PdfErrorCode.ProtectedDocument"/>.
    /// </summary>
    DigitallySigned,
}

/// <summary>A finding from inspecting a carrier's existing PDF objects and page operations.</summary>
public sealed record PdfA3Finding(PdfA3FindingKind Kind, string Message);

/// <summary>PDF facts relevant to an incremental PDF/A-3b update, in traversal order.</summary>
public sealed record PdfA3Inspection(string Header, bool HasPdfA3Header,
    IReadOnlyList<PdfA3Finding> Findings);

public sealed partial class PdfDocument
{
    private const string SignedMessage =
        "The PDF is signed, certified or timestamped, or its signature status cannot be established, so an update would alter a protected document: ";

    /// <summary>
    /// Inspects the carrier header, existing files, page resources, drawing operations and indexed objects.
    /// The default output intent for a carrier without a reusable profile is RGB.
    /// </summary>
    public PdfA3Inspection InspectPdfA3Carrier(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = CreateSyntax(cancellationToken);
        var objects = new PdfInspectionObjects(index, syntax);
        var start = syntax.ReadSpan(0, (int)Math.Min(16, syntax.Length));
        var version = Encoding.ASCII.GetString(start[..8]);
        int pos = start[8] == 13 && start.Length > 9 && start[9] == 10 ? 10 : 9;
        bool validHeader = index.HeaderVersion < 20 && pos + 5 <= start.Length && start[pos] == '%' &&
            start.Slice(pos + 1, 4).IndexOfAnyInRange((byte)0, (byte)127) < 0;

        var protection = new List<PdfA3Finding>();
        if (IsEncrypted)
            protection.Add(new PdfA3Finding(PdfA3FindingKind.Encrypted, "The PDF is encrypted; PDF/A forbids encryption."));
        var fieldsWithAdditionalActions = new HashSet<PdfRef?>();
        if (PdfWriteProtection.FindSignature(index, syntax, fieldsWithAdditionalActions) is { } reason)
            protection.Add(new PdfA3Finding(PdfA3FindingKind.DigitallySigned, SignedMessage + reason));

        var check = new PdfA3ContentInspector(objects);
        var findings = check.InspectContent(check.HandledFilespecOwners(), fieldsWithAdditionalActions);
        return new PdfA3Inspection(version, validHeader, protection.Count == 0 ? findings : [.. protection, .. findings]);
    }
}
