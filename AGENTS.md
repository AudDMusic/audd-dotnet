# AGENTS.md

This repository is the official .NET SDK for the AudD music recognition API, published on NuGet as `AudD` (targets net6.0 and net8.0). It wraps the HTTP API (`https://api.audd.io/`, `https://enterprise.audd.io/`): recognition, enterprise recognition of long files, streams and longpoll, custom catalog uploads.

## Layout

- `AudD.sln`: the solution
- `src/AudD/AudD.cs`: the client class `AudD.AudD` (`RecognizeAsync`, `RecognizeEnterpriseAsync`, namespaces)
- `src/AudD/Models/`: response records; `src/AudD/Errors/`: `AudDException`, `AudDApiException` and their subclasses
- `src/AudD/Streams.cs`, `LongpollConsumer.cs`, `LongpollPoll.cs`: streams and longpoll; `UnixTime.cs`: a time for the plays and reports of streams
- `src/AudD/CustomCatalog.cs`, `Advanced.cs`, `Helpers.cs`, `Events.cs`: custom catalog, the `advanced` namespace, helpers, `AudDEvent`
- `src/AudD/DependencyInjection/`: `AddAudD` for `IServiceCollection`
- `src/AudD/Internal/`: transport, JSON (source-generated `AudDJsonContext`), retries; `StreamHistory.cs`: stored plays and airplay reports
- `src/AudD/Version.cs`: `AudDVersion.Version`; `src/AudD/AudD.csproj`: package metadata and `<Version>`
- `tests/AudD.Tests/Unit/`: xUnit tests; HTTP goes to a local WireMock server or a stub `HttpMessageHandler`
- `tests/AudD.Tests/ContractTests.cs`: response parsing checked against fixtures from AudDMusic/audd-openapi (`Category=Contract`)
- `tests/AudD.AotSmokeTest/`: a Native AOT publish check
- `examples/`: runnable programs

## Commands

What CI runs (`.github/workflows/ci.yml`, .NET 8 SDK):

```sh
dotnet restore
dotnet build -c Release --no-restore
dotnet test -c Release --no-build --verbosity normal --filter 'Category!=Contract'
```

The AOT job publishes and runs the smoke test:

```sh
dotnet publish tests/AudD.AotSmokeTest -c Release -r linux-x64 -p:PublishAot=true
./tests/AudD.AotSmokeTest/bin/Release/net8.0/linux-x64/publish/AudD.AotSmokeTest
```

Contract tests (`.github/workflows/contract.yml`) need a checkout of https://github.com/AudDMusic/audd-openapi:

```sh
AUDD_OPENAPI_FIXTURES=../audd-openapi/fixtures dotnet test --filter 'Category=Contract'
```

## Tests and the live API

- Tests must not call the live API. Use a local WireMock server or a stub `HttpMessageHandler`, as the tests in `tests/AudD.Tests/Unit/` do.
- Never put a real API token in code, tests, fixtures or docs. Use `your-api-token`.

## Conventions a change must keep

- Parsing never throws on a missing or wrong-typed field: a convertible value is coerced, anything else degrades to `null` (or to an empty string or list, if the property can't be `null`) and the rest of the result survives. Exceptions come only from `status: error` responses, undecodable JSON, transport failures and invalid caller input. `ResponseHardeningTests.cs` and `CoercionTests.cs` cover this; extend them when you add a field.
- A model property that can't be `null` needs a field of its own that turns `null` into an empty value, as `RecognitionResult.Timecode` has: the generated JSON code sets an `init` property to `null` when the response doesn't have it, whatever its initial value is. `ModelNullabilityTests.cs` checks all models.
- `RecognizeAsync` returns `null` when the request succeeded and no song matched. That is not an error.
- Type names use `AudD` casing (`AudD`, `AudDException`, `AudDEvent`), never `Audd`.
- The library builds with `TreatWarningsAsErrors`, nullable reference types on, and is AOT- and trim-compatible on net8.0: serialize through `AudDJsonContext`, not reflection, so the AOT job keeps passing.
- Models keep `Extras` for server fields outside the typed surface; calls take `extraParameters` for form fields the typed parameters don't cover.
- Retries follow the classes in the README's Configuration section; `CustomCatalog.AddAsync` is never retried automatically.
- `onEvent` events never carry the API token or the request bytes.
- README.md is the full reference and is packed into the NuGet package. Update it when the public API changes.
- The version is in `AudD.csproj` and `Version.cs`. Pushing a `v*` tag runs `.github/workflows/release.yml`, which packs and publishes to NuGet. Don't tag or publish unless asked.

## Using this SDK in another project

```sh
dotnet add package AudD
```

From the README:

```csharp
var audd = new AudD.AudD("your-api-token");
var result = await audd.RecognizeAsync("https://audd.tech/example.mp3");
if (result is not null)
{
    Console.WriteLine($"{result.Artist} — {result.Title}");
}
```

- The client class `AudD` lives in the namespace `AudD`, so C# code names it in full as `AudD.AudD`.
- `AudD.AudD.FromEnvironment()` reads the token from `AUDD_API_TOKEN`. Get a token at https://dashboard.audd.io.
- For long files (full songs, videos, broadcasts, DJ sets) use the enterprise endpoint. It counts one request per 12 seconds of audio, so always pass `limit` while developing:

  ```csharp
  var matches = await audd.RecognizeEnterpriseAsync(
      new FileInfo("/path/to/broadcast.mp3"),
      limit: 1);
  ```

- Full docs: https://docs.audd.io/sdks/dotnet (markdown: https://docs.audd.io/sdks/dotnet.md). Guide for agents adding AudD to a project: https://docs.audd.io/AGENTS.md
