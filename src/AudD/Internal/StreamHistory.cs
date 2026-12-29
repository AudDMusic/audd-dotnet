using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace AudD.Internal;

/// <summary>Stored plays and airplay reports: form fields, time ranges and parsing.</summary>
internal static class StreamHistory
{
    private const long Day = 86_400;

    // One request can ask for at most 92 days, so a longer range is split into parts of 90 days. A rest of up
    // to a day goes into the last part: a request of its own for "the last 5 seconds" would fail if the clock
    // here is a bit fast, because that range would begin in the server's future.
    private const long Part = 90 * Day;
    private const long LastPart = 91 * Day;

    private const long HundredYears = 36_525 * Day;

    /// <summary>What the cursor stands for. The API refuses other values for it.</summary>
    private static readonly string[] InCursor = { "radio_id", "from_time", "to_time", "order" };

    /// <summary>The first request for each part of the range, in the order of the plays.</summary>
    public static List<Dictionary<string, string>> PlaysRequests(
        IEnumerable<long>? radioIds,
        UnixTime? fromTime,
        UnixTime? toTime,
        string order,
        int pageSize,
        IDictionary<string, string>? extraParameters,
        DateTimeOffset now)
    {
        var start = fromTime?.Seconds(nameof(fromTime));
        var givenEnd = toTime?.Seconds(nameof(toTime));
        var end = givenEnd ?? now.ToUnixTimeSeconds();

        // Such a range is a mistake, and it would be split into thousands of requests.
        if (end - start > HundredYears)
        {
            throw new ArgumentException(
                "From fromTime to toTime it's more than 100 years. Is one of them wrong? To get everything until now, leave out toTime.");
        }

        var shared = Fields(extraParameters, ("radio_id", Ids(radioIds)), ("order", order), ("limit", Text(pageSize)));
        var requests = new List<Dictionary<string, string>>();
        void Add(long? partStart, long? partEnd)
            => requests.Add(Fields(shared, ("from_time", Text(partStart)), ("to_time", Text(partEnd))));

        // Without a start there's one part: the comparison is false then.
        for (; end - start > LastPart; start += Part) Add(start, start + Part);
        Add(start, givenEnd);
        if (order == "desc") requests.Reverse();
        return requests;
    }

    /// <summary>The request for the page after one that was asked for with these fields.</summary>
    public static Dictionary<string, string> NextPage(Dictionary<string, string> fields, string cursor)
    {
        var next = new Dictionary<string, string>(fields) { ["cursor"] = cursor };
        foreach (var name in InCursor) next.Remove(name);
        return next;
    }

    public static Dictionary<string, string> PlaysFields(
        IEnumerable<long>? radioIds,
        UnixTime? fromTime,
        UnixTime? toTime,
        string? order,
        int? limit,
        string? cursor,
        IDictionary<string, string>? extraParameters)
        => Fields(extraParameters,
            ("radio_id", Ids(radioIds)),
            ("from_time", Text(fromTime?.Seconds(nameof(fromTime)))),
            ("to_time", Text(toTime?.Seconds(nameof(toTime)))),
            ("order", order),
            ("limit", Text(limit)),
            ("cursor", cursor));

    public static Dictionary<string, string> ReportFields(
        UnixTime fromTime,
        UnixTime toTime,
        IEnumerable<long>? radioIds,
        string? groupBy,
        string? timeZone,
        string? format,
        IDictionary<string, string>? extraParameters)
        => Fields(extraParameters,
            ("from_time", Text(fromTime.Seconds(nameof(fromTime)))),
            ("to_time", Text(toTime.Seconds(nameof(toTime)))),
            ("radio_id", Ids(radioIds)),
            ("group_by", groupBy),
            ("timezone", timeZone),
            ("format", format));

    public static StreamPlaysPage ReadPage(JsonElement body)
    {
        var page = ResultOf(body);
        var cursor = TolerantParser.CoerceToString(Take(page, "next_cursor"));
        return new StreamPlaysPage
        {
            Plays = ObjectsIn(Take(page, "plays")).Select(ReadPlay).ToList(),
            NextCursor = string.IsNullOrEmpty(cursor) ? null : cursor,
            Extras = page,
        };
    }

    public static IReadOnlyList<StreamReportRow> ReadRows(JsonElement body)
        => ObjectsIn(Take(ResultOf(body), "rows")).Select(ReadRow).ToList();

