# audd-dotnet

[![Powered by AudD](https://img.shields.io/badge/Music_Recognition-AudD_API-2a4eef)](https://audd.io)
[![CI](https://github.com/AudDMusic/audd-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/AudDMusic/audd-dotnet/actions/workflows/ci.yml)
[![Contract](https://github.com/AudDMusic/audd-dotnet/actions/workflows/contract.yml/badge.svg)](https://github.com/AudDMusic/audd-dotnet/actions/workflows/contract.yml)
[![NuGet](https://img.shields.io/nuget/v/AudD.svg)](https://www.nuget.org/packages/AudD)
[![NuGet downloads](https://img.shields.io/nuget/dt/AudD.svg)](https://www.nuget.org/packages/AudD)

Official .NET SDK for [music recognition API](https://audd.io): identify music from a short audio clip, a long audio file, or a live stream.

The API itself is so simple that it can easily be used even without an SDK: [docs.audd.io](https://docs.audd.io).

## Quickstart

```bash
dotnet add package AudD
```

Get your API token at [dashboard.audd.io](https://dashboard.audd.io). The first 300 requests are free.

Recognize from a URL:

```csharp
var audd = new AudD.AudD("your-api-token");
var result = await audd.RecognizeAsync("https://audd.tech/example.mp3");
if (result is not null)
{
    Console.WriteLine($"{result.Artist} — {result.Title}");
}
```

The client class `AudD` lives in the namespace `AudD`, so C# code names it in full as `AudD.AudD`: a bare `AudD` means the namespace, even after `using AudD;`.

Recognize from a local file:

```csharp
var audd = new AudD.AudD("your-api-token");
var result = await audd.RecognizeAsync("/path/to/clip.mp3");
if (result is not null)
{
    Console.WriteLine($"{result.Artist} — {result.Title}");
}
```

`RecognizeAsync` is overloaded for `string` (URL or path), `FileInfo`, `Stream`, and `byte[]` — pick whichever fits your call site. It returns a `RecognitionResult?` — `null` when the clip isn't recognized.

For longer audio files (full-length songs, short-form videos, podcasts, broadcasts, DJ sets), use `RecognizeEnterpriseAsync(source, limit: ...)` — it returns `IReadOnlyList<EnterpriseMatch>`, one per song detected across the file.

## Authentication

Pass the token to the constructor:

```csharp
var audd = new AudD.AudD("your-token");
```

Or omit it and set `AUDD_API_TOKEN` in the environment — the SDK reads it on construction:

```csharp
var audd = AudD.AudD.FromEnvironment();   // throws ArgumentException when AUDD_API_TOKEN is unset
```

`new AudD.AudD(apiToken: null)` falls back to `AUDD_API_TOKEN` the same way.

For long-running services that rotate tokens (e.g., from Azure Key Vault or AWS Secrets Manager), call `audd.SetApiToken(newToken)`. In-flight requests finish on the previous token; subsequent requests use the new one.

## What you get back

By default `RecognizeAsync` returns the core tags plus AudD's universal song link — no metadata-block opt-in needed:

```csharp
using AudD;

var audd = new AudD.AudD("your-token");
var result = await audd.RecognizeAsync("https://audd.tech/example.mp3");
if (result is null) return;

// Core tags
Console.WriteLine($"{result.Artist} — {result.Title}");
Console.WriteLine($"{result.Album} • {result.ReleaseDate} • {result.Label}");

// AudD's universal song page — links into every provider
Console.WriteLine(result.SongLink);

// Helpers — driven off SongLink, work without any returnMetadata opt-in
Console.WriteLine(result.ThumbnailUrl);                              // cover-art URL, or null
Console.WriteLine(result.StreamingUrl(StreamingProvider.Spotify));   // direct or lis.tn redirect, or null
foreach (var (provider, url) in result.StreamingUrls())              // every resolvable provider
{
    Console.WriteLine($"{provider}: {url}");
}
```

If you need provider-specific metadata blocks, opt in per call. Request only what you need — each provider you ask for adds latency:

```csharp
var result = await audd.RecognizeAsync(
    "https://audd.tech/example.mp3",
    returnMetadata: new[] { "apple_music", "spotify" });

Console.WriteLine(result?.AppleMusic?.Url);   // direct Apple Music link
Console.WriteLine(result?.Spotify?.Uri);      // spotify:track:...
Console.WriteLine(result?.PreviewUrl());      // first preview across requested providers, null if none
```

Valid `returnMetadata` values: `apple_music`, `spotify`, `deezer`, `musicbrainz`. The corresponding properties (`AppleMusic`, `Spotify`, `Deezer`, `MusicBrainz`) stay `null` when not requested.

`EnterpriseMatch` (returned by `RecognizeEnterpriseAsync`) carries the same core tags plus `Score`, `Isrc`, `Upc`, `AudioId` (set on matches from your custom catalog, where `IsCustomMatch` is `true`), and where the song plays in the file. `StartSeconds` and `EndSeconds` give that position in seconds, measured from the start of your file — precise because the SDK requests accurate offsets by default (pass `accurateOffsets: false` to turn that off). If the response doesn't say where the song ends, `EndSeconds` is `null`. Behind them, `StartOffset` and `EndOffset` are the raw offsets in milliseconds relative to the fragment the server matched. Access to `Isrc`, `Upc`, and `Score` requires a Startup plan or higher — [contact us](mailto:api@audd.io) for enterprise features.

## Reading additional metadata

The typed records cover what AudD documents. To read additional fields the server returns, go through `Extras`:

```csharp
// Top-level extras
if (result.Extras.TryGetValue("genre", out var genre))
{
    Console.WriteLine(genre.GetString());
}

// Nested extras inside a typed metadata block
if (result.AppleMusic is not null
    && result.AppleMusic.Extras.TryGetValue("artwork", out var artwork))
{
    Console.WriteLine(artwork);
}
```

`Extras` is an `IDictionary<string, JsonElement>` populated via `[JsonExtensionData]` on every wire-boundary record. It is the supported API for fields outside the typed surface, such as per-account custom fields. The full unparsed payload is also available on `result.RawResponse` as a `JsonElement`.

For sending arbitrary form fields the typed parameters don't cover, pass an `extraParameters` dictionary:

```csharp
var result = await audd.RecognizeAsync(
    fileInfo,
    returnMetadata: new[] { "apple_music" },
    extraParameters: new Dictionary<string, string> { ["my_custom_flag"] = "1" });
```

Typed parameters win on collision.

## Errors

Every server-side error becomes a typed exception. The hierarchy lets you handle whole families with one `catch`, or pattern-match the specific code:

```
AudDException
├── AudDConnectionException        // network / TLS / timeout
├── AudDSerializationException     // malformed JSON
└── AudDApiException               // status=error from server
    ├── AudDAuthenticationException     // 900 / 901 / 903
    ├── AudDQuotaException              // 902
    ├── AudDSubscriptionException       // 904 / 905
    │   └── AudDCustomCatalogAccessException  // 904 / 905 from custom_catalog
    ├── AudDInvalidRequestException     // 50 / 51 / 600 / 601 / 602 / 612 / 700–702 / 906
    ├── AudDInvalidAudioException       // 300 / 400 / 500
    ├── AudDStreamLimitException        // 610
    ├── AudDRateLimitException          // 611 / 613 / 614
    ├── AudDNotReleasedException        // 907
    ├── AudDBlockedException            // 19 / 31337
    ├── AudDNeedsUpdateException        // 20
    └── AudDServerException             // 100 / 1000 / unknown
```

A switch on the exception subtype reads cleanly:

```csharp
try
{
    var result = await audd.RecognizeAsync("https://audd.tech/example.mp3");
}
catch (AudDException exc)
{
    var action = exc switch
    {
        AudDAuthenticationException e => $"check your token: [#{e.ErrorCode}] {e.ServerMessage}",
        AudDInvalidAudioException e   => $"audio rejected: {e.ServerMessage}",
        AudDRateLimitException        => "back off and retry later",
        AudDConnectionException e     => $"transport failed: {e.Message}",
        AudDApiException e            => $"AudD #{e.ErrorCode}: {e.ServerMessage} (request_id={e.RequestId})",
        _                             => $"unexpected: {exc.Message}",
    };
    Console.Error.WriteLine(action);
}
```

Every `AudDApiException` carries `ErrorCode`, `ServerMessage`, `HttpStatus`, `RequestId`, `RequestedParams`, `RequestMethod`, `BrandedMessage`, and `RawResponse` — enough to log a full incident or open a support ticket.

## ASP.NET Core / Worker DI

Register `AudD` as a singleton in your host:

```csharp
using AudD.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddAudD(opts =>
{
    builder.Configuration.GetSection("AudD").Bind(opts);
});

var app = builder.Build();
```

…with `appsettings.json`:

```json
{
  "AudD": {
    "ApiToken": "your-token",
    "MaxRetries": 3,
    "BackoffFactor": 0.5
  }
}
```

…and inject `AudD` wherever you need it:

```csharp
app.MapPost("/recognize", async (string url, AudD.AudD audd) =>
{
    var result = await audd.RecognizeAsync(url);
    return result is null ? Results.NotFound() : Results.Ok(result);
});
```

`AddAudD` honors `IHttpClientFactory` for both the standard and enterprise endpoints — call `services.AddHttpClient(...)` or set `HttpClientName` / `EnterpriseHttpClientName` on `AudDOptions` to plug in your own handler chain (Polly, OpenTelemetry, mTLS). The enterprise client is given the long timeout it needs automatically.

Wire the inspection hook through DI to pipe events into `ILogger<AudD>` or your metrics layer:

```csharp
builder.Services.AddAudD(opts => builder.Configuration.GetSection("AudD").Bind(opts))
    .WithOnEvent((sp, evt) =>
    {
        var log = sp.GetRequiredService<ILogger<AudD.AudD>>();
        log.LogInformation("audd {Method} {Status} req={RequestId} elapsed={Elapsed}",
            evt.Method, evt.HttpStatus, evt.RequestId, evt.Elapsed);
    });
```

## Configuration

Without DI, every knob is on the `AudD` constructor:

```csharp
using System.Net;

using var http = new HttpClient(new SocketsHttpHandler
{
    Proxy = new WebProxy("http://corp-proxy:8080"),
    UseProxy = true,
});

var audd = new AudD.AudD(
    apiToken:     "your-token",
    maxRetries:   3,                 // per-call retry budget
    backoffFactor: 0.5,              // initial backoff seconds (jittered)
    httpClient:   http,              // injected HttpClient — proxies, mTLS, shared pools
    onEvent:      evt => Console.WriteLine($"{evt.Kind} {evt.Method} {evt.HttpStatus}"));
```

`httpClient:` carries every call except `RecognizeEnterpriseAsync`. Enterprise calls use `enterpriseHttpClient:` when you pass one, and a client the SDK creates otherwise. To send them through the same proxy or mTLS setup, pass `enterpriseHttpClient:` a second `HttpClient` with the same handler settings and `Timeout = Timeout.InfiniteTimeSpan`; the SDK applies the 1-hour enterprise deadline itself. For [airplay reports](#past-plays-and-airplay-reports), give your `httpClient:` a `Timeout` of at least 150 seconds, and for uploads to the [custom catalog](#custom-catalog-advanced) 5 minutes: the default in .NET is 100 seconds.

`AudD` implements `IDisposable` and `IAsyncDisposable`; if you didn't pass your own `HttpClient`, dispose the client at app shutdown to release the underlying transport. A single instance is safe to share across threads and ASP.NET Core requests — construct it once, reuse it.

**Timeouts.** Each attempt can take up to 60 s on the standard endpoints (90 s for [past plays](#past-plays-and-airplay-reports) and the [custom catalog](#custom-catalog-advanced), 150 s for airplay reports, 5 minutes for an upload to the custom catalog) and up to 1 hour on the enterprise endpoint, the upload included. Override per call with the `timeout:` parameter or by passing a `CancellationToken`.

**Deprecation warnings.** When a request uses a deprecated parameter, it still gets its result, and the SDK logs a warning. Pass `logger:` to see it (with `AddAudD`, it goes to your application's log). Without a logger, it's written with `Trace.TraceWarning`, which shows it in the debugger's output.

**Retries.** Calls are classified by cost and retried accordingly:

| Class | Endpoints | Retried on |
|---|---|---|
| `Recognition` | `RecognizeAsync`, `RecognizeEnterpriseAsync`, `Advanced.*` | failures to connect (DNS, TCP, TLS) and 5xx responses |
| `Read` | `Streams.ListAsync`, `Streams.GetCallbackUrlAsync`, past plays, airplay reports, `CustomCatalog.ListAsync`, longpoll | transport failures and timeouts, plus 408, 429, and 5xx |
| `Mutating` | `Streams.SetCallbackUrlAsync`, `Streams.AddAsync`, `Streams.DeleteAsync`, `CustomCatalog.DeleteAsync` | failures to connect only — never 5xx (the change may already have been applied) |
| — | `CustomCatalog.AddAsync` | never retried automatically — check the error before sending it again |

A recognition call that times out, or whose connection breaks after the audio was sent, is surfaced rather than retried: the server may already have the audio. A 5xx answer comes after the upload, so each retry sends the audio again. Pass `maxRetries: 1` to send every call once.

**Inspection hook.** Pass `onEvent:` (constructor) or `WithOnEvent(...)` (DI) to receive an `AudDEvent` for every request / response / exception — useful for metrics, tracing, or dropping a `RequestId` into your logs. Events never carry the api_token or request bytes; exceptions thrown from the hook are swallowed so observability can't break the request path.

## AOT and IL-trim

The library targets `net8.0` and `net6.0`, declares `IsAotCompatible=true` / `IsTrimmable=true`, and parses every wire-boundary type through a source-generated `System.Text.Json` context. Publishing as a self-contained native binary works out of the box:

```bash
dotnet publish -c Release -r linux-x64 -p:PublishAot=true
```

No reflection-based serialization, no trim warnings.

## Streams

Real-time recognition off radio streams, broadcast feeds, and any other long-running URL. Configure once, then receive callbacks on your server, poll for events, or [read the plays later](#past-plays-and-airplay-reports).

```csharp
await audd.Streams.SetCallbackUrlAsync("https://your.server/audd-callback");
await audd.Streams.AddAsync("https://your.stream.url/listen.m3u8", radioId: 42);

foreach (var stream in await audd.Streams.ListAsync())
{
    Console.WriteLine($"{stream.RadioId} {stream.Url} running={stream.StreamRunning}");
}
```

The callback receives JSON; parse it into a typed event from your webhook handler:

```csharp
app.MapPost("/audd-callback", async (HttpRequest req, AudD.AudD audd, ILogger<Program> log) =>
{
    try
    {
        switch (await audd.Streams.HandleCallbackAsync(req.Body))
        {
            case CallbackEvent.Match m:
                Console.WriteLine($"{m.Value.Song.Artist} — {m.Value.Song.Title}");
                break;
            case CallbackEvent.Notification n:
                Console.WriteLine($"notification: {n.Value.NotificationMessage}");
                break;
        }
    }
    catch (AudDSerializationException e)
    {
        log.LogWarning("not a callback: {Message}", e.Message);
    }
    // 200 OK in every case: a callback that gets another status is queued and sent again
    return Results.Ok();
});
```

Answer `200 OK` to every POST on the callback path, and log a body you can't read: a callback that gets another status is [put in a queue and sent again](https://docs.audd.io/streams#using-callbacks).

A match is one play of a song. `Song` is the top match; `Alternatives` can have other candidates for the same play, sometimes with a different artist or title.

`HandleCallbackAsync` reads from any `Stream`, but at most 1 MiB: for a larger body, it throws an `AudDSerializationException`. If you already have the bytes (queue consumer, replay tool), use `AudDHelpers.ParseCallback(bodyText)` or `AudDHelpers.HandleCallback(bytes)`.

### Receiving events without a callback URL (longpoll)

If you can't expose a public callback receiver, longpoll instead. AudD still requires a callback URL to be configured for the account (`https://audd.tech/empty/` works as a no-op receiver), and the SDK preflights this for you — pass `skipCallbackCheck: true` to skip if you've already verified.

`LongpollAsync` returns a `LongpollPoll` handle with three typed `IAsyncEnumerable` streams: `Matches`, `Notifications`, and `Errors`. A background loop fills them and delivers each event once, in order; "no events before timeout" responses deliver nothing. Iterate any one of them with `await foreach`; iterate multiple in parallel from separate tasks. Disposing the handle stops the loop, including a request in progress.

```csharp
long radioId = 1; // any integer you choose — your handle for this stream

await using var poll = await audd.Streams.LongpollAsync(radioId, timeout: 30, cancellationToken: ct);
await foreach (var m in poll.Matches.WithCancellation(ct))
{
    Console.WriteLine($"{m.Song.Artist} — {m.Song.Title}");
}

// Matches ends when polling stops; Errors says why.
await foreach (var error in poll.Errors)
{
    Console.Error.WriteLine($"longpoll stopped: {error.Message}");
}
```

Polling stops on its own only when it can't go on: the server rejects the request (`AudDInvalidRequestException`, for example a `timeout` outside 1–120 seconds), or the network or the server keeps failing after the retries (`AudDConnectionException`, `AudDServerException`). The exception goes to `Errors` before `Matches` and `Notifications` close, so read `Errors` after `Matches` ends, or alongside it. A response the SDK doesn't recognize delivers nothing, and the next request waits 1 second, doubling up to 30 seconds while such responses continue.

`DeriveLongpollCategory` is a local computation: `MD5(MD5(api_token) + radio_id)[:9]`. The category alone is sufficient to subscribe — the api_token is never sent over the wire for longpoll requests.

#### Tokenless consumers

For browser widgets, embedded extensions, or any context where shipping the api_token would leak it: derive the category server-side, ship only the category to the consumer, and have the consumer use `LongpollConsumer`:

```csharp
using AudD;

// `category` was derived on your server and shared with this process.
await using var consumer = new LongpollConsumer(category: "abc123def");
await using var poll = consumer.Iterate(timeout: 30, cancellationToken: ct);
await foreach (var m in poll.Matches.WithCancellation(ct))
{
    Console.WriteLine($"{m.Song.Artist} — {m.Song.Title}");
}
await foreach (var error in poll.Errors)
{
    Console.Error.WriteLine($"longpoll stopped: {error.Message}");
}
```

### Past plays and airplay reports

AudD stores the plays of your streams for 13 months, so you can also read them later, without a server of your own. `PlaysAsync` goes through all the plays in a time range:

```csharp
var start = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
var end = start.AddDays(7);

await foreach (var play in audd.Streams.PlaysAsync(42, fromTime: start, toTime: end))
{
    Console.WriteLine($"{play.Timestamp} {play.Song.Artist} — {play.Song.Title}");
}
```

A play has everything that a match from a callback has, and also a `PlayId` and a `StartTime`. Leave out the stream's ID to get the plays of all your streams, or pass a list of IDs. Without times, you get the last 24 hours. `PlaysPageAsync` returns a single page with a `NextCursor`, for example for a web page with a "Next" button.

`ReportAsync` counts the plays of each song:

```csharp
foreach (var row in await audd.Streams.ReportAsync(start, end, groupBy: "song"))
{
    Console.WriteLine($"{row.Plays} {row.Artist} — {row.Title}");
}
```

Without `groupBy`, there's a row for each stream, song and day. The days are in UTC, or in the time zone that you set as `timeZone`, for example `Europe/Berlin`. If you set one, let the report begin and end at midnight there, too: otherwise, the first and the last day aren't complete.

`ReportFileAsync` gets the report as a CSV or Excel file:

```csharp
var file = await audd.Streams.ReportFileAsync(start, end, format: "xlsx");
await File.WriteAllBytesAsync(file.FileName, file.Content);
```

A report can cover up to 93 days, and `PlaysAsync` any number of days. The first stored plays are from December 19, 2026, and plays are stored only while your account has a callback URL (`https://audd.tech/empty/` is enough). The [docs](https://docs.audd.io/streams#past-plays-and-airplay-reports) have all the fields.

## Custom catalog (advanced)

> **The custom-catalog endpoint is NOT how you submit audio for music recognition.**
> For recognition, use `RecognizeAsync(...)` (or `RecognizeEnterpriseAsync(...)` for longer audio files). The custom-catalog endpoint adds songs to your *private* fingerprint database.
> Requires special access — contact [api@audd.io](mailto:api@audd.io). With this access, `RecognizeAsync` searches your songs instead of our music database.

```csharp
await audd.CustomCatalog.AddAsync(audioId: 42, "https://my.song.mp3");

foreach (var song in await audd.CustomCatalog.ListAsync())
{
    Console.WriteLine($"{song.AudioId} {song.DurationMs}");
}

await audd.CustomCatalog.DeleteAsync(audioId: 42);
```

The formats and the limits are in the [documentation](https://docs.audd.io/upload_audio_endpoint).

`AddAsync` is sent once and never retried automatically: when it throws, check the error before sending it again. An upload to an `audio_id` that already holds a song replaces it.

## License

MIT — see [LICENSE](./LICENSE).

## Support

- Documentation: <https://docs.audd.io>
- Tokens: <https://dashboard.audd.io>
- Issues: <https://github.com/AudDMusic/audd-dotnet/issues>
- Email: [api@audd.io](mailto:api@audd.io)
