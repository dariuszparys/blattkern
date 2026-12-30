using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Blattkern;

/// <summary>Authenticates a password for the Standard security handler and opens encrypted objects.
/// ISO 32000-2 §7.6: revisions 2 to 4 with RC4 or AES-128, and revision 6 with AES-256.</summary>
internal sealed class PdfDecryptor : IDisposable
{
    private const int CopyPermission = 1 << 4;
    private enum Method { Rc4, Aes128, Aes256 }
    private sealed record CryptFilter(string Name, string Method, bool EmbeddedFilesOnly);

    // Algorithm 2 pads or truncates every password of revisions 2 to 4 with these bytes.
    private static ReadOnlySpan<byte> Padding =>
    [
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A
    ];

    private readonly byte[] fileKey;
    private readonly Method method;
    private readonly CryptFilter? filter;
    private readonly PdfRef? dictionaryRef;
    private readonly bool encryptMetadata;
    private readonly PdfObjectCipher? sharedCipher;

    /// <summary>Permission bit 5, or the owner password, allows copying text and graphics.</summary>
    internal bool AllowsExtraction { get; }

    private PdfDecryptor(byte[] fileKey, Method method, CryptFilter? filter, PdfRef? dictionaryRef, bool encryptMetadata, bool allowsExtraction)
    {
        this.fileKey = fileKey;
        this.method = method;
        this.filter = filter;
        this.dictionaryRef = dictionaryRef;
        this.encryptMetadata = encryptMetadata;
        AllowsExtraction = allowsExtraction;
        // AES-256 uses the file key for every object.
        if (method == Method.Aes256) sharedCipher = new PdfObjectCipher(fileKey, aes: true);
    }

    /// <param name="encryption">The encryption dictionary.</param>
    /// <param name="dictionaryRef">Its reference, or null for a direct dictionary in the trailer.</param>
    /// <param name="fileId">The first string of the trailer's /ID, an empty array without /ID, or null for an invalid one.</param>
    /// <param name="password">Tried as the user password, then as the owner password.</param>
    internal static PdfDecryptor Authenticate(PdfDictionary encryption, PdfRef? dictionaryRef, byte[]? fileId,
        string password, CancellationToken token)
    {
        var e = encryption.Entries;
        if (e.GetValueOrDefault("Filter") is not PdfName { Value: "Standard" } ||
            e.GetValueOrDefault("SubFilter") is not (null or PdfNull) ||
            e.GetValueOrDefault("V") is not PdfInteger version || e.GetValueOrDefault("R") is not PdfInteger revision ||
            e.GetValueOrDefault("EncryptMetadata") is not (null or PdfNull or PdfBoolean) ||
            // Some producers write the 32-bit permission flags as an unsigned number.
            e.GetValueOrDefault("P") is not PdfInteger { Value: >= int.MinValue and <= uint.MaxValue } flags)
            throw UnsupportedEncryption();
        bool encryptMetadata = e.GetValueOrDefault("EncryptMetadata") is not PdfBoolean { Value: false };
        int permissions = unchecked((int)flags.Value);

        var filter = version.Value >= 4 ? ReadCryptFilter(e) : null;
        var method = (version.Value, revision.Value) switch
        {
            (1 or 2, 2 or 3) => Method.Rc4,
            (4, 4) => filter?.Method switch
            {
                "V2" => Method.Rc4,
                "AESV2" => Method.Aes128,
                _ => throw UnsupportedEncryption()
            },
            (5, 6) when filter?.Method == "AESV3" => Method.Aes256,
            _ => throw UnsupportedEncryption()
        };
        // Only a document with crypt filters can leave its metadata unencrypted.
        if (version.Value < 4) encryptMetadata = true;

        bool isOwner;
        byte[]? key;
        if (method == Method.Aes256)
            key = new Revision6(e, permissions, encryptMetadata).Authenticate(password, out isOwner, token);
        else
        {
            // Version 1 fixes the key at 40 bits and version 4 at 128 bits.
            long bits = version.Value switch
            {
                1 => 40,
                4 => 128,
                _ => e.GetValueOrDefault("Length") switch
                {
                    null or PdfNull => 40,
                    PdfInteger { Value: >= 40 and <= 128 } length when length.Value % 8 == 0 => length.Value,
                    // Some producers give the length in bytes.
                    PdfInteger { Value: >= 5 and <= 16 } length => length.Value * 8,
                    _ => throw UnsupportedEncryption()
                }
            };
            // Revision 2 always uses five bytes, whatever /Length says.
            int keyLength = revision.Value == 2 ? 5 : (int)bits / 8;
            key = new Revision2To4(e, (int)revision.Value, keyLength, permissions, encryptMetadata, fileId ?? [])
                .Authenticate(password, out isOwner);
            // The ID is part of the key. With an invalid one, a failure says nothing about the password.
            if (key is null && fileId is null) throw UnsupportedEncryption();
        }
        if (key is null)
            throw new PdfException(PdfErrorCode.ProtectedDocument, "The password does not open this encrypted PDF.")
            {
                ProtectionReason = PdfProtectionReason.IncorrectPassword
            };
        return new PdfDecryptor(key, method, filter, dictionaryRef, encryptMetadata, isOwner || (permissions & CopyPermission) != 0);
    }

