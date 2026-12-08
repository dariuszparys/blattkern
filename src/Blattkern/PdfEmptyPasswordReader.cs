using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Blattkern;

// ISO 32000-2 §7.6.4, algorithms 2.A, 2.B, 11 and 13. Only an empty user password is tried.
internal sealed class PdfEmptyPasswordReader(byte[] fileKey, PdfRef dictionaryRef) : IDisposable
{
    internal static PdfEmptyPasswordReader Authenticate(PdfIndirect encryption, CancellationToken token)
    {
        if (encryption.StreamOffset.HasValue || encryption.IsCompressed || encryption.Value is not PdfDictionary dict)
            throw Protected();
        var e = dict.Entries;
        if (e.GetValueOrDefault("Filter") is not PdfName { Value: "Standard" } ||
            e.ContainsKey("SubFilter") ||
            e.GetValueOrDefault("V") is not PdfInteger { Value: 5 } ||
            e.GetValueOrDefault("R") is not PdfInteger { Value: 6 } ||
            e.GetValueOrDefault("Length") is not (null or PdfInteger { Value: 256 }) ||
            e.GetValueOrDefault("CF") is not PdfDictionary filters ||
            e.GetValueOrDefault("StmF") is not PdfName streamFilter ||
            streamFilter.Value != "StdCF" || e.GetValueOrDefault("StrF") != streamFilter ||
            (e.TryGetValue("EFF", out var embeddedFilter) && embeddedFilter != streamFilter) ||
            filters.Entries.GetValueOrDefault(streamFilter.Value) is not PdfDictionary filter ||
            filter.Entries.GetValueOrDefault("AuthEvent") is not (null or PdfName { Value: "DocOpen" }) ||
            filter.Entries.GetValueOrDefault("CFM") is not PdfName { Value: "AESV3" } ||
            filter.Entries.GetValueOrDefault("Length") is not (null or PdfInteger { Value: 32 }) ||
            e.GetValueOrDefault("EncryptMetadata") is not (null or PdfBoolean { Value: true }) ||
            e.GetValueOrDefault("P") is not PdfInteger { Value: >= int.MinValue and <= int.MaxValue } permissions ||
            (permissions.Value & 16) == 0 ||
            e.GetValueOrDefault("U") is not PdfString { Bytes.Length: 48 } user ||
            e.GetValueOrDefault("UE") is not PdfString { Bytes.Length: 32 } encryptedKey ||
            e.GetValueOrDefault("Perms") is not PdfString { Bytes.Length: 16 } perms ||
            e.GetValueOrDefault("O") is not PdfString { Bytes.Length: 48 } ||
            e.GetValueOrDefault("OE") is not PdfString { Bytes.Length: 32 }) throw Protected();

        byte[] validation = Derive(user.Bytes.AsSpan(32, 8), token);
        if (!CryptographicOperations.FixedTimeEquals(validation, user.Bytes.AsSpan(0, 32))) throw Protected();

        byte[] wrappingKey = Derive(user.Bytes.AsSpan(40, 8), token);
        using var aes = Aes.Create();
        aes.Key = wrappingKey;
        CryptographicOperations.ZeroMemory(wrappingKey);
        byte[] key = aes.DecryptCbc(encryptedKey.Bytes, new byte[16], PaddingMode.None);
        aes.Key = key;
        byte[] plainPerms = aes.DecryptEcb(perms.Bytes, PaddingMode.None);
        if (BinaryPrimitives.ReadInt32LittleEndian(plainPerms) != permissions.Value ||
            BinaryPrimitives.ReadInt32LittleEndian(plainPerms.AsSpan(4)) != -1 ||
            !plainPerms.AsSpan(8, 4).SequenceEqual("Tadb"u8))
        {
            CryptographicOperations.ZeroMemory(key);
            throw Protected();
        }
        return new PdfEmptyPasswordReader(key, encryption.Reference);
    }

