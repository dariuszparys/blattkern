abstract class ForwardOnlyStream : Stream
{
    protected bool IsOpen { get; private set; } = true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { IsOpen = false; base.Dispose(disposing); }
}

sealed class ShortReadStream(Stream source, Action? afterFirstRead = null) : ForwardOnlyStream
{
    public override bool CanRead => IsOpen;
    public override bool CanWrite => false;
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(!IsOpen, this);
        int read = source.Read(buffer[..Math.Min(2, buffer.Length)]);
        if (read > 0) { afterFirstRead?.Invoke(); afterFirstRead = null; }
        return read;
    }
}

sealed class NonSeekableOutput(Stream sink, Action? afterFirstWrite = null) : ForwardOnlyStream
{
    public override bool CanRead => false;
    public override bool CanWrite => IsOpen;
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(!IsOpen, this);
        sink.Write(buffer);
        if (!buffer.IsEmpty) { afterFirstWrite?.Invoke(); afterFirstWrite = null; }
    }
}

class CountingOutput : ForwardOnlyStream
{
    public long Written { get; private set; }
    public override bool CanRead => false;
    public override bool CanWrite => IsOpen;
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer) => Written += buffer.Length;
}

sealed class ZeroCheckingStream : CountingOutput
{
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (buffer.IndexOfAnyExcept((byte)0) >= 0) throw new InvalidDataException("Unexpected nonzero attachment byte.");
        base.Write(buffer);
    }
}