    /// <summary>Reads the one crypt filter in use. It covers either everything or, as Acrobat's option to encrypt only
    /// attachments writes it, just the embedded files.</summary>
    private static CryptFilter? ReadCryptFilter(IReadOnlyDictionary<string, PdfValue> e)
    {
        // An absent entry means Identity, and embedded files follow the other streams.
        var identity = new PdfName("Identity");
        var streams = e.GetValueOrDefault("StmF") is { } stm and not PdfNull ? stm : identity;
        var strings = e.GetValueOrDefault("StrF") is { } str and not PdfNull ? str : identity;
        var embedded = e.GetValueOrDefault("EFF") is { } eff and not PdfNull ? eff : streams;
        if (streams != strings || (streams != embedded && streams != identity) ||
            embedded is not PdfName name || name == identity ||
            e.GetValueOrDefault("CF") is not PdfDictionary filters ||
            filters.Entries.GetValueOrDefault(name.Value) is not PdfDictionary filter ||
            filter.Entries.GetValueOrDefault("AuthEvent") is not (null or PdfNull or PdfName { Value: "DocOpen" or "EFOpen" }) ||
            filter.Entries.GetValueOrDefault("CFM") is not PdfName method)
            return null;
        // Producers give this length in bytes or in bits.
        bool knownLength = (method.Value, filter.Entries.GetValueOrDefault("Length")) switch
        {
            (_, null or PdfNull) => true,
            ("AESV3", PdfInteger length) => length.Value is 32 or 256,
            (_, PdfInteger length) => length.Value is 16 or 128,
            _ => false
        };
        return knownLength ? new CryptFilter(name.Value, method.Value, streams == identity) : null;
    }

    /// <summary>Decrypts the strings of an object. The result carries the cipher for its stream data.</summary>
    internal PdfIndirect OpenObject(PdfIndirect obj, PdfSyntax syntax)
    {
        // Encryption covers neither its own dictionary nor cross-reference streams.
        if (obj.Reference == dictionaryRef) return obj;
        var stream = obj.StreamOffset.HasValue ? obj.Value as PdfDictionary : null;
        var type = (stream?.Entries.GetValueOrDefault("Type") as PdfName)?.Value;
        if (type == "XRef") return obj;
        var cipher = sharedCipher ?? ObjectCipher(obj.Reference);
        bool embeddedOnly = filter is { EmbeddedFilesOnly: true };
        var value = embeddedOnly ? obj.Value : cipher.OpenValue(obj.Value, syntax);
        if (stream is null) return obj with { Value = value };

        if (filter is not null && OwnCryptFilter(stream, out var remaining) is { } name)
        {
            // Keep an unknown /Crypt filter in place. Decoding this stream reports it as unsupported.
            if (name != "Identity" && name != filter.Name) return obj with { Value = value };
            // The filter is applied here, so the stream decoders see only the others.
            var entries = new Dictionary<string, PdfValue>(((PdfDictionary)value).Entries, StringComparer.Ordinal);
            foreach (var (key, entry) in remaining) entries[key] = entry;
            return obj with { Value = new PdfDictionary(entries), Security = name == "Identity" ? null : cipher };
        }
        if (embeddedOnly)
            return type == "EmbeddedFile" ? obj with { Security = cipher } : obj with { IsEncryptionUnclear = true };
        return obj with { Value = value, Security = type == "Metadata" && !encryptMetadata ? null : cipher };
    }

