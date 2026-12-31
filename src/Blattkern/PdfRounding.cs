namespace Blattkern;

/// <summary>
/// Rounds with the same result on every supported .NET version, so that the same calls write the same bytes. .NET 11
/// changed <see cref="Math.Round(double, int)"/> and the conversion from <see cref="double"/> to <see cref="decimal"/>.
/// </summary>
internal static class PdfRounding
{
    /// <summary>Rounds to an even last digit, as .NET 10 does: scales, rounds to an integer and scales back.</summary>
    internal static double Round(double value, int digits)
    {
        // From this magnitude on, a double has no fraction left to round.
        if (!(Math.Abs(value) < 1e16)) return value;
        double scale = digits switch
        {
            2 => 1e2,
            6 => 1e6,
            _ => throw new ArgumentOutOfRangeException(nameof(digits)),
        };
        return Math.Round(value * scale) / scale;
    }

    /// <summary>
    /// Converts a value rounded to six decimal places. .NET 11 keeps the binary error of 10.1 in the decimal, .NET 10
    /// drops it.
    /// </summary>
    internal static decimal ToDecimal(double value) => decimal.Round((decimal)value, 6, MidpointRounding.ToEven);
}
