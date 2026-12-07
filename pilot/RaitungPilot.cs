using System.Security.Cryptography;
using Blattkern;
using Raitung.CodeLists;
using Raitung.Pdf;
using Raitung.Pdf.Internal;

namespace Blattkern.Pilot;

internal static class RaitungPilot
{
    // The pilot covers one externally verified carrier and its matching visible invoice.
    internal const string CarrierHash = "3DD90CADBCB9E3F14D119EEF3537FA733954E512E2158DAF1FBDAE7B8BC1F0DC";
    internal const string InvoiceHash = "2EDAC0F68FBBF2BB4262D51C5214420E73908341712D5D924395C7F06430B958";
    private const string VerifiedResultHash = "02BD9878BBE980D357C7F676A483DCC2DBB20CBC8AA28C185861C376FBE4427E";
    internal static readonly DateTimeOffset PilotTime = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] InvoiceNames = ["factur-x.xml", "zugferd-invoice.xml", "xrechnung.xml"];

    public static byte[] Create(byte[] carrier, byte[] invoice, HybridPdfOptions options, bool enablePilot = false)
    {
        var profile = InvoiceProfiles.En16931;
        if (!enablePilot || options.Timestamp is not { } timestamp || !timestamp.EqualsExact(PilotTime) ||
            (options.Profile is not null && options.Profile != profile) ||
            (options.FileName is not null && options.FileName != profile.FacturXFileName) ||
            (options.Relationship is not null && options.Relationship != AttachmentRelationship.Alternative) ||
            Convert.ToHexString(SHA256.HashData(carrier)) != CarrierHash ||
            Convert.ToHexString(SHA256.HashData(invoice)) != InvoiceHash)
            return HybridPdf.Create(carrier, invoice, options);

        var problems = HybridPdf.Check(carrier);
        if (problems.Count != 0) throw new HybridPdfException(problems);
        using var pdf = PdfDocument.Open(carrier);
        if (Select(pdf.ListAttachments()) is not null)
            throw new HybridPdfException([new PdfProblem(PdfProblemKind.AlreadyHybridInvoice, "The carrier already contains an invoice.")]);
        using var xmp = new MemoryStream();
        if (!pdf.TryCopyCatalogXmpTo(xmp)) throw new InvalidDataException("Pilot carrier has no catalog XMP.");
        var metadata = new FacturXMetadata(profile.FacturXDocumentType, profile.FacturXFileName,
            profile.FacturXVersion, profile.FacturXConformanceLevel);
        var replacement = XmpPacket.Merge(xmp.ToArray(), metadata)
            ?? throw new InvalidDataException("Raitung could not merge the carrier XMP.");
        using var payload = new MemoryStream(invoice, writable: false);
        using var result = new MemoryStream();
        pdf.WriteWithAttachment(new PdfAttachmentRequest(profile.FacturXFileName, "text/xml", payload, payload.Length)
        {
            ModificationTime = timestamp, Relationship = profile.FacturXRelationship
        }, result, new PdfWriteOptions { IsPdfA3 = true, ReplacementXmp = replacement });
        return result.ToArray();
    }

    public static EmbeddedInvoice? Extract(byte[] input, out bool usedPilot, bool enablePilot = false)
    {
        usedPilot = enablePilot && Convert.ToHexString(SHA256.HashData(input)) is CarrierHash or VerifiedResultHash;
        return usedPilot ? ExtractCandidate(input) : HybridPdf.Extract(input);
    }

    // Exposed internally so parity tests can exercise historical-name selection before admitting a carrier.
    internal static EmbeddedInvoice? ExtractCandidate(byte[] input)
    {
        using var pdf = PdfDocument.Open(input);
        if (Select(pdf.ListAttachments()) is not { } match) return null;
        using var bytes = new MemoryStream();
        pdf.CopyAttachmentTo(match.File.Handle, bytes);
        return new EmbeddedInvoice
        {
            Xml = bytes.ToArray(), FileName = match.Name,
            IsAssociatedFile = match.File.Sources.HasFlag(PdfAttachmentSources.CatalogAf),
            Relationship = Enum.TryParse<AttachmentRelationship>(match.File.Relationship, out var value) ? value : null
        };
    }

    private static (PdfAttachment File, string Name)? Select(IReadOnlyList<PdfAttachment> files)
    {
        var tree = files.SelectMany(file => file.NameTreeKeys.Select(key => (File: file, Key: key)))
            .OrderBy(item => item.Key.Position).Select(item => (item.File, Name: item.Key.Text));
        var afOnly = files.Where(file => file.NameTreeKeys.Count == 0).Select(file => (File: file, Name: (string?)null));
        (PdfAttachment File, string Name)? best = null;
        var bestRank = int.MaxValue;
        bool bestAssociated = false;
        foreach (var (file, treeName) in tree.Concat(afOnly))
        {
            bool associated = file.Sources.HasFlag(PdfAttachmentSources.CatalogAf);
            foreach (var name in new[] { treeName, file.UnicodeFileName, file.FileName })
            {
                if (name is null) continue;
                string trimmed = name.Trim();
                int rank = Array.FindIndex(InvoiceNames, known => string.Equals(trimmed, known, StringComparison.OrdinalIgnoreCase));
                if (rank < 0 || rank > bestRank || (rank == bestRank && (!associated || bestAssociated))) continue;
                best = (file, name);
                bestRank = rank;
                bestAssociated = associated;
            }
        }
        return best;
    }
}
