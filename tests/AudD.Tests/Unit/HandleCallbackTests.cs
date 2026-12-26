using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AudD;
using Xunit;

namespace AudD.Tests.Unit;

public class HandleCallbackTests
{
    private const int MiB = 1024 * 1024;
    private static readonly byte[] Play = Encoding.UTF8.GetBytes(
        """{"status":"success","result":{"radio_id":7,"results":[{"artist":"Björk","title":"Jóga"}]}}""");

    /// <summary>A play, then spaces up to the given size: still valid JSON. It arrives in small pieces, as from a network.</summary>
    private sealed class Body : System.IO.Stream
    {
        private readonly long _size;
        private readonly byte[] _start;
        public long Taken { get; private set; }
        public bool Closed { get; private set; }

        public Body(long size, byte[]? start = null) { _size = size; _start = start ?? Play; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(Math.Min(count, 7), _size - Taken);
            if (Taken > _start.Length) n = (int)Math.Min(Math.Min(count, 4096), _size - Taken);
            for (var i = 0; i < n; i++, Taken++)
                buffer[offset + i] = Taken < _start.Length ? _start[Taken] : (byte)' ';
            return n;
        }

        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static string? Title(CallbackEvent ev) => Assert.IsType<CallbackEvent.Match>(ev).Value.Song.Title;

    [Fact]
    public async Task ABodyOfOneMebibyteIsRead_AndTheStreamStaysOpen()
    {
        var body = new Body(MiB);
        Assert.Equal("Jóga", Title(await AudDHelpers.HandleCallbackAsync(body)));
        Assert.False(body.Closed);
    }

    [Fact]
    public async Task ALargerBodyIsAnError_AndIsNotReadToItsEnd()
    {
        var body = new Body(40L * MiB);
        var error = await Assert.ThrowsAsync<AudDSerializationException>(() => AudDHelpers.HandleCallbackAsync(body));
        Assert.Contains("callback body is larger than 1 MiB", error.Message);
        Assert.InRange(body.Taken, MiB, MiB + 100_000);
    }

    [Fact]
    public async Task AByteOrderMarkIsSkipped()
    {
        byte[] withMark = [0xEF, 0xBB, 0xBF, .. Play];
        Assert.Equal("Jóga", Title(await AudDHelpers.HandleCallbackAsync(new Body(withMark.Length, withMark))));
    }

    [Fact]
    public async Task AnEmptyBodyIsAnError()
        => await Assert.ThrowsAsync<AudDSerializationException>(() => AudDHelpers.HandleCallbackAsync(new Body(0)));

    [Fact]
    public async Task ItStopsWhenItIsCancelled()
    {
        var body = new Body(MiB);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => AudDHelpers.HandleCallbackAsync(body, new CancellationToken(canceled: true)));
        Assert.Equal(0, body.Taken);
    }

    [Fact]
    public void TextThatIsInMemoryAlreadyCanHaveAnySize()
        => Assert.Equal("Jóga", Title(AudDHelpers.ParseCallback(Encoding.UTF8.GetString(Play) + new string(' ', 2 * MiB))));
}