    /// <summary>Returns the name in a stream's own leading /Crypt filter, or null without one that can be read directly.
    /// The stream decoders refuse any other use of /Crypt.</summary>
    private static string? OwnCryptFilter(PdfDictionary stream, out Dictionary<string, PdfValue> remaining)
    {
        remaining = [];
        var filters = stream.Entries.GetValueOrDefault("Filter");
        var parameters = stream.Entries.GetValueOrDefault("DecodeParms");
        if (filters is PdfArray { Items.Count: > 0 } array && array.Items[0] is PdfName { Value: "Crypt" })
        {
            if (parameters is PdfArray list && list.Items.Count == array.Items.Count)
            {
                remaining["DecodeParms"] = new PdfArray([.. list.Items.Skip(1)]);
                parameters = list.Items[0];
            }
            else if (array.Items.Count == 1 || parameters is null or PdfNull) remaining["DecodeParms"] = new PdfNull();
            else return null;
            remaining["Filter"] = new PdfArray([.. array.Items.Skip(1)]);
        }
        else if (filters is PdfName { Value: "Crypt" })
            (remaining["Filter"], remaining["DecodeParms"]) = (new PdfNull(), new PdfNull());
        else return null;
        return parameters switch
        {
            null or PdfNull => "Identity",
            PdfDictionary settings => settings.Entries.GetValueOrDefault("Name") switch
            {
                null or PdfNull => "Identity",
                PdfName name => name.Value,
                _ => null
            },
            _ => null
        };
    }

    // Algorithm 1. Revisions 2 to 4 derive a separate key for every object.
    private PdfObjectCipher ObjectCipher(PdfRef reference)
    {
        Span<byte> seed = stackalloc byte[fileKey.Length + 9];
        fileKey.CopyTo(seed);
        var tail = seed[fileKey.Length..];
        (tail[0], tail[1], tail[2]) = ((byte)reference.Number, (byte)(reference.Number >> 8), (byte)(reference.Number >> 16));
        (tail[3], tail[4]) = ((byte)reference.Generation, (byte)(reference.Generation >> 8));
        "sAlT"u8.CopyTo(tail[5..]);
        bool aes = method == Method.Aes128;
        byte[] hash = MD5.HashData(aes ? seed : seed[..^4]);
        CryptographicOperations.ZeroMemory(seed);
        return new PdfObjectCipher(hash[..Math.Min(fileKey.Length + 5, 16)], aes);
    }

    internal static PdfException UnsupportedEncryption() =>
        new(PdfErrorCode.ProtectedDocument, "The encryption of this PDF is not supported or its settings are inconsistent.")
        {
            ProtectionReason = PdfProtectionReason.UnsupportedEncryption
        };

    public void Dispose() => CryptographicOperations.ZeroMemory(fileKey);

    /// <summary>Tries the user password, then the owner password. When both are the same, the owner's rights count,
    /// except for an empty password, which nobody had to know.</summary>
    private static byte[]? TryPassword(List<byte[]> candidates, Func<byte[], byte[]?> openAsUser,
        Func<byte[], byte[]?> openAsOwner, int permissions, out bool isOwner)
    {
        byte[]? userKey = candidates.Select(openAsUser).FirstOrDefault(key => key is not null);
        isOwner = false;
        if (userKey is not null && ((permissions & CopyPermission) != 0 || candidates[0].Length == 0)) return userKey;
        byte[]? ownerKey = candidates.Select(openAsOwner).FirstOrDefault(key => key is not null);
        isOwner = ownerKey is not null;
        return ownerKey ?? userKey;
    }

    /// <summary>Algorithms 2, 4, 5, 6 and 7.</summary>
    private sealed class Revision2To4(IReadOnlyDictionary<string, PdfValue> e, int revision, int keyLength, int permissions,
        bool encryptMetadata, byte[] fileId)
    {
        private readonly byte[] owner = Bytes(e, "O", 32);
        private readonly byte[] user = Bytes(e, "U", 32);

        internal byte[]? Authenticate(string password, out bool isOwner)
        {
            return TryPassword(Candidates(password), candidate => UserKey(Pad(candidate)),
                candidate => UserKey(UserPassword(Pad(candidate))), permissions, out isOwner);
        }

        // These revisions specify PDFDocEncoding. Some producers use UTF-8 for other characters.
        private static List<byte[]> Candidates(string password)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(password);
            var result = new List<byte[]>(2);
            if (PdfDocument.EncodePdfDocString(password) is { } encoded) result.Add(encoded);
            if (result.Count == 0 || !result[0].AsSpan().SequenceEqual(utf8)) result.Add(utf8);
            return result;
        }

