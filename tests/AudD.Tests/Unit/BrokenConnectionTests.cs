using System.Net;
using System.Net.Sockets;
using System.Text;
using AudD;
using Xunit;

namespace AudD.Tests.Unit;

/// <summary>
/// How often a request is sent when the connection breaks. The connections are real,
/// to a server on this machine, so the exceptions are the ones HttpClient gives.
/// </summary>
public class BrokenConnectionTests
{
    private static readonly byte[] Audio = new byte[200_000];

    [Fact]
    public async Task RecognizeAsync_SendsTheFileOnce_WhenTheConnectionClosesAfterTheUpload()
    {
        using var server = new BreakingServer(answers: 0);
        await using var audd = server.Client();
        await Assert.ThrowsAsync<AudDConnectionException>(() => audd.RecognizeAsync(Audio));
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public async Task RecognizeAsync_SendsEachFileOnce_WhenTheConnectionWasKeptOpen()
    {
        using var server = new BreakingServer(answers: 1);
        await using var audd = server.Client();
        await audd.RecognizeAsync(Audio);
        await Assert.ThrowsAsync<AudDConnectionException>(() => audd.RecognizeAsync(Audio));
        Assert.Equal(2, server.Requests);
    }

    [Fact]
    public async Task RecognizeEnterpriseAsync_SendsTheFileOnce_WhenTheConnectionClosesAfterTheUpload()
    {
        using var server = new BreakingServer(answers: 0);
        await using var audd = server.Client();
        await Assert.ThrowsAsync<AudDConnectionException>(() => audd.RecognizeEnterpriseAsync(Audio, limit: 1));
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public async Task StreamsDeleteAsync_IsSentOnce_WhenTheConnectionClosesAfterTheRequest()
    {
        using var server = new BreakingServer(answers: 0);
        await using var audd = server.Client();
        await Assert.ThrowsAsync<AudDConnectionException>(() => audd.Streams.DeleteAsync(1));
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public async Task StreamsListAsync_IsSentAgain_WhenTheConnectionClosesAfterTheRequest()
    {
        using var server = new BreakingServer(answers: 0);
        await using var audd = server.Client();
        await Assert.ThrowsAsync<AudDConnectionException>(() => audd.Streams.ListAsync());
        Assert.Equal(3, server.Requests);
    }

    [Theory]
    [InlineData("http")] // nothing listens there
    [InlineData("https")] // a server that doesn't speak TLS
    public async Task RecognizeAsync_TriesAgain_WhenNoConnectionCanBeMade(string scheme)
    {
        using var server = new BreakingServer(answers: 0);
        var port = server.Port;
        if (scheme == "http") server.Dispose();
        var handler = new ToLocalServer(scheme, port);
        await using var audd = Client(handler);
        await Assert.ThrowsAsync<AudDConnectionException>(() => audd.RecognizeAsync(Audio));
        Assert.Equal(3, handler.Attempts);
    }

    private static global::AudD.AudD Client(ToLocalServer handler)
    {
        var http = new HttpClient(handler);
        return new global::AudD.AudD("test", backoffFactor: 0, httpClient: http, enterpriseHttpClient: http);
    }

    /// <summary>Sends every request to a port of this machine, and counts the SDK's attempts.</summary>
    private sealed class ToLocalServer(string scheme, int port) : DelegatingHandler(new SocketsHttpHandler())
    {
        private int _attempts;
        public int Attempts => _attempts;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attempts);
            request.RequestUri = new Uri($"{scheme}://127.0.0.1:{port}{request.RequestUri!.AbsolutePath}");
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>
    /// Answers the first requests and keeps their connections open. Every later request it reads to the
    /// end, and then closes the connection without an answer.
    /// </summary>
    private sealed class BreakingServer : IDisposable
    {
        private static readonly byte[] Answer = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 34\r\n\r\n"
            + "{\"status\":\"success\",\"result\":null}");

        private const byte TlsHandshake = 0x16;

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private int _answers;
        private int _requests;

        public BreakingServer(int answers)
        {
            _answers = answers;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptAsync();
        }

        public int Port { get; }
        public int Requests => _requests;

        public global::AudD.AudD Client() => BrokenConnectionTests.Client(new ToLocalServer("http", Port));

        public void Dispose() => _listener.Stop();

        private async Task AcceptAsync()
        {
            try
            {
                while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync());
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // the test is over
            }
        }

        private async Task ServeAsync(TcpClient connection)
        {
            using (connection)
            {
                var stream = connection.GetStream();
                while (await ReadRequestAsync(stream))
                {
                    Interlocked.Increment(ref _requests);
                    if (Interlocked.Decrement(ref _answers) < 0) return;
                    await stream.WriteAsync(Answer);
                }
            }
        }

        /// <summary>Reads one request to its end; false when the connection ends before that.</summary>
        private static async Task<bool> ReadRequestAsync(NetworkStream stream)
        {
            var received = new List<byte>();
            var buffer = new byte[65536];
            while (true)
            {
                int n;
                try
                {
                    n = await stream.ReadAsync(buffer);
                }
                catch (IOException)
                {
                    return false;
                }
                if (n == 0 || (received.Count == 0 && buffer[0] == TlsHandshake)) return false;
                received.AddRange(buffer.AsSpan(0, n).ToArray());
                var text = Encoding.Latin1.GetString(received.ToArray());
                var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end < 0) continue;
                var length = text[..end].Split("\r\n")
                    .Where(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    .Select(line => int.Parse(line["Content-Length:".Length..].Trim()))
                    .FirstOrDefault(-1);
                var body = text.Length - end - 4;
                if (length >= 0 ? body >= length : text.EndsWith("0\r\n\r\n", StringComparison.Ordinal)) return true;
            }
        }
    }
}
