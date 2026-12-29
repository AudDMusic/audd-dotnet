using System.Runtime.CompilerServices;
using System.Text.Json;
using AudD.Internal;
using Microsoft.Extensions.Logging;

namespace AudD;

/// <summary>
/// Streams namespace — set callback URL, manage real-time stream recognition,
/// longpoll for events, and read stored plays and airplay reports.
/// </summary>
public sealed class Streams
{
    private const int NoCallbackErrorCode = 19;
    private const int LongpollTimeoutMarginSeconds = 15;
    private const string PreflightHint =
        "Longpoll won't deliver events because no callback URL is configured for this account. " +
        "Set one first via Streams.SetCallbackUrlAsync(...) — `https://audd.tech/empty/` is fine if " +
        "you only want longpolling and don't need a real receiver. " +
        "To skip this check, pass skipCallbackCheck=true.";

    private readonly HttpTransport _http;
    private readonly Func<string> _tokenProvider;
    private readonly int _maxRetries;
    private readonly double _backoffFactor;
    private readonly ILogger _logger;
    private readonly EventEmitter _events;

    internal Streams(HttpTransport http, Func<string> tokenProvider, int maxRetries, double backoffFactor, ILogger logger, EventEmitter? events = null)
    {
        _http = http;
        _tokenProvider = tokenProvider;
        _maxRetries = maxRetries;
        _backoffFactor = backoffFactor;
        _logger = logger;
        _events = events ?? EventEmitter.Disabled;
    }

    private RetryPolicy ReadPolicy() => new(RetryClass.Read, _maxRetries, _backoffFactor);
    private RetryPolicy MutatingPolicy() => new(RetryClass.Mutating, _maxRetries, _backoffFactor);