        private static byte[] Pad(ReadOnlySpan<byte> password)
        {
            var padded = new byte[32];
            int length = Math.Min(password.Length, padded.Length);
            password[..length].CopyTo(padded);
            Padding[..(padded.Length - length)].CopyTo(padded.AsSpan(length));
            return padded;
        }

        private byte[]? UserKey(byte[] paddedPassword)
        {
            Span<byte> flags = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(flags, permissions);
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            md5.AppendData(paddedPassword);
            md5.AppendData(owner);
            md5.AppendData(flags);
            md5.AppendData(fileId);
            if (revision >= 4 && !encryptMetadata) md5.AppendData([0xff, 0xff, 0xff, 0xff]);
            byte[] hash = md5.GetHashAndReset();
            if (revision >= 3)
                for (int i = 0; i < 50; i++) hash = MD5.HashData(hash.AsSpan(0, keyLength));
            byte[] key = hash[..keyLength];

            byte[] expected;
            if (revision == 2) expected = PdfObjectCipher.Rc4(key, Padding);
            else
            {
                md5.AppendData(Padding);
                md5.AppendData(fileId);
                expected = md5.GetHashAndReset();
                for (int i = 0; i < 20; i++) expected = PdfObjectCipher.Rc4(Xor(key, i), expected);
            }
            // Revisions 3 and 4 fill the second half of /U with arbitrary bytes.
            return CryptographicOperations.FixedTimeEquals(expected, user.AsSpan(0, expected.Length)) ? key : null;
        }

        private byte[] UserPassword(byte[] paddedOwnerPassword)
        {
            byte[] hash = MD5.HashData(paddedOwnerPassword);
            if (revision >= 3)
                for (int i = 0; i < 50; i++) hash = MD5.HashData(hash);
            byte[] key = hash[..keyLength];
            byte[] result = owner;
            for (int i = revision == 2 ? 0 : 19; i >= 0; i--) result = PdfObjectCipher.Rc4(Xor(key, i), result);
            return result;
        }

