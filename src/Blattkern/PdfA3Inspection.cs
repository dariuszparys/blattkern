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
/// <param name="Header">The original eight-byte version header.</param>
/// <param name="HasPdfA3Header">True for PDF 1.0 through 1.7 immediately followed by an EOL and the required binary comment.</param>
/// <param name="Findings">Existing content and protection issues. Check the header flag separately.</param>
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
    /// <exception cref="PdfException">The carrier cannot be inspected or an indirect object would
    /// retain incompatible delimiters after conversion (<see cref="PdfErrorCode.UnsupportedFeature"/>).</exception>
    public PdfA3Inspection InspectPdfA3Carrier(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = CreateSyntax(cancellationToken);
        return InspectPdfA3Carrier(syntax, checkSpacing: true);
    }

    private PdfA3Inspection InspectPdfA3Carrier(PdfSyntax syntax, bool checkSpacing)
    {
        var version = Encoding.ASCII.GetString(syntax.ReadSpan(0, 8));
        bool validHeader = index.HasPdfA3Header(syntax);

        var protection = new List<PdfA3Finding>();
        if (IsEncrypted)
            protection.Add(new PdfA3Finding(PdfA3FindingKind.Encrypted, "The PDF is encrypted; PDF/A forbids encryption."));
        var fieldsWithAdditionalActions = new HashSet<PdfRef?>();
        if (PdfWriteProtection.FindSignature(index, syntax, fieldsWithAdditionalActions) is { } reason)
            protection.Add(new PdfA3Finding(PdfA3FindingKind.DigitallySigned, SignedMessage + reason));

        // Keep header and protection diagnostics on ineligible carriers. Measure spacing only
        // while walking the effective index, never while checking historical signatures.
        Dictionary<int, PdfA3Delimiter>? invalidSpacing = checkSpacing && validHeader && protection.Count == 0 ? [] : null;
        var objects = new PdfInspectionObjects(index, syntax, invalidSpacing);
        var check = new PdfA3ContentInspector(objects);
        var findings = check.InspectContent(check.HandledFilespecOwners(), fieldsWithAdditionalActions);
        invalidSpacing?.Remove(index.Root.Number);
        foreach (int number in check.PagesToRevise) invalidSpacing?.Remove(number);
        if (invalidSpacing is { Count: > 0 })
        {
            var plan = new AttachmentPlan(this, syntax);
            CheckPdfA3ObjectSpacing(invalidSpacing, plan.ExistingFileRevisions(objects.EmbeddedFileEntries));
        }
        return new PdfA3Inspection(version, validHeader, protection.Count == 0 ? findings : [.. protection, .. findings]);
    }
}
