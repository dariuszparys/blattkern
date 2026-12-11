/// <summary>
/// xoshiro256** seeded through SplitMix64. The sequence depends only on the run seed and the case index,
/// so a case can be recreated on any platform and runtime.
/// </summary>
internal sealed class FuzzRandom
{
    private ulong s0, s1, s2, s3;

    internal FuzzRandom(ulong runSeed, long caseIndex)
    {
        ulong state = runSeed ^ (0x9e3779b97f4a7c15UL * ((ulong)caseIndex + 1));
        s0 = SplitMix(ref state);
        s1 = SplitMix(ref state);
        s2 = SplitMix(ref state);
        s3 = SplitMix(ref state);
    }

    private static ulong SplitMix(ref ulong state)
    {
        ulong z = state += 0x9e3779b97f4a7c15UL;
        z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
        z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
        return z ^ (z >> 31);
    }

    internal ulong NextUInt64()
    {
        ulong result = ulong.RotateLeft(s1 * 5, 7) * 9, t = s1 << 17;
        s2 ^= s0;
        s3 ^= s1;
        s1 ^= s2;
        s0 ^= s3;
        s2 ^= t;
        s3 = ulong.RotateLeft(s3, 45);
        return result;
    }

    /// <summary>A value in [0, exclusiveMaximum).</summary>
    internal int Next(int exclusiveMaximum) =>
        exclusiveMaximum <= 1 ? 0 : (int)(((NextUInt64() >> 32) * (ulong)exclusiveMaximum) >> 32);

    internal bool Chance(int percent) => Next(100) < percent;

    internal T Pick<T>(IReadOnlyList<T> items) => items[Next(items.Count)];
}
