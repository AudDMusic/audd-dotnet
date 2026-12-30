using System.Text.Json;
using AudD.Internal;
using Microsoft.Extensions.Logging;
using static AudD.Internal.TolerantParser;

namespace AudD;

/// <summary>
/// Custom-catalog endpoints. <b>NOT for music recognition.</b> See <see cref="AddAsync(long, string, CancellationToken)"/>.
/// Reach via <c>audd.CustomCatalog.AddAsync(...)</c>.
/// </summary>
public sealed class CustomCatalog
{
    private readonly HttpTransport _http;
    private readonly int _maxRetries;
    private readonly double _backoffFactor;
    private readonly ILogger _logger;
    private readonly EventEmitter _events;

    // maxRetries is for ListAsync and DeleteAsync: a custom-catalog upload is sent
    // once and never retried automatically — see AddAsync for the policy override.
    internal CustomCatalog(HttpTransport http, int maxRetries, double backoffFactor, ILogger logger, EventEmitter? events = null)
    {
        _http = http;
        _maxRetries = maxRetries;
        _backoffFactor = backoffFactor;
        _logger = logger;
        _events = events ?? EventEmitter.Disabled;
    }

    /// <summary>
    /// <b>This is NOT how you submit audio for music recognition.</b> For recognition,
    /// use <see cref="AudD.RecognizeAsync(string, IEnumerable{string}?, string?, IDictionary{string,string}?, TimeSpan?, CancellationToken)"/>
    /// (or <see cref="AudD.RecognizeEnterpriseAsync(string, IEnumerable{string}?, int?, int?, int?, int?, bool?, bool?, IDictionary{string,string}?, TimeSpan?, CancellationToken)"/>
    /// to scan beyond the first 12 seconds of a file). This method adds a song to your
    /// <b>private fingerprint catalog</b> so AudD's recognition can later identify <i>your own</i>
    /// tracks for <i>your account only</i>. Requires special access — contact api@audd.io
    /// if you need it enabled. With this access, <c>RecognizeAsync</c> searches your catalog
    /// instead of our music database.
    ///
    /// The upload is sent once and never retried automatically: when it throws, check
    /// the error before sending it again. An upload to an <paramref name="audioId"/> that
    /// already holds a song replaces it. Track audio_id ↔ song mappings on your side:
    /// <see cref="ListAsync"/> returns the IDs that are in the catalog, and
    /// <see cref="DeleteAsync"/> removes a song.
    ///
    /// The formats and the limits: https://docs.audd.io/upload_audio_endpoint
    /// </summary>
    public Task AddAsync(long audioId, string sourceUrlOrPath, CancellationToken cancellationToken = default)
        => AddAsync(audioId, RecognitionSource.From(sourceUrlOrPath), cancellationToken);

    /// <inheritdoc cref="AddAsync(long, string, CancellationToken)"/>
    public Task AddAsync(long audioId, FileInfo file, CancellationToken cancellationToken = default)
        => AddAsync(audioId, RecognitionSource.From(file), cancellationToken);

    /// <inheritdoc cref="AddAsync(long, string, CancellationToken)"/>
    public Task AddAsync(long audioId, byte[] bytes, CancellationToken cancellationToken = default)
        => AddAsync(audioId, RecognitionSource.From(bytes), cancellationToken);

    /// <inheritdoc cref="AddAsync(long, string, CancellationToken)"/>
    public Task AddAsync(long audioId, System.IO.Stream stream, CancellationToken cancellationToken = default)
        => AddAsync(audioId, RecognitionSource.From(stream), cancellationToken);

    private Task AddAsync(long audioId, RecognitionSource source, CancellationToken cancellationToken)
    {
        // A custom-catalog upload is never retried automatically: the server may already
        // have begun ingesting bytes when a connection drops, so the caller decides,
        // from the error, whether to send it again. Force a 1-attempt policy regardless
        // of the user's configured maxRetries so transient failures surface as clean
        // exceptions instead of silent re-uploads. DeleteAsync and the mutating ops of
        // Streams (addStream/setUrl/deleteStream/setCallbackUrl) keep the standard
        // RetryClass.Mutating policy because they are server-idempotent.
        var policy = new RetryPolicy(RetryClass.Mutating, MaxAttempts: 1, _backoffFactor);
        return PostAsync("upload", "custom_catalog_add", source.BuildContent, IdField(audioId), policy, UploadTimeout, cancellationToken);
    }