        private static byte[] Xor(byte[] key, int value) => Array.ConvertAll(key, b => (byte)(b ^ value));
    }

    /// <summary>Algorithms 2.A, 2.B, 11, 12 and 13.</summary>
    private sealed class Revision6(IReadOnlyDictionary<string, PdfValue> e, int permissions, bool encryptMetadata)
    {
        private readonly byte[] owner = Bytes(e, "O", 48);
        private readonly byte[] user = Bytes(e, "U", 48);
        private readonly byte[] ownerKey = Bytes(e, "OE", 32);
        private readonly byte[] userKey = Bytes(e, "UE", 32);
        private readonly byte[] encryptedPermissions = Bytes(e, "Perms", 16);

        internal byte[]? Authenticate(string password, out bool isOwner, CancellationToken token)
        {
            return TryPassword(Candidates(password), candidate => Open(candidate, user, userKey, [], token),
                candidate => Open(candidate, owner, ownerKey, user, token), permissions, out isOwner);
        }

        // The standard prepares passwords with SASLprep. Some producers, such as qpdf, use the UTF-8 bytes unchanged.
        private static List<byte[]> Candidates(string password)
        {
            byte[] raw = Truncate(Encoding.UTF8.GetBytes(password));
            byte[] prepared = Truncate(Encoding.UTF8.GetBytes(Prepare(password)));
            return prepared.AsSpan().SequenceEqual(raw) ? [raw] : [prepared, raw];
        }

        private static byte[] Truncate(byte[] password) => password.Length <= 127 ? password : password[..127];

        // RFC 4013 mapping and normalization. A prohibited character needs no check, since it cannot match.
        private static string Prepare(string password)
        {
            if (Ascii.IsValid(password)) return password;
            var mapped = new StringBuilder(password.Length);
            foreach (char c in password)
            {
                if (c is '\u00ad' or '\u034f' or '\u1806' or (>= '\u180b' and <= '\u180d') or (>= '\u200b' and <= '\u200d')
                    or '\u2060' or (>= '\ufe00' and <= '\ufe0f') or '\ufeff') continue;
                mapped.Append(char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.SpaceSeparator ? ' ' : c);
            }
            try { return mapped.ToString().Normalize(NormalizationForm.FormKC); }
            // Unpaired surrogates, or a host without normalization data. The unprepared password is still tried.
            catch (Exception error) when (error is ArgumentException or PlatformNotSupportedException) { return password; }
        }

        private byte[]? Open(byte[] password, byte[] verifier, byte[] wrappedKey, byte[] suffix, CancellationToken token)
        {
            byte[] validation = Derive(password, verifier.AsSpan(32, 8), suffix, token);
            if (!CryptographicOperations.FixedTimeEquals(validation, verifier.AsSpan(0, 32))) return null;

            byte[] wrappingKey = Derive(password, verifier.AsSpan(40, 8), suffix, token);
            using var aes = Aes.Create();
            aes.Key = wrappingKey;
            CryptographicOperations.ZeroMemory(wrappingKey);
            byte[] key = aes.DecryptCbc(wrappedKey, new byte[16], PaddingMode.None);
            aes.Key = key;
            byte[] plain = aes.DecryptEcb(encryptedPermissions, PaddingMode.None);
            if (BinaryPrimitives.ReadInt32LittleEndian(plain) == permissions &&
                BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(4)) == -1 &&
                plain[8] == (encryptMetadata ? 'T' : 'F') && plain.AsSpan(9, 3).SequenceEqual("adb"u8))
                return key;
            // The password is right, but the unencrypted settings do not match their encrypted copy.
            CryptographicOperations.ZeroMemory(key);
            throw UnsupportedEncryption();
        }

        private static byte[] Derive(byte[] password, ReadOnlySpan<byte> salt, byte[] suffix, CancellationToken token)
        {
            byte[] hash = SHA256.HashData([.. password, .. salt, .. suffix]);
            using var cipher = Aes.Create();
            for (int round = 0; ; round++)
            {
                token.ThrowIfCancellationRequested();
                byte[] block = [.. password, .. hash, .. suffix];
                var repeated = new byte[64 * block.Length];
                for (int i = 0; i < repeated.Length; i += block.Length) block.CopyTo(repeated, i);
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
    }

    // Adobe Acrobat pads /O and /U of revision 6 with zeros.
    private static byte[] Bytes(IReadOnlyDictionary<string, PdfValue> e, string key, int length) =>
        e.GetValueOrDefault(key) is PdfString { Bytes: var bytes } && bytes.Length >= length &&
        bytes.AsSpan(length).IndexOfAnyExcept((byte)0) < 0 ? bytes[..length] : throw UnsupportedEncryption();
}

/// <summary>Decrypts the strings and the stream data of one encrypted object.</summary>
internal sealed class PdfObjectCipher(byte[] key, bool aes)
{
    internal PdfValue OpenValue(PdfValue value, PdfSyntax syntax)
    {
        // Signatures' Contents and cross-reference or trailer IDs must not be decrypted as ordinary strings.
        switch (value)
        {
            case PdfString text:
                // Some producers store an empty string as an initialization vector alone. In a stream that is damage.
                return new PdfString(aes && text.Bytes.Length == 16 ? [] : Decrypt(text.Bytes, syntax));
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
        // Some producers leave empty values without an initialization vector.
        if (encrypted.IsEmpty) return [];
        if (!aes)
        {
            syntax.ChargeDecoded(encrypted.Length);
            return Rc4(key, encrypted);
        }
        if (encrypted.Length < 32 || (encrypted.Length & 15) != 0)
            throw new PdfException(PdfErrorCode.MalformedPdf, "Invalid length for an AES-encrypted PDF value.");
        syntax.CheckDecodedBudget(encrypted.Length - 16);
        using var cipher = Aes.Create();
        cipher.Key = key;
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

    /// <summary>RC4 is broken and must never protect new data. .NET does not offer it, and older PDFs need it for reading.</summary>
    internal static byte[] Rc4(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data)
    {
        Span<byte> state = stackalloc byte[256];
        for (int i = 0; i < state.Length; i++) state[i] = (byte)i;
        for (int i = 0, j = 0; i < state.Length; i++)
        {
            j = (j + state[i] + key[i % key.Length]) & 255;
            (state[i], state[j]) = (state[j], state[i]);
        }
        var result = new byte[data.Length];
        for (int n = 0, i = 0, j = 0; n < result.Length; n++)
        {
            i = (i + 1) & 255;
            j = (j + state[i]) & 255;
            (state[i], state[j]) = (state[j], state[i]);
            result[n] = (byte)(data[n] ^ state[(state[i] + state[j]) & 255]);
        }
        return result;
    }
}