    /// <summary>The report file, or the exception for an answer that isn't one.</summary>
    public static StreamReportFile ReadFile(HttpResponseEnvelope resp, string format, ILogger logger)
    {
        if (resp.File is null)
        {
            ResponseDecoder.DecodeOrThrow(resp, logger);
            throw new AudDSerializationException($"Expected a {format} file, got JSON", resp.RawText);
        }
        // Only the name: a folder in it would be a surprise when the file is saved.
        var name = (resp.FileName ?? "").Trim('"');
        name = name[(name.LastIndexOfAny(new[] { '/', '\\' }) + 1)..].Trim('.', ' ');
        return new StreamReportFile
        {
            Content = resp.File,
            FileName = name.Length > 0 ? name : $"audd-airplay.{format}",
        };
    }

    private static StreamPlay ReadPlay(JsonElement play)
    {
        // A copy: otherwise one play that you keep would keep its whole page in memory.
        using var copy = JsonDocument.Parse(play.GetRawText());
        var raw = copy.RootElement.Clone();
        var match = raw.Deserialize(AudDJsonContext.Default.StreamCallbackMatch)!;
        var extras = new Dictionary<string, JsonElement>(match.Extras);
        return new StreamPlay
        {
            PlayId = TolerantParser.CoerceToString(Take(extras, "play_id")) ?? "",
            StartTime = TolerantParser.CoerceToInt64(Take(extras, "start_time")),
            RadioId = match.RadioId,
            Timestamp = match.Timestamp,
            PlayLength = match.PlayLength,
            Song = match.Song,
            Alternatives = match.Alternatives,
            Extras = extras,
            RawResponse = raw,
        };
    }

    private static StreamReportRow ReadRow(JsonElement row)
    {
        var fields = FieldsOf(row);
        string? TakeText(string name) => TolerantParser.CoerceToString(Take(fields, name));
        long? TakeNumber(string name) => TolerantParser.CoerceToInt64(Take(fields, name));
        return new StreamReportRow
        {
            RadioId = TakeNumber("radio_id"),
            Date = TakeText("date"),
            Artist = TakeText("artist") ?? "",
            Title = TakeText("title") ?? "",
            Album = TakeText("album") ?? "",
            Label = TakeText("label") ?? "",
            Isrc = TakeText("isrc") ?? "",
            Upc = TakeText("upc") ?? "",
            AudioId = TakeNumber("audio_id"),
            Plays = TakeNumber("plays") ?? 0,
            PlayLength = TakeNumber("play_length") ?? 0,
            Extras = fields,
        };
    }

    /// <summary>The extra parameters, and the typed ones that have a value.</summary>
    private static Dictionary<string, string> Fields(
        IDictionary<string, string>? extraParameters, params (string Name, string? Value)[] typed)
    {
        var fields = new Dictionary<string, string>(extraParameters ?? new Dictionary<string, string>());
        foreach (var (name, value) in typed)
        {
            if (value is not null) fields[name] = value;
        }
        return fields;
    }

    private static string? Ids(IEnumerable<long>? radioIds)
    {
        if (radioIds is null) return null;
        var ids = string.Join(",", radioIds.Select(id => Text(id)));
        return ids.Length > 0 ? ids : throw new ArgumentException(
            "The list is empty. Leave it out to ask for all of your streams.", nameof(radioIds));
    }

    private static string? Text(long? number) => number?.ToString(CultureInfo.InvariantCulture);

    private static Dictionary<string, JsonElement> ResultOf(JsonElement body) => FieldsOf(Take(FieldsOf(body), "result"));

    /// <summary>The fields of an object by name. None if it isn't an object.</summary>
    private static Dictionary<string, JsonElement> FieldsOf(JsonElement element)
    {
        var fields = new Dictionary<string, JsonElement>();
        if (element.ValueKind != JsonValueKind.Object) return fields;
        foreach (var field in element.EnumerateObject()) fields[field.Name] = field.Value;
        return fields;
    }

    /// <summary>Takes one field out, so that the unknown fields are left in the end.</summary>
    private static JsonElement Take(Dictionary<string, JsonElement> fields, string name)
    {
        fields.Remove(name, out var value);
        return value;
    }

    private static IEnumerable<JsonElement> ObjectsIn(JsonElement list)
        => list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.Object)
            : Enumerable.Empty<JsonElement>();
}