    /// <summary>
    /// All the songs in your catalog, sorted by their <see cref="CatalogSong.AudioId"/>. A song that's
    /// still being added isn't in the list yet.
    /// </summary>
    public async Task<IReadOnlyList<CatalogSong>> ListAsync(CancellationToken cancellationToken = default)
    {
        var policy = new RetryPolicy(RetryClass.Read, _maxRetries, _backoffFactor);
        return ReadSongs(await PostAsync("list", "custom_catalog_list", OnlyFields, null, policy, AnswerTimeout, cancellationToken)
            .ConfigureAwait(false));
    }

    /// <summary>
    /// Remove a song from your catalog. It isn't recognized anymore after that. If there's no song with
    /// this <paramref name="audioId"/>, that isn't an error.
    /// </summary>
    public Task DeleteAsync(long audioId, CancellationToken cancellationToken = default)
    {
        var policy = new RetryPolicy(RetryClass.Mutating, _maxRetries, _backoffFactor);
        return PostAsync("delete", "custom_catalog_delete", OnlyFields, IdField(audioId), policy, AnswerTimeout, cancellationToken);
    }

    // The API can take a minute to answer. For an upload, the time also includes sending the file. (Settable for tests.)
    internal TimeSpan AnswerTimeout { get; set; } = TimeSpan.FromSeconds(90);
    internal TimeSpan UploadTimeout { get; set; } = TimeSpan.FromMinutes(5);

    private static Dictionary<string, string> IdField(long audioId) => new()
    {
        ["audio_id"] = audioId.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static HttpContent OnlyFields(IDictionary<string, string> fields)
    {
        var form = new MultipartFormDataContent();
        foreach (var field in fields) form.Add(new StringContent(field.Value), field.Key);
        return form;
    }

    internal static IReadOnlyList<CatalogSong> ReadSongs(JsonElement body)
        => ObjectsIn(Take(FieldsOf(body), "result")).Select(ReadSong).ToList();

    private static CatalogSong ReadSong(JsonElement song)
    {
        var fields = FieldsOf(song);
        return new CatalogSong
        {
            AudioId = CoerceToInt64(Take(fields, "audio_id")),
            DurationMs = CoerceToInt64(Take(fields, "duration_ms")),
            Extras = fields,
        };
    }

    private async Task<JsonElement> PostAsync(
        string path,
        string eventName,
        Func<IDictionary<string, string>, HttpContent> buildContent,
        IDictionary<string, string>? fields,
        RetryPolicy policy,
        TimeSpan requestTimeout,
        CancellationToken cancellationToken)
    {
        var url = $"{AudD.ApiBase}/{path}/";
        var startedAt = DateTime.UtcNow;
        _events.EmitRequest(eventName, url);
        try
        {
            var resp = await Retry.RunAsync(
                ct => _http.PostFormAsync(url, buildContent, fields, ct, requestTimeout),
                policy,
                cancellationToken).ConfigureAwait(false);
            var body = ResponseDecoder.DecodeOrThrow(resp, _logger, customCatalogContext: true);
            _events.EmitResponse(eventName, url, resp.RequestId, resp.HttpStatus, DateTime.UtcNow - startedAt);
            return body;
        }
        catch (HttpRequestException exc)
        {
            _events.EmitException(eventName, url, exc, DateTime.UtcNow - startedAt);
            throw new AudDConnectionException(exc.Message, exc);
        }
        catch (TaskCanceledException exc) when (!cancellationToken.IsCancellationRequested)
        {
            // The SDK's request deadline fired, not the caller's token.
            _events.EmitException(eventName, url, exc, DateTime.UtcNow - startedAt);
            throw new AudDConnectionException(exc.Message, exc);
        }
        catch (AudDApiException exc)
        {
            _events.EmitException(eventName, url, exc, DateTime.UtcNow - startedAt,
                httpStatus: exc.HttpStatus, requestId: exc.RequestId, errorCode: exc.ErrorCode);
            throw;
        }
        catch (Exception exc)
        {
            _events.EmitException(eventName, url, exc, DateTime.UtcNow - startedAt);
            throw;
        }
    }
}
