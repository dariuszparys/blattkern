namespace Blattkern;

// Expose the caller's entire borrowed memory, including non-array-backed memory, without copying it.
internal sealed class ReadOnlyPdfMemory(ReadOnlyMemory<byte> bytes) : Stream
{
    private long position;
    internal ReadOnlyMemory<byte> Bytes => bytes;
    internal bool Overlaps(ReadOnlySpan<byte> buffer) => bytes.Span.Overlaps(buffer);
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => bytes.Length;
    public override long Position
    {
        get => position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        if (position >= bytes.Length) return 0;
        int count = Math.Min(buffer.Length, bytes.Length - (int)position);
        bytes.Span.Slice((int)position, count).CopyTo(buffer);
        position += count;
        return count;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long start = origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => position,
            SeekOrigin.End => Length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        Position = checked(start + offset);
        return position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