    /// <summary>Set the callback URL the AudD server posts to on stream events.</summary>
    /// <param name="url">Your callback URL.</param>
    /// <param name="returnMetadata">
    /// Optional metadata list (e.g. <c>"apple_music,spotify"</c>). When present, the SDK
    /// appends <c>?return=&lt;metadata&gt;</c> to the URL. If the URL already has a <c>return</c>
    /// query parameter, the SDK throws rather than silently overwriting.
    /// </param>
    /// <param name="extraParameters">Additional form fields the typed params don't cover. Typed params (<c>url</c>) win on collision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task SetCallbackUrlAsync(
        string url,
        string? returnMetadata = null,
        IDictionary<string, string>? extraParameters = null,
        CancellationToken cancellationToken = default)
        => SetCallbackUrlInternalAsync(AudDHelpers.AddReturnToUrl(url, returnMetadata), extraParameters, cancellationToken);

    /// <summary>Set the callback URL with a list of return-metadata fields.</summary>
    /// <param name="url">Your callback URL.</param>
    /// <param name="returnMetadata">List of return-metadata fields (e.g. <c>["apple_music","spotify"]</c>).</param>
    /// <param name="extraParameters">Additional form fields the typed params don't cover. Typed params (<c>url</c>) win on collision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task SetCallbackUrlAsync(
        string url,
        IEnumerable<string>? returnMetadata,
        IDictionary<string, string>? extraParameters = null,
        CancellationToken cancellationToken = default)
        => SetCallbackUrlInternalAsync(AudDHelpers.AddReturnToUrl(url, returnMetadata), extraParameters, cancellationToken);

    private async Task SetCallbackUrlInternalAsync(string url, IDictionary<string, string>? extraParameters, CancellationToken cancellationToken)
    {
        var data = new Dictionary<string, string>();
        if (extraParameters is not null)
        {
            foreach (var kv in extraParameters) data[kv.Key] = kv.Value;
        }
        data["url"] = url;
        await PostAsync("setCallbackUrl", data, MutatingPolicy(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Get the current callback URL configured on the account.</summary>
    public async Task<string> GetCallbackUrlAsync(CancellationToken cancellationToken = default)
    {
        var body = await PostAsync("getCallbackUrl", null, ReadPolicy(), cancellationToken).ConfigureAwait(false);
        if (body.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String)
        {
            return r.GetString() ?? "";
        }
        return "";
    }

    /// <summary>
    /// Add a stream. <paramref name="url"/> accepts direct stream URLs (DASH/Icecast/HLS/m3u/m3u8)
    /// and shortcuts: <c>twitch:&lt;channel&gt;</c>, <c>youtube:&lt;video_id&gt;</c>,
    /// <c>youtube-ch:&lt;channel_id&gt;</c>. <paramref name="callbacks"/>=<c>"before"</c>
    /// delivers callbacks at song start instead of song end.
    /// </summary>
    /// <param name="url">Stream URL.</param>
    /// <param name="radioId">Caller-side identifier for this stream.</param>
    /// <param name="callbacks">Pass <c>"before"</c> for song-start callbacks.</param>
    /// <param name="extraParameters">
    /// Additional form fields the typed params don't cover. Typed params
    /// (<c>url</c>, <c>radio_id</c>, <c>callbacks</c>) win on collision.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task AddAsync(
        string url,
        long radioId,
        string? callbacks = null,
        IDictionary<string, string>? extraParameters = null,
        CancellationToken cancellationToken = default)
    {
        var data = new Dictionary<string, string>();
        if (extraParameters is not null)
        {
            foreach (var kv in extraParameters) data[kv.Key] = kv.Value;
        }
        data["url"] = url;
        data["radio_id"] = radioId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (callbacks is not null) data["callbacks"] = callbacks;
        await PostAsync("addStream", data, MutatingPolicy(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Update the URL for an existing stream.</summary>
    public async Task SetUrlAsync(long radioId, string url, CancellationToken cancellationToken = default)
    {
        var data = new Dictionary<string, string>
        {
            ["radio_id"] = radioId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["url"] = url,
        };
        await PostAsync("setStreamUrl", data, MutatingPolicy(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Delete a stream.</summary>
    public async Task DeleteAsync(long radioId, CancellationToken cancellationToken = default)
    {
        var data = new Dictionary<string, string>
        {
            ["radio_id"] = radioId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        await PostAsync("deleteStream", data, MutatingPolicy(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>List all streams for the account.</summary>
    public async Task<IReadOnlyList<Stream>> ListAsync(CancellationToken cancellationToken = default)
    {
        var body = await PostAsync("getStreams", null, ReadPolicy(), cancellationToken).ConfigureAwait(false);
        if (body.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Array)
        {
            var output = new List<Stream>();
            foreach (var e in r.EnumerateArray())
            {
                try
                {
                    var s = e.Deserialize(AudDJsonContext.Default.Stream);
                    if (s is not null) output.Add(s);
                }
                catch (JsonException)
                {
                    // Skip a malformed stream entry rather than failing the list.
                }
            }
            return output;
        }
        return Array.Empty<Stream>();
    }

    /// <summary>
    /// All the plays of your streams in a time range, one after another. The pages are requested while you
    /// read the plays.
    ///
    /// <para>AudD stores the plays of all streams for 13 months, if the account has a callback URL (the first
    /// ones are from December 19, 2026).</para>
    /// </summary>
    /// <example>
    /// <code>
    /// var day = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
    /// await foreach (var play in audd.Streams.PlaysAsync(7, fromTime: day, toTime: day.AddDays(1)))
    /// {
    ///     Console.WriteLine($"{play.Timestamp} {play.Song.Artist} — {play.Song.Title}");
    /// }
    /// </code>
    /// </example>
    /// <param name="radioIds">The IDs of the streams. All of your streams by default, also the ones you've deleted.</param>
    /// <param name="fromTime">
    /// Plays that started at this time or later: a <see cref="DateTimeOffset"/>, a <see cref="DateTime"/> that is
    /// UTC or local, or seconds since 1970. 24 hours before <paramref name="toTime"/> by default. The range can
    /// be of any length.
    /// </param>
    /// <param name="toTime">Plays that started before this time. Now by default.</param>
    /// <param name="order"><c>"asc"</c> for the oldest plays first, <c>"desc"</c> for the newest.</param>
    /// <param name="pageSize">
    /// How many plays each request asks for, up to 1000. A larger number is faster, but if your callbacks have
    /// data from Apple Music or Spotify, 1000 plays can be 12 MB.
    /// </param>
    /// <param name="extraParameters">
    /// Additional form fields the typed params don't cover. Typed params
    /// (<c>radio_id</c>, <c>from_time</c>, <c>to_time</c>, <c>order</c>, <c>limit</c>) win on collision.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public IAsyncEnumerable<StreamPlay> PlaysAsync(
        IEnumerable<long>? radioIds = null,
        UnixTime? fromTime = null,
        UnixTime? toTime = null,
        string order = "asc",
        int pageSize = 100,
        IDictionary<string, string>? extraParameters = null,
        CancellationToken cancellationToken = default)
        => ReadPlaysAsync(
            StreamHistory.PlaysRequests(radioIds, fromTime, toTime, order, pageSize, extraParameters, Clock()),
            cancellationToken);

    /// <inheritdoc cref="PlaysAsync(IEnumerable{long}, UnixTime?, UnixTime?, string, int, IDictionary{string, string}, CancellationToken)"/>
    public IAsyncEnumerable<StreamPlay> PlaysAsync(
        long radioId,
        UnixTime? fromTime = null,
        UnixTime? toTime = null,
        string order = "asc",
        int pageSize = 100,
        IDictionary<string, string>? extraParameters = null,
        CancellationToken cancellationToken = default)
        => PlaysAsync(new[] { radioId }, fromTime, toTime, order, pageSize, extraParameters, cancellationToken);

    private async IAsyncEnumerable<StreamPlay> ReadPlaysAsync(
        List<Dictionary<string, string>> requests,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var first in requests)
        {
            var request = first;
            while (request is not null)
            {
                var page = await RequestPageAsync(request, cancellationToken).ConfigureAwait(false);
                foreach (var play in page.Plays) yield return play;
                request = page.NextCursor is null ? null : StreamHistory.NextPage(first, page.NextCursor);
            }
        }
    }

    /// <summary>
    /// One page of the plays of your streams. <see cref="PlaysAsync(IEnumerable{long}, UnixTime?, UnixTime?, string, int, IDictionary{string, string}, CancellationToken)"/>
    /// gets all the pages.
    /// </summary>
    /// <param name="radioIds">The IDs of the streams. All of your streams by default, also the ones you've deleted.</param>
    /// <param name="fromTime">
    /// Plays that started at this time or later: a <see cref="DateTimeOffset"/>, a <see cref="DateTime"/> that is
    /// UTC or local, or seconds since 1970. 24 hours before <paramref name="toTime"/> by default. The range can
    /// be up to 92 days long here.
    /// </param>
    /// <param name="toTime">Plays that started before this time. Now by default.</param>
    /// <param name="order"><c>"asc"</c> for the oldest plays first (default), <c>"desc"</c> for the newest.</param>
    /// <param name="limit">How many plays you want on the page, up to 1000 (100 by default).</param>
    /// <param name="cursor">
    /// The <see cref="StreamPlaysPage.NextCursor"/> of the page before. It holds the streams, the times and the
    /// order, so you can leave them out then.
    /// </param>
    /// <param name="extraParameters">
    /// Additional form fields the typed params don't cover. Typed params
    /// (<c>radio_id</c>, <c>from_time</c>, <c>to_time</c>, <c>order</c>, <c>limit</c>, <c>cursor</c>) win on collision.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<StreamPlaysPage> PlaysPageAsync(
        IEnumerable<long>? radioIds = null,
        UnixTime? fromTime = null,
        UnixTime? toTime = null,
        string? order = null,
        int? limit = null,
        string? cursor = null,
        IDictionary<string, string>? extraParameters = null,
        CancellationToken cancellationToken = default)
        => RequestPageAsync(
            StreamHistory.PlaysFields(radioIds, fromTime, toTime, order, limit, cursor, extraParameters),
            cancellationToken);

    /// <inheritdoc cref="PlaysPageAsync(IEnumerable{long}, UnixTime?, UnixTime?, string, int?, string, IDictionary{string, string}, CancellationToken)"/>
    public Task<StreamPlaysPage> PlaysPageAsync(
        long radioId,
        UnixTime? fromTime = null,
        UnixTime? toTime = null,
        string? order = null,
        int? limit = null,
        string? cursor = null,
        IDictionary<string, string>? extraParameters = null,
        CancellationToken cancellationToken = default)
        => PlaysPageAsync(new[] { radioId }, fromTime, toTime, order, limit, cursor, extraParameters, cancellationToken);

    private Task<StreamPlaysPage> RequestPageAsync(Dictionary<string, string> fields, CancellationToken cancellationToken)
        => PostAsync("getStreamPlays", fields, ReadPolicy(),
            resp => StreamHistory.ReadPage(ResponseDecoder.DecodeOrThrow(resp, _logger)), cancellationToken, PlaysTimeout);

    /// <summary>
    /// How often each song was played, as rows. A large report can take 2 minutes: an injected
    /// <see cref="HttpClient"/>'s own <see cref="HttpClient.Timeout"/> (100 seconds by default) must be longer.
    /// </summary>
    /// <param name="fromTime">
    /// Plays that started at this time or later: a <see cref="DateTimeOffset"/>, a <see cref="DateTime"/> that is
    /// UTC or local, or seconds since 1970.
    /// </param>
    /// <param name="toTime">Plays that started before this time. The range can be up to 92 days long.</param>
    /// <param name="radioIds">The IDs of the streams. All of your streams by default, also the ones you've deleted.</param>
    /// <param name="groupBy">
    /// <c>"stream,song,day"</c> (default), <c>"stream,song"</c>, <c>"song,day"</c>, or <c>"song"</c>.
    /// </param>
    /// <param name="timeZone">The time zone for the days, for example <c>"Europe/Berlin"</c>. <c>"UTC"</c> by default.</param>
    /// <param name="extraParameters">
    /// Additional form fields the typed params don't cover. Typed params
    /// (<c>from_time</c>, <c>to_time</c>, <c>radio_id</c>, <c>group_by</c>, <c>timezone</c>) win on collision.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<IReadOnlyList<StreamReportRow>> ReportAsync(
        UnixTime fromTime,
        UnixTime toTime,
        IEnumerable<long>? radioIds = null,
        string? groupBy = null,
        string? timeZone = null,
        IDictionary<string, string>? extraParameters = null,
        CancellationToken cancellationToken = default)
        => PostAsync(
            "getStreamReport",
            StreamHistory.ReportFields(fromTime, toTime, radioIds, groupBy, timeZone, null, extraParameters),
            ReadPolicy(),
            resp => StreamHistory.ReadRows(ResponseDecoder.DecodeOrThrow(resp, _logger)),
            cancellationToken,
            ReportTimeout);

    /// <inheritdoc cref="ReportAsync(UnixTime, UnixTime, IEnumerable{long}, string, string, IDictionary{string, string}, CancellationToken)"/>
    public Task<IReadOnlyList<StreamReportRow>> ReportAsync(
        UnixTime fromTime,
        UnixTime toTime,
        long radioId,
        string? groupBy = null,
        string? timeZone = null,
        IDictionary<string, string>? extraParameters = null,
        CancellationToken cancellationToken = default)
        => ReportAsync(fromTime, toTime, new[] { radioId }, groupBy, timeZone, extraParameters, cancellationToken);

    /// <summary>
    /// The report of <see cref="ReportAsync(UnixTime, UnixTime, IEnumerable{long}, string, string, IDictionary{string, string}, CancellationToken)"/>
    /// as a CSV or Excel file. A large report can take 2 minutes: an injected <see cref="HttpClient"/>'s own
    /// <see cref="HttpClient.Timeout"/> (100 seconds by default) must be longer.
    /// </summary>
    /// <example>
    /// <code>
    /// var file = await audd.Streams.ReportFileAsync(start, end, format: "xlsx");
    /// await File.WriteAllBytesAsync(file.FileName, file.Content);
    /// </code>
    /// </example>
    /// <param name="fromTime">
    /// Plays that started at this time or later: a <see cref="DateTimeOffset"/>, a <see cref="DateTime"/> that is
    /// UTC or local, or seconds since 1970.
    /// </param>
    /// <param name="toTime">Plays that started before this time. The range can be up to 92 days long.</param>
    /// <param name="format"><c>"csv"</c> or <c>"xlsx"</c>.</param>
    /// <param name="radioIds">The IDs of the streams. All of your streams by default, also the ones you've deleted.</param>
    /// <param name="groupBy">
    /// <c>"stream,song,day"</c> (default), <c>"stream,song"</c>, <c>"song,day"</c>, or <c>"song"</c>.
    /// </param>
    /// <param name="timeZone">The time zone for the days, for example <c>"Europe/Berlin"</c>. <c>"UTC"</c> by default.</param>
    /// <param name="extraParameters">
    /// Additional form fields the typed params don't cover. Typed params
    /// (<c>from_time</c>, <c>to_time</c>, <c>format</c>, <c>radio_id</c>, <c>group_by</c>, <c>timezone</c>) win on collision.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<StreamReportFile> ReportFileAsync(
        UnixTime fromTime,
        UnixTime toTime,
        string format,
        IEnumerable<long>? radioIds = null,
        string? groupBy = null,
        string? timeZone = null,
        IDictionary<string, string>? extraParameters = null,
        CancellationToken cancellationToken = default)
        => PostAsync(
            "getStreamReport",
            StreamHistory.ReportFields(fromTime, toTime, radioIds, groupBy, timeZone, format, extraParameters),
            ReadPolicy(),
            resp => StreamHistory.ReadFile(resp, format, _logger),
            cancellationToken,
            ReportTimeout,
            acceptFile: true);

    /// <inheritdoc cref="ReportFileAsync(UnixTime, UnixTime, string, IEnumerable{long}, string, string, IDictionary{string, string}, CancellationToken)"/>
    public Task<StreamReportFile> ReportFileAsync(
        UnixTime fromTime,
        UnixTime toTime,
        string format,
        long radioId,
        string? groupBy = null,
        string? timeZone = null,
        IDictionary<string, string>? extraParameters = null,
        CancellationToken cancellationToken = default)
        => ReportFileAsync(fromTime, toTime, format, new[] { radioId }, groupBy, timeZone, extraParameters, cancellationToken);

    // The API gives up after 1 minute for plays, and after 2 minutes for a report. (Settable for tests.)
    internal TimeSpan PlaysTimeout { get; set; } = TimeSpan.FromSeconds(90);
    internal TimeSpan ReportTimeout { get; set; } = TimeSpan.FromSeconds(150);

    /// <summary>The present time, where a long range without an end is split (settable for tests).</summary>
    internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>
    /// Start a long-poll subscription. Returns a <see cref="LongpollPoll"/> handle
    /// whose <see cref="LongpollPoll.Matches"/> / <see cref="LongpollPoll.Notifications"/> /
    /// <see cref="LongpollPoll.Errors"/> streams are filled by a background fetch loop.
    /// Dispose the handle to stop polling.
    ///
    /// <para>Each event the server returns reaches <see cref="LongpollPoll.Matches"/> or
    /// <see cref="LongpollPoll.Notifications"/> once, in order; "no events before
    /// timeout" responses deliver nothing. A request the server rejects (for example
    /// a <paramref name="timeout"/> outside 1–120) ends the poll with an
    /// <see cref="AudDInvalidRequestException"/> on <see cref="LongpollPoll.Errors"/>.
    /// The longpoll request carries only the category, never the api_token.</para>
    ///
    /// <para>On entry, preflights <see cref="GetCallbackUrlAsync"/> unless
    /// <paramref name="skipCallbackCheck"/> is true — the AudD server requires a
    /// callback URL to be configured before longpoll will deliver events.</para>
    /// </summary>
    /// <param name="category">The 9-character longpoll category.</param>
    /// <param name="sinceTime">Server timestamp (milliseconds) to resume after; only newer events are delivered.</param>
    /// <param name="timeout">
    /// Seconds the server holds each request open waiting for events, 1 to 120
    /// (default 50). An injected <see cref="HttpClient"/>'s own
    /// <see cref="HttpClient.Timeout"/> must be longer.
    /// </param>
    /// <param name="skipCallbackCheck">Skip the callback-URL preflight.</param>
    /// <param name="cancellationToken">Cancels the preflight and, later, the poll.</param>
    public async Task<LongpollPoll> LongpollAsync(
        string category,
        long? sinceTime = null,
        int timeout = 50,
        bool skipCallbackCheck = false,
        CancellationToken cancellationToken = default)
    {
        if (!skipCallbackCheck)
        {
            try
            {
                _ = await GetCallbackUrlAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (AudDApiException exc) when (exc.ErrorCode == NoCallbackErrorCode)
            {
                throw new AudDInvalidRequestException(
                    errorCode: 0,
                    serverMessage: PreflightHint,
                    httpStatus: exc.HttpStatus,
                    requestId: exc.RequestId);
            }
        }

        var longpollUrl = $"{AudD.ApiBase}/longpoll/";
        var capturedTimeout = timeout;
        var capturedCategory = category;
        // The longpoll request itself holds the connection open for up to `timeout`
        // seconds server-side. Give the HTTP request a deadline of the poll timeout
        // plus margin so it isn't capped by the standard 60s transport default.
        var requestDeadline = TimeSpan.FromSeconds(Math.Max(0, capturedTimeout) + LongpollTimeoutMarginSeconds);

        var fetcher = new LongpollFetcher(
            fetchAsync: async (since, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var qs = new Dictionary<string, string>
                {
                    ["category"] = capturedCategory,
                    ["timeout"] = capturedTimeout.ToString(System.Globalization.CultureInfo.InvariantCulture),
                };
                if (since.HasValue) qs["since_time"] = since.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);

                HttpResponseEnvelope envelope;
                var startedAt = DateTime.UtcNow;
                _events.EmitRequest("longpoll", longpollUrl);
                try
                {
                    // The category authorizes the request: no api_token on the wire.
                    envelope = await Retry.RunAsync(
                        c => _http.GetWithoutAuthAsync(longpollUrl, qs, c, requestTimeout: requestDeadline),
                        ReadPolicy(),
                        ct).ConfigureAwait(false);
                }
                catch (HttpRequestException exc)
                {
                    _events.EmitException("longpoll", longpollUrl, exc, DateTime.UtcNow - startedAt);
                    throw new AudDConnectionException(exc.Message, exc);
                }
                catch (TaskCanceledException exc) when (!ct.IsCancellationRequested)
                {
                    // The SDK's request deadline fired, not the caller's token.
                    _events.EmitException("longpoll", longpollUrl, exc, DateTime.UtcNow - startedAt);
                    throw new AudDConnectionException(exc.Message, exc);
                }
                catch (Exception exc) when (exc is not OperationCanceledException)
                {
                    _events.EmitException("longpoll", longpollUrl, exc, DateTime.UtcNow - startedAt);
                    throw;
                }

                LongpollBatch batch;
                try
                {
                    batch = LongpollResponse.Read(envelope);
                }
                catch (AudDApiException exc)
                {
                    _events.EmitException("longpoll", longpollUrl, exc, DateTime.UtcNow - startedAt,
                        httpStatus: exc.HttpStatus, requestId: exc.RequestId, errorCode: exc.ErrorCode);
                    throw;
                }
                _events.EmitResponse("longpoll", longpollUrl, envelope.RequestId, envelope.HttpStatus, DateTime.UtcNow - startedAt);
                return batch;
            },
            initialSinceTime: sinceTime,
            delay: IdleDelay,
            logger: _logger);

        return LongpollPoll.Start(fetcher, cancellationToken);
    }

    /// <summary>Replaces the wait between longpoll requests that moved nothing forward (tests only).</summary>
    internal Func<TimeSpan, CancellationToken, Task>? IdleDelay { get; set; }

    /// <summary>
    /// Start a long-poll subscription keyed on a stream's <paramref name="radioId"/>.
    /// Convenience overload: derives the 9-char category locally via
    /// <see cref="DeriveLongpollCategory(long)"/> and delegates to
    /// <see cref="LongpollAsync(string, long?, int, bool, CancellationToken)"/>.
    ///
    /// <para>Use the <see cref="LongpollAsync(string, long?, int, bool, CancellationToken)"/>
    /// overload when you only have a pre-derived category string (e.g. tokenless
    /// browser/mobile/embedded clients where the server derived the category and
    /// shipped just the string).</para>
    /// </summary>
    public Task<LongpollPoll> LongpollAsync(
        long radioId,
        long? sinceTime = null,
        int timeout = 50,
        bool skipCallbackCheck = false,
        CancellationToken cancellationToken = default)
        => LongpollAsync(DeriveLongpollCategory(radioId), sinceTime, timeout, skipCallbackCheck, cancellationToken);

    /// <summary>Compute the 9-char longpoll category locally from token + radio_id.</summary>
    public string DeriveLongpollCategory(long radioId) => AudDHelpers.DeriveLongpollCategory(_tokenProvider(), radioId);

    /// <summary>Parse a streams callback POST body (the JSON your webhook receives).</summary>
    public CallbackEvent ParseCallback(JsonElement body) => AudDHelpers.ParseCallback(body);

    /// <inheritdoc cref="ParseCallback(JsonElement)"/>
    public CallbackEvent ParseCallback(string body) => AudDHelpers.ParseCallback(body);

    /// <summary>
    /// Read and parse a streams callback POST body from <paramref name="bodyStream"/>.
    /// Use from your webhook handler — pass <c>HttpRequest.Body</c> (ASP.NET Core),
    /// <c>req.InputStream</c> (HttpListener), or any <see cref="System.IO.Stream"/>.
    /// Does not close the stream.
    /// </summary>
    public Task<CallbackEvent> HandleCallbackAsync(System.IO.Stream bodyStream, CancellationToken cancellationToken = default)
        => AudDHelpers.HandleCallbackAsync(bodyStream, cancellationToken);

    private Task<JsonElement> PostAsync(
        string method,
        IDictionary<string, string>? data,
        RetryPolicy policy,
        CancellationToken cancellationToken)
        => PostAsync(method, data, policy, resp => ResponseDecoder.DecodeOrThrow(resp, _logger), cancellationToken);

    private async Task<T> PostAsync<T>(
        string method,
        IDictionary<string, string>? data,
        RetryPolicy policy,
        Func<HttpResponseEnvelope, T> read,
        CancellationToken cancellationToken,
        TimeSpan? requestTimeout = null,
        bool acceptFile = false)
    {
        var url = $"{AudD.ApiBase}/{method}/";
        var startedAt = DateTime.UtcNow;
        _events.EmitRequest(method, url);
        try
        {
            var resp = await Retry.RunAsync(
                ct => _http.PostFormAsync(
                    url,
                    extra =>
                    {
                        var form = new MultipartFormDataContent();
                        foreach (var kv in extra) form.Add(new StringContent(kv.Value), kv.Key);
                        return form;
                    },
                    data,
                    ct,
                    requestTimeout,
                    acceptFile),
                policy,
                cancellationToken).ConfigureAwait(false);
            var result = read(resp);
            _events.EmitResponse(method, url, resp.RequestId, resp.HttpStatus, DateTime.UtcNow - startedAt);
            return result;
        }
        catch (HttpRequestException exc)
        {
            _events.EmitException(method, url, exc, DateTime.UtcNow - startedAt);
            throw new AudDConnectionException(exc.Message, exc);
        }
        catch (TaskCanceledException exc) when (!cancellationToken.IsCancellationRequested)
        {
            // The SDK's request deadline fired, not the caller's token.
            _events.EmitException(method, url, exc, DateTime.UtcNow - startedAt);
            throw new AudDConnectionException(exc.Message, exc);
        }
        catch (AudDApiException exc)
        {
            _events.EmitException(method, url, exc, DateTime.UtcNow - startedAt,
                httpStatus: exc.HttpStatus, requestId: exc.RequestId, errorCode: exc.ErrorCode);
            throw;
        }
        catch (Exception exc)
        {
            _events.EmitException(method, url, exc, DateTime.UtcNow - startedAt);
            throw;
        }
    }
}
