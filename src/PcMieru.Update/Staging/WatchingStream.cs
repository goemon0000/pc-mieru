namespace PcMieru.Update.Staging;

/// <summary>
/// A read-only view of a stream that remembers whether the stream ever raised an <see cref="IOException"/> or an <see cref="UnauthorizedAccessException"/> and lets it go on (WP5 3.2, I9). The bundle code
/// turns some I/O failures of the zip it reads (the central directory, a local header) into a fault of the zip, so the fault kind cannot tell the file system from the delta's bytes; this can.
/// It adds nothing and changes nothing: every member is the inner stream's. Closing it does not close the inner stream.
/// </summary>
internal sealed class WatchingStream(Stream inner) : Stream
{
    /// <summary>The first I/O failure the inner stream raised, or null.</summary>
    public Exception? Failure { get; private set; }

    public override bool CanRead => inner.CanRead;

    public override bool CanSeek => inner.CanSeek;

    public override bool CanWrite => false;

    public override long Length => Watch(() => inner.Length);

    public override long Position
    {
        get => Watch(() => inner.Position);
        set => Watch(() =>
        {
            inner.Position = value;
            return 0;
        });
    }

    public override int Read(byte[] buffer, int offset, int count) => Watch(() => inner.Read(buffer, offset, count));

    public override int Read(Span<byte> buffer)
    {
        try
        {
            return inner.Read(buffer);
        }
        catch (Exception ex) when (Note(ex))
        {
            throw;
        }
    }

    public override int ReadByte() => Watch(inner.ReadByte);

    public override long Seek(long offset, SeekOrigin origin) => Watch(() => inner.Seek(offset, origin));

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private T Watch<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (Note(ex))
        {
            throw;
        }
    }

    /// <summary>Records an I/O failure; always false, so the exception is not caught.</summary>
    private bool Note(Exception ex)
    {
        if (ex is IOException or UnauthorizedAccessException)
        {
            Failure ??= ex;
        }

        return false;
    }
}
