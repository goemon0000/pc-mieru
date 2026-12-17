using PcMieru.Update.Staging;

namespace PcMieru.Update.Tests;

/// <summary>
/// WP5 5g, what the stager reads the local delta zip through: it must note an I/O failure on EVERY way the bundle code can reach the file (length, position, seek, each read), note only an I/O failure,
/// let every exception go on as it was, and change nothing else.
/// </summary>
public sealed class WatchingStreamTests
{
    /// <summary>A seekable stream over bytes that throws the exception from the one member it is told to.</summary>
    private sealed class Throwing(byte[] data, string member, Exception failure) : Stream
    {
        private readonly MemoryStream _inner = new(data);

        public bool Disposed { get; private set; }

        /// <summary>When set, the next failure is this one instead.</summary>
        public Exception? Next { get; set; }

        private void Maybe(string name)
        {
            if (name == member)
            {
                throw Next ?? failure;
            }
        }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length
        {
            get
            {
                Maybe("Length");
                return _inner.Length;
            }
        }

        public override long Position
        {
            get
            {
                Maybe("get_Position");
                return _inner.Position;
            }
            set
            {
                Maybe("set_Position");
                _inner.Position = value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Maybe("Read(byte[])");
            return _inner.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            Maybe("Read(Span)");
            return _inner.Read(buffer);
        }

        public override int ReadByte()
        {
            Maybe("ReadByte");
            return _inner.ReadByte();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Maybe("Seek");
            return _inner.Seek(offset, origin);
        }

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private static readonly byte[] Data = [1, 2, 3, 4, 5, 6, 7, 8];

    private static void Touch(Stream stream, string member)
    {
        switch (member)
        {
            case "Length":
                _ = stream.Length;
                break;
            case "get_Position":
                _ = stream.Position;
                break;
            case "set_Position":
                stream.Position = 2;
                break;
            case "Seek":
                stream.Seek(1, SeekOrigin.Begin);
                break;
            case "Read(byte[])":
                _ = stream.Read(new byte[4], 0, 4);
                break;
            case "Read(Span)":
                _ = stream.Read(new byte[4].AsSpan());
                break;
            case "ReadByte":
                stream.ReadByte();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member));
        }
    }

    public static TheoryData<string> Members => ["Length", "get_Position", "set_Position", "Seek", "Read(byte[])", "Read(Span)", "ReadByte"];

    [Theory]
    [MemberData(nameof(Members))]
    public void An_IOException_from_any_member_is_noted_and_goes_on_as_the_same_exception(string member)
    {
        var failure = new IOException("the disk failed");
        using var watch = new WatchingStream(new Throwing(Data, member, failure));

        var raised = Assert.Throws<IOException>(() => Touch(watch, member));

        Assert.Same(failure, raised);
        Assert.Same(failure, watch.Failure);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void An_UnauthorizedAccessException_from_any_member_is_noted_too(string member)
    {
        var failure = new UnauthorizedAccessException("denied");
        using var watch = new WatchingStream(new Throwing(Data, member, failure));

        Assert.Same(failure, Assert.Throws<UnauthorizedAccessException>(() => Touch(watch, member)));
        Assert.Same(failure, watch.Failure);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void An_EndOfStreamException_is_an_IO_failure_as_it_is_for_the_runtime(string member)
    {
        var failure = new EndOfStreamException("cut");
        using var watch = new WatchingStream(new Throwing(Data, member, failure));

        Assert.Same(failure, Assert.Throws<EndOfStreamException>(() => Touch(watch, member)));
        Assert.Same(failure, watch.Failure);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void An_exception_that_is_not_an_IO_failure_is_not_noted_and_goes_on(string member)
    {
        var failure = new InvalidDataException("the bytes");
        using var watch = new WatchingStream(new Throwing(Data, member, failure));

        Assert.Same(failure, Assert.Throws<InvalidDataException>(() => Touch(watch, member)));
        Assert.Null(watch.Failure);
    }

    [Fact]
    public void The_first_failure_is_the_one_kept()
    {
        var first = new IOException("first");
        var inner = new Throwing(Data, "Read(byte[])", first);
        using var watch = new WatchingStream(inner);
        Assert.Throws<IOException>(() => watch.Read(new byte[1], 0, 1));
        Assert.Same(first, watch.Failure);

        inner.Next = new UnauthorizedAccessException("second");
        Assert.Throws<UnauthorizedAccessException>(() => watch.Read(new byte[1], 0, 1));

        Assert.Same(first, watch.Failure);
    }

    [Fact]
    public void Without_a_failure_it_is_the_inner_stream_and_notes_nothing()
    {
        using var inner = new MemoryStream(Data);
        using var watch = new WatchingStream(inner);

        Assert.True(watch.CanRead);
        Assert.True(watch.CanSeek);
        Assert.False(watch.CanWrite);
        Assert.Equal(8, watch.Length);
        watch.Position = 2;
        Assert.Equal(2, watch.Position);
        Assert.Equal(3, watch.ReadByte());
        var buffer = new byte[3];
        Assert.Equal(3, watch.Read(buffer, 0, 3));
        Assert.Equal<byte[]>([4, 5, 6], buffer);
        Assert.Equal(2, watch.Read(buffer.AsSpan()));
        Assert.Equal(1, watch.Seek(1, SeekOrigin.Begin));
        Assert.Equal(1, inner.Position);
        Assert.Null(watch.Failure);
    }

    [Fact]
    public void It_is_read_only_and_closing_it_does_not_close_the_stream_it_watches()
    {
        var inner = new Throwing(Data, "none", new IOException());
        var watch = new WatchingStream(inner);

        Assert.Throws<NotSupportedException>(() => watch.Write([1], 0, 1));
        Assert.Throws<NotSupportedException>(() => watch.SetLength(1));

        watch.Dispose();

        Assert.False(inner.Disposed);
        Assert.Equal(1, inner.ReadByte());
    }
}
