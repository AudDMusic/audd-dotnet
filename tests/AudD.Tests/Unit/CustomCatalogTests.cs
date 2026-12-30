using System.Net;
using System.Text;
using AudD;
using Xunit;

namespace AudD.Tests.Unit;

/// <summary>Listing and deleting the songs of a custom catalog, and what is the same for all of its methods.</summary>
public class CustomCatalogTests
{
    /// <summary>A server that answers every request in the same way, and keeps what it got.</summary>
    private sealed class FakeApi : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _answer;

        public FakeApi(Func<HttpResponseMessage> answer)
        {
            _answer = answer;
            Client = new global::AudD.AudD("tk", maxRetries: 3, backoffFactor: 0, httpClient: new HttpClient(this), onEvent: Events.Add);
        }

        public FakeApi(string body, HttpStatusCode status = HttpStatusCode.OK)
            : this(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) })
        {
        }

        public global::AudD.AudD Client { get; }
        public List<AudDEvent> Events { get; } = new();
        public List<string> Urls { get; } = new();
        public List<string> Bodies { get; } = new();
        public bool Hangs { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add($"{request.Method} {request.RequestUri}");
            Bodies.Add(await request.Content!.ReadAsStringAsync(CancellationToken.None));
            if (Hangs) await Task.Delay(Timeout.Infinite, cancellationToken);
            return _answer();
        }
    }

    private static string Success(string result) => $$"""{"status":"success","result":{{result}}}""";

    private static string Failure(int code) => $$$"""{"status":"error","error":{"error_code":{{{code}}},"error_message":"a reason"}}""";

    public static TheoryData<string> Methods => new() { "add", "list", "delete" };

    private static Task Call(string method, global::AudD.AudD client, CancellationToken token = default) => method switch
    {
        "add" => client.CustomCatalog.AddAsync(7, new byte[] { 1, 2, 3 }, token),
        "list" => client.CustomCatalog.ListAsync(token),
        _ => client.CustomCatalog.DeleteAsync(7, token),
    };

    [Fact]
    public async Task List_ReturnsTheSongs()
    {
        var api = new FakeApi(Success(
            """[{"audio_id":7,"duration_ms":238034,"added":"2026-12-30"},{"audio_id":5000000000,"duration_ms":215102}]"""));
        var songs = await api.Client.CustomCatalog.ListAsync();
        Assert.Equal(new long?[] { 7, 5_000_000_000 }, songs.Select(s => s.AudioId));
        Assert.Equal(new long?[] { 238034, 215102 }, songs.Select(s => s.DurationMs));
        Assert.Equal("2026-12-30", Assert.Single(songs[0].Extras).Value.GetString());
        Assert.Empty(songs[1].Extras);
        Assert.Equal("POST https://api.audd.io/list/", Assert.Single(api.Urls));
        Assert.DoesNotContain("audio_id", api.Bodies[0]);
        Assert.Contains("tk", api.Bodies[0]);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"nothing\"")]
    [InlineData("7")]
    [InlineData("{}")]
    public async Task List_IsEmptyWithoutAList(string result)
        => Assert.Empty(await new FakeApi(Success(result)).Client.CustomCatalog.ListAsync());

    [Fact]
    public async Task List_NeverFailsOverAnOddEntry()
    {
        var odd = """[{"audio_id":"7","duration_ms":"238034"},"?",null,[],{"audio_id":8,"duration_ms":{}}]""";
        var songs = await new FakeApi(Success(odd)).Client.CustomCatalog.ListAsync();
        Assert.Equal(new (long?, long?)[] { (7, 238034), (8, null) }, songs.Select(s => (s.AudioId, s.DurationMs)));
    }

    [Fact]
    public async Task Delete_SendsTheId()
    {
        var api = new FakeApi(Success("null"));
        await api.Client.CustomCatalog.DeleteAsync(5_000_000_000);
        Assert.Equal("POST https://api.audd.io/delete/", Assert.Single(api.Urls));
        Assert.Matches("name=\"?audio_id\"?\r\n\r\n5000000000\r\n", api.Bodies[0]);
    }

    /// <summary>A list is sent again like every read, a deletion only if nothing was sent, and an upload never.</summary>
    [Theory]
    [InlineData("add", 1, 1)]
    [InlineData("list", 3, 3)]
    [InlineData("delete", 1, 3)]
    public async Task WhatIsSentAgain(string method, int afterItWasSent, int withoutAConnection)
    {
        var api = new FakeApi("<html></html>", HttpStatusCode.BadGateway);
        await Assert.ThrowsAsync<AudDServerException>(() => Call(method, api.Client));
        Assert.Equal(afterItWasSent, api.Urls.Count);

        api = new FakeApi(() => throw new HttpRequestException(HttpRequestError.ResponseEnded, "the connection broke"));
        await Assert.ThrowsAsync<AudDConnectionException>(() => Call(method, api.Client));
        Assert.Equal(afterItWasSent, api.Urls.Count);

        api = new FakeApi(() => throw new HttpRequestException(HttpRequestError.ConnectionError, "connection refused"));
        await Assert.ThrowsAsync<AudDConnectionException>(() => Call(method, api.Client));
        Assert.Equal(withoutAConnection, api.Urls.Count);
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public async Task EveryMethod_SaysThatTheAccountHasNoAccess(string method)
    {
        var error = await Assert.ThrowsAsync<AudDCustomCatalogAccessException>(() => Call(method, new FakeApi(Failure(905)).Client));
        Assert.Equal(905, error.ErrorCode);
        Assert.Contains("Using a custom catalog requires", error.Message);
        Assert.Contains("api@audd.io", error.Message);
    }

    [Fact]
    public async Task Add_ExplainsThatAFileIsTooLarge()
    {
        var api = new FakeApi("<html>413 Request Entity Too Large</html>", HttpStatusCode.RequestEntityTooLarge);
        var error = await Assert.ThrowsAsync<AudDInvalidAudioException>(() => Call("add", api.Client));
        Assert.Equal(413, error.HttpStatus);
        Assert.Matches("too large.*URL", error.Message);
    }

    [Fact]
    public Task Add_TooManyAtOnce()
        => Assert.ThrowsAsync<AudDRateLimitException>(() => Call("add", new FakeApi(Failure(614)).Client));

    /// <summary>The API can take a minute to answer, and an upload also has to get there.</summary>
    [Theory]
    [MemberData(nameof(Methods))]
    public async Task EveryMethod_WaitsLongerThanTheServer(string method)
    {
        var api = new FakeApi(Success("null")) { Hangs = true };
        var catalog = api.Client.CustomCatalog;
        Assert.Equal(TimeSpan.FromSeconds(90), catalog.AnswerTimeout);
        Assert.Equal(TimeSpan.FromMinutes(5), catalog.UploadTimeout);

        if (method == "add") catalog.UploadTimeout = TimeSpan.FromMilliseconds(50);
        else catalog.AnswerTimeout = TimeSpan.FromMilliseconds(50);
        await Assert.ThrowsAsync<AudDConnectionException>(
            () => Call(method, api.Client).WaitAsync(TimeSpan.FromSeconds(30))); // not the other limit
        Assert.Equal(method == "list" ? 3 : 1, api.Urls.Count);
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public async Task EveryMethod_StopsWhenItIsCancelled(string method)
    {
        using var stop = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Call(method, new FakeApi(Success("null")) { Hangs = true }.Client, stop.Token));
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public async Task EveryMethod_HasItsEvents(string method)
    {
        var api = new FakeApi(Success("null"));
        await Call(method, api.Client);
        Assert.Equal(new[] { AudDEventKind.Request, AudDEventKind.Response }, api.Events.Select(e => e.Kind));
        Assert.All(api.Events, e => Assert.Equal("custom_catalog_" + method, e.Method));
        Assert.All(api.Events, e => Assert.Equal($"https://api.audd.io/{(method == "add" ? "upload" : method)}/", e.Url));
    }

    /// <summary>With <c>all=true</c>, a custom catalog returns a list: the first match counts.</summary>
    [Fact]
    public async Task Recognize_TakesTheFirstOfSeveralMatches()
    {
        var all = new Dictionary<string, string> { ["all"] = "true" };
        var matches = """[{"score":100,"timecode":"01:03","audio_id":51885},{"score":90,"audio_id":7}]""";
        var first = await new FakeApi(Success(matches)).Client.RecognizeAsync("https://x.mp3", extraParameters: all);
        Assert.Equal(51885, first?.AudioId);
        foreach (var none in new[] { "[]", "[\"?\"]", "[null]", "[[]]" })
        {
            Assert.Null(await new FakeApi(Success(none)).Client.RecognizeAsync("https://x.mp3", extraParameters: all));
        }
    }
}
