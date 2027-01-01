using System.Security.Cryptography;
using Blattkern;

internal static class Md5ChecksumChecks
{
    internal static void Run()
    {
        // Every length up to three blocks covers the padding with one and with two blocks.
        int[] lengths = [.. Enumerable.Range(0, 193), 1_000_003];
        foreach (int length in lengths)
        {
            byte[] data = new byte[length];
            new Random(length).NextBytes(data);
            byte[] checksum = new byte[Md5Checksum.Size];
            Md5Checksum.Compute(data, checksum);
            if (!checksum.AsSpan().SequenceEqual(MD5.HashData(data)))
                throw new InvalidOperationException($"The checksum of {length} bytes differs from MD5 in .NET.");
        }
    }
}
