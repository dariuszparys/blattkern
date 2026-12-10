namespace Blattkern;

/// <summary>Parser limits for operations on one open PDF.</summary>
public sealed record PdfOpenOptions
{
    public static PdfOpenOptions Default { get; } = new();

    /// <summary>Maximum total parsed values and operators per operation, including nested streams.
    /// The default is 250,000. The value must be positive.</summary>
    public int MaximumParsedValues
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value, nameof(MaximumParsedValues));
            field = value;
        }
    } = 250_000;
}
