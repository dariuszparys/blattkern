using System.Globalization;
using System.Text;

namespace Blattkern;

/// <summary>Standard text and date fields in the effective trailer's document information dictionary.</summary>
public sealed record PdfDocumentInformation(string? Title, string? Author, string? Subject, string? Keywords,
    string? Creator, string? Producer, DateTimeOffset? CreationDate, DateTimeOffset? ModificationDate);

public sealed partial class PdfDocument
{
    /// <summary>Reads document information for consumers that synchronize metadata with a catalog XMP packet.</summary>
    public PdfDocumentInformation ReadInformation(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        using var syntax = CreateSyntax(cancellationToken);
        var info = index.Trailer.Entries.GetValueOrDefault("Info") is { } entry and not PdfNull
            ? Dictionary(entry, syntax) : null;
        return new PdfDocumentInformation(Field("Title"), Field("Author"), Field("Subject"), Field("Keywords"),
            Field("Creator"), Field("Producer"), ParseDate(Field("CreationDate")), ParseDate(Field("ModDate")));

        string? Field(string key)
        {
            if (info?.Entries.GetValueOrDefault(key) is not { } value || Value(value, syntax) is not PdfString text) return null;
            return DecodeTextString(text.Bytes);
        }
    }

    private static string DecodeTextString(byte[] encodedBytes)
    {
        var bytes = encodedBytes.AsSpan();
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xfe, 0xff])) return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xef, 0xbb, 0xbf])) return Encoding.UTF8.GetString(bytes[3..]);
        // ISO 32000-1 Annex D, PDFDocEncoding. The ranges outside these substitutions agree with Latin-1.
        return string.Create(bytes.Length, encodedBytes, static (result, encoded) =>
        {
            const string accents = "˘ˇˆ˙˝˛˚˜";
            const string symbols = "•†‡…—–ƒ⁄‹›−‰„“”‘’‚™ﬁﬂŁŒŠŸŽıłœšž";
            for (int i = 0; i < result.Length; i++)
                result[i] = encoded[i] switch
                {
                    >= 0x18 and <= 0x1f => accents[encoded[i] - 0x18],
                    >= 0x80 and <= 0x9e => symbols[encoded[i] - 0x80],
                    0xa0 => '€',
                    0x7f or 0x9f or 0xad => '\uFFFD',
                    _ => (char)encoded[i]
                };
        });
    }

    private static readonly string PdfDocCharacters =
        DecodeTextString([.. Enumerable.Range(0, 256).Select(value => (byte)value)]);

    /// <summary>Encodes text in PDFDocEncoding, or returns null when it has a character without a code.</summary>
    internal static byte[]? EncodePdfDocString(string text)
    {
        var result = new byte[text.Length];
        for (int i = 0; i < result.Length; i++)
        {
            int code = text[i] == '\uFFFD' ? -1 : PdfDocCharacters.IndexOf(text[i]);
            if (code < 0) return null;
            result[i] = (byte)code;
        }
        return result;
    }

    private static DateTimeOffset? ParseDate(string? value)
    {
        if (value is null) return null;
        var date = value.AsSpan();
        if (date.StartsWith("D:", StringComparison.Ordinal)) date = date[2..];
        int zoneStart = date.IndexOfAny('Z', '+', '-');
        var clock = zoneStart < 0 ? date : date[..zoneStart];
        if (clock.Length is not (4 or 6 or 8 or 10 or 12 or 14) || clock.IndexOfAnyExceptInRange('0', '9') >= 0)
            return null;
        Span<char> full = stackalloc char[14];
        "00000101000000".AsSpan().CopyTo(full);
        clock.CopyTo(full);
        // .NET 11 reads 24:00:00 as midnight of the next day. PDF has the hours 00 to 23, and .NET 10 refuses it.
        if (full[8..10].SequenceEqual("24")) return null;
        if (!DateTime.TryParseExact(full, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return null;
        TimeSpan offset = TimeSpan.Zero;
        if (zoneStart >= 0 && date[zoneStart] != 'Z')
        {
            var zone = date[(zoneStart + 1)..].TrimEnd('\'');
            int split = zone.IndexOf('\'');
            var hour = zone[..(split >= 0 ? split : Math.Min(2, zone.Length))];
            var minute = zone[(split >= 0 ? split + 1 : hour.Length)..];
            if (hour.Length != 2 || !int.TryParse(hour, NumberStyles.None, CultureInfo.InvariantCulture, out int h))
                return null;
            int m = 0;
            if (!minute.IsEmpty && (minute.Length != 2 || !int.TryParse(minute, NumberStyles.None, CultureInfo.InvariantCulture, out m)))
                return null;
            if (h > 14 || m > 59 || (h == 14 && m != 0)) return null;
            offset = TimeSpan.FromMinutes((h * 60 + m) * (date[zoneStart] == '-' ? -1 : 1));
        }
        try { return new DateTimeOffset(time, offset); }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}