    private static byte[] Derive(ReadOnlySpan<byte> salt, CancellationToken token)
    {
        // With an empty user password each base block consists solely of K (no owner U suffix).
        byte[] hash = SHA256.HashData(salt);
        using var cipher = Aes.Create();
        for (int round = 0; ; round++)
        {
            token.ThrowIfCancellationRequested();
            var repeated = new byte[64 * hash.Length];
            for (int i = 0; i < repeated.Length; i += hash.Length) hash.CopyTo(repeated, i);
            cipher.Key = hash[..16];
            byte[] encrypted = cipher.EncryptCbc(repeated, hash.AsSpan(16, 16), PaddingMode.None);
            // 256 ≡ 1 (mod 3), so byte sum equals the big-endian integer modulo three.
            int sum = 0;
            foreach (byte value in encrypted.AsSpan(0, 16)) sum += value;
            hash = (sum % 3) switch
            {
                0 => SHA256.HashData(encrypted),
                1 => SHA384.HashData(encrypted),
                _ => SHA512.HashData(encrypted)
            };
            if (round + 1 >= 64 && encrypted[^1] <= round + 1 - 32) return hash[..32];
        }
    }

    internal PdfIndirect OpenObject(PdfIndirect obj, PdfSyntax syntax)
    {
        // The supported layout is a single classic xref. Only its encryption dictionary is exempt.
        if (obj.Reference == dictionaryRef) return obj;
        return obj with { Value = OpenValue(obj.Value, syntax), Security = obj.StreamOffset.HasValue ? this : null };
    }

    private PdfValue OpenValue(PdfValue value, PdfSyntax syntax)
    {
        // Signatures' Contents and cross-reference or trailer IDs must not be decrypted as ordinary strings.
        switch (value)
        {
            case PdfString text:
                return new PdfString(Decrypt(text.Bytes, syntax));
            case PdfArray array:
                return new PdfArray(array.Items.Select(item => OpenValue(item, syntax)).ToArray());
            case PdfDictionary dictionary:
                var entries = new Dictionary<string, PdfValue>(dictionary.Entries.Count, StringComparer.Ordinal);
                bool signature = dictionary.Entries.GetValueOrDefault("Type") is PdfName { Value: "Sig" or "DocTimeStamp" };
                if (!signature && dictionary.Entries.ContainsKey("ByteRange"))
                    throw new PdfException(PdfErrorCode.UnsupportedFeature, "Ambiguous encrypted signature dictionary.");
                foreach (var (name, entry) in dictionary.Entries)
                {
                    if (signature && name == "Contents" && entry is not PdfString)
                        throw new PdfException(PdfErrorCode.MalformedPdf, "Invalid signature Contents.");
                    entries.Add(name, signature && name == "Contents" ? entry : OpenValue(entry, syntax));
                }
                return new PdfDictionary(entries);
            default:
                return value;
        }
    }

    internal byte[] Decrypt(ReadOnlySpan<byte> encrypted, PdfSyntax syntax)
    {
        syntax.Cancellation.ThrowIfCancellationRequested();
        if (encrypted.Length < 32 || (encrypted.Length & 15) != 0)
            throw new PdfException(PdfErrorCode.MalformedPdf, "Invalid length for an AES-encrypted PDF value.");
        syntax.CheckDecodedBudget(encrypted.Length - 16);
        using var cipher = Aes.Create();
        cipher.Key = fileKey;
        try
        {
            byte[] result = cipher.DecryptCbc(encrypted[16..], encrypted[..16], PaddingMode.PKCS7);
            syntax.ChargeDecoded(result.Length);
            syntax.Cancellation.ThrowIfCancellationRequested();
            return result;
        }
        catch (CryptographicException)
        {
            throw new PdfException(PdfErrorCode.MalformedPdf, "Invalid encrypted PDF data.");
        }
    }

    internal static PdfException Protected() =>
        new(PdfErrorCode.ProtectedDocument, "The empty user password or the read-only encryption profile is not accepted.");

    public void Dispose() => CryptographicOperations.ZeroMemory(fileKey);
}
