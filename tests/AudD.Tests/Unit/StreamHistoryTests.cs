using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using AudD;
using Xunit;

namespace AudD.Tests.Unit;

/// <summary>
/// Stored plays and airplay reports: <c>PlaysAsync</c>, <c>PlaysPageAsync</c>, <c>ReportAsync</c> and
/// <c>ReportFileAsync</c>. Every request goes to a stub that gives recorded answers.
/// </summary>
public class StreamHistoryTests
{
    private const string FirstPlay = """
        {"play_id": "pl_47960ecf3bd0259a", "start_time": 1797762703, "radio_id": 7,
         "timestamp": "2026-12-20 10:31:43", "play_length": 111, "results": [
          {"score": 100, "artist": "Alan Walker, A$AP Rocky", "title": "Live Fast (PUBGM)", "album": "Live Fast (PUBGM)",
           "release_date": "2019-07-25", "label": "MER Recordings", "timecode": "00:42", "song_link": "https://lis.tn/LiveFastPUBGM"},
          {"score": 80, "artist": "Somebody Else", "title": "Live Fast (Cover)", "timecode": "00:42"}]}
        """;

    private const string SecondPlay = """
        {"play_id": "pl_1c05a7e2f4b8d913", "start_time": 1797762962, "radio_id": 8,
         "timestamp": "2026-12-20 10:36:02", "play_length": null, "results": [
          {"score": 87, "artist": "Alan Walker, A$AP Rocky", "title": "Live Fast (PUBGM)", "album": "Live Fast (PUBGM)",
           "release_date": "2019-07-25", "label": "MER Recordings", "timecode": "00:09", "song_link": "https://lis.tn/LiveFastPUBGM",
           "isrc": "NOG841903010", "upc": "886447859193"}]}
        """;

    private const string ThirdPlay = """
        {"play_id": "pl_5e21bb07c96f3a48", "start_time": 1797763215, "radio_id": 7,
         "timestamp": "2026-12-20 10:40:15", "play_length": 187, "results": [{"score": 100, "timecode": "00:31", "audio_id": 146}]}
        """;

    private const string FirstRow = """
        {"radio_id": 7, "date": "2026-12-20", "artist": "Alan Walker, A$AP Rocky", "title": "Live Fast (PUBGM)",
         "album": "Live Fast (PUBGM)", "label": "MER Recordings", "isrc": "", "upc": "", "plays": 14, "play_length": 1554}
        """;

    private const string SecondRow = """
        {"radio_id": 7, "date": "2026-12-20", "artist": "", "title": "", "album": "", "label": "", "isrc": "", "upc": "",
         "audio_id": 146, "plays": 2, "play_length": 374}
        """;

    private const string ThirdRow = """
        {"radio_id": 8, "date": "2026-12-20", "artist": "Alan Walker, A$AP Rocky", "title": "Live Fast (PUBGM)",
         "album": "Live Fast (PUBGM)", "label": "MER Recordings", "isrc": "NOG841903010", "upc": "886447859193",
         "plays": 3, "play_length": 0}
        """;

    private const string Rows = "{\"rows\": [" + FirstRow + "," + SecondRow + "," + ThirdRow + "]}";
    private const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static readonly byte[] Csv = Encoding.UTF8.GetBytes(
        "radio_id,date,artist,title,album,label,isrc,upc,audio_id,plays,play_length\r\n7,2026-12-20,Björk,\"Army of Me, live\",,,,,,14,1554\r\n");

    /// <summary>Not a text in any encoding.</summary>
    private static readonly byte[] Xlsx = { 0x50, 0x4B, 0x03, 0x04, 0xFF, 0xFE, 0x00, 0x0D, 0x0A, 0x80 };

    private static readonly DateTimeOffset Start = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero); // 1797724800
    private static readonly DateTimeOffset End = Start.AddDays(1); // 1797811200

    public static TheoryData<string> Methods => new() { "plays", "page", "report", "file" };

    // ---- One page of plays ----

    [Fact]
    public async Task PlaysPage_ReturnsTypedPlays()
    {
        var api = new FakeApi(Page("\"abc\"", FirstPlay, SecondPlay, ThirdPlay));
        var page = await api.Streams.PlaysPageAsync([7, 8], Start, End, order: "desc", limit: 3);

        Assert.Equal(new[] { "POST https://api.audd.io/getStreamPlays/" }, api.Urls);
        Assert.Equal(new[] { "from_time=1797724800 limit=3 order=desc radio_id=7,8 to_time=1797811200" }, api.Asked);
        Assert.Equal("abc", page.NextCursor);
        Assert.Empty(page.Extras);
        Assert.Equal(3, page.Plays.Count);

        var first = page.Plays[0];
        Assert.Equal("pl_47960ecf3bd0259a", first.PlayId);
        Assert.Equal(1797762703, first.StartTime);
        Assert.Equal(7, first.RadioId);
        Assert.Equal("2026-12-20 10:31:43", first.Timestamp);
        Assert.Equal(111, first.PlayLength);
        Assert.Equal("Alan Walker, A$AP Rocky", first.Song.Artist);
        Assert.Equal("Live Fast (PUBGM)", first.Song.Title);
        Assert.Equal("2019-07-25", first.Song.ReleaseDate);
        Assert.Equal("https://lis.tn/LiveFastPUBGM", first.Song.SongLink);
        Assert.Equal("Live Fast (Cover)", Assert.Single(first.Alternatives).Title);
        Assert.Empty(first.Extras); // PlayId and StartTime aren't unknown fields
        Assert.Equal(FirstPlay, first.RawResponse.GetRawText()); // exactly as the API sent it

        var second = page.Plays[1];
        Assert.Null(second.PlayLength);
        Assert.Equal("NOG841903010", second.Song.Isrc);
        Assert.Equal("886447859193", second.Song.Upc);
        Assert.Empty(second.Alternatives);

        var third = page.Plays[2];
        Assert.Equal(146, third.Song.AudioId);
        Assert.Equal("", third.Song.Artist);
    }

    [Fact]
    public async Task PlaysPage_SendsOnlyWhatWasGiven()
    {
        var api = new FakeApi(Page("null"), Page("null"), Page("null"));
        var page = await api.Streams.PlaysPageAsync();
        Assert.Empty(page.Plays);
        Assert.Null(page.NextCursor);
        await api.Streams.PlaysPageAsync(cursor: "abc");
        await api.Streams.PlaysPageAsync(limit: 5, toTime: End);
        Assert.Equal(new[] { "", "cursor=abc", "limit=5 to_time=1797811200" }, api.Asked);
    }

    [Fact]
    public async Task PlaysPage_ReadsWrongTypes()
    {
        const string Odd = """
            {"play_id": 5, "start_time": "1797762703", "radio_id": "7", "timestamp": 1, "play_length": "long",
             "results": ["no song", {"score": "87", "artist": 50, "title": ["x"]}], "new_field": {"a": 1}}
            """;
        var api = new FakeApi(
            Success("{\"plays\": [\"no play\", " + Odd + ", {\"play_id\": null, \"start_time\": {}}], \"next_cursor\": 6, \"total\": 2}"),
            Success("{\"plays\": \"none\", \"next_cursor\": {}}"), Success("null"), Success("[1]"), Success("\"x\""));

        var page = await api.Streams.PlaysPageAsync();
        Assert.Equal("6", page.NextCursor);
        Assert.Equal(2, Assert.Single(page.Extras).Value.GetInt32());
        Assert.Equal(2, page.Plays.Count); // an entry that isn't an object is skipped

        var odd = page.Plays[0];
        Assert.Equal("5", odd.PlayId);
        Assert.Equal(1797762703, odd.StartTime);
        Assert.Equal(7, odd.RadioId);
        Assert.Equal("1", odd.Timestamp);
        Assert.Null(odd.PlayLength);
        Assert.Equal(87, odd.Song.Score);
        Assert.Equal("50", odd.Song.Artist);
        Assert.Equal("", odd.Song.Title);
        Assert.Equal("new_field", Assert.Single(odd.Extras).Key);
        Assert.Equal(1, odd.Extras["new_field"].GetProperty("a").GetInt32());

        var empty = page.Plays[1]; // a play without a song isn't dropped
        Assert.Equal("", empty.PlayId);
        Assert.Null(empty.StartTime);
        Assert.Equal("", empty.Song.Title);
        Assert.Empty(empty.Alternatives);
        Assert.Empty(empty.Extras);

        for (var i = 0; i < 4; i++)
        {
            page = await api.Streams.PlaysPageAsync();
            Assert.Empty(page.Plays);
            Assert.Null(page.NextCursor);
        }
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData(null)]
    public async Task JsonIsReadWithAnyContentType(string? type)
    {
        // Only the report as a file depends on the content type.
        var page = Encoding.UTF8.GetBytes("{\"status\": \"success\", \"result\": {\"plays\": [" + FirstPlay + "]}}");
        var rows = Encoding.UTF8.GetBytes("{\"status\": \"success\", \"result\": " + Rows + "}");
        var api = new FakeApi(FileOf(page, type), FileOf(rows, type));
        Assert.Single((await api.Streams.PlaysPageAsync()).Plays);
        Assert.Equal(3, (await api.Streams.ReportAsync(Start, End)).Count);
    }

    [Fact]
    public async Task APlay_CanBeUsedWhereAMatchIsExpected()
    {
        static string? TitleOf(StreamCallbackMatch match) => match.Song.Title;

        var api = new FakeApi(Page("null", FirstPlay.Replace("\"radio_id\"", "\"new_field\": 1, \"radio_id\"")));
        var play = Assert.Single((await api.Streams.PlaysPageAsync()).Plays);
        Assert.Equal("Live Fast (PUBGM)", TitleOf(play));

        // The match has everything that the play has, and the play everything that a match can have.
        StreamCallbackMatch match = play;
        Assert.Single(match.Extras);
        foreach (var property in typeof(StreamCallbackMatch).GetProperties())
        {
            Assert.Equal(typeof(StreamPlay).GetProperty(property.Name)!.GetValue(play), property.GetValue(match));
        }
        Assert.DoesNotContain("RawResponse", JsonSerializer.Serialize(play));
    }

    [Fact]
    public async Task APlay_HasItsOwnCopyOfTheJson()
    {
        // Without a copy, one play that somebody keeps would keep its whole page in memory.
        var document = typeof(JsonElement).GetField("_parent", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var page = await new FakeApi(Page("null", FirstPlay, SecondPlay)).Streams.PlaysPageAsync();
        Assert.NotSame(document.GetValue(page.Plays[0].RawResponse), document.GetValue(page.Plays[1].RawResponse));
    }

    // ---- Times and streams ----

    [Fact]
    public async Task Times_AreSentInWholeSeconds()
    {
        var local = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Local);
        DateTimeOffset? given = Start;
        DateTimeOffset? missing = null;
        var number = 1797724800;
        foreach (var (time, seconds) in new (UnixTime?, long?)[]
        {
            (Start, 1797724800),
            (new DateTimeOffset(2026, 12, 20, 1, 30, 0, TimeSpan.FromMinutes(90)), 1797724800),
            (Start.AddMilliseconds(999), 1797724800),
            (DateTimeOffset.UnixEpoch, 0), // 1970 is a time like any other
            (DateTimeOffset.UnixEpoch.AddMilliseconds(-1500), -2),
            (new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(999), 1797724800),
            (local, new DateTimeOffset(local).ToUnixTimeSeconds()),
            (1797724800, 1797724800),
            (number, 1797724800),
            (100_000_000_000, 100_000_000_000),
            (given, 1797724800),
            (missing, null),
        })
        {
            var api = new FakeApi(Page("null"));
            await api.Streams.PlaysPageAsync(fromTime: time, toTime: time);
            Assert.Equal(seconds is null ? "" : $"from_time={seconds} to_time={seconds}", Assert.Single(api.Asked));
        }
    }

    [Fact]
    public void ATimeWithoutATimeZone_IsRefusedAtOnce()
    {
        var api = new FakeApi();
        foreach (var (parameter, call) in CallsWith(api.Streams, new DateTime(2026, 12, 20)))
        {
            var refused = Assert.Throws<ArgumentException>(call);
            Assert.Equal(parameter, refused.ParamName);
            Assert.Contains("2026-12-20T00:00:00 has no time zone", refused.Message);
            Assert.Contains("DateTimeOffset", refused.Message);
            Assert.Contains("DateTimeKind.Utc", refused.Message);
        }
        Assert.Empty(api.Asked);
    }

    [Theory]
    [InlineData(1797724800000)]
    [InlineData(100_000_000_001)]
    public void ATimeInMilliseconds_IsRefusedAtOnce(long milliseconds)
    {
        var api = new FakeApi();
        foreach (var (parameter, call) in CallsWith(api.Streams, milliseconds))
        {
            var refused = Assert.Throws<ArgumentException>(call);
            Assert.Equal(parameter, refused.ParamName);
            Assert.Contains("Is it in milliseconds?", refused.Message);
            Assert.Contains($"DateTimeOffset.FromUnixTimeMilliseconds({milliseconds})", refused.Message);
        }
        Assert.Empty(api.Asked);
    }

    [Fact]
    public void AnEmptyListOfStreams_IsRefusedAtOnce()
    {
        var api = new FakeApi();
        var none = new List<long>();
        foreach (var call in new Action[]
        {
            () => api.Streams.PlaysAsync(none),
            () => api.Streams.PlaysPageAsync(none),
            () => api.Streams.ReportAsync(Start, End, none),
            () => api.Streams.ReportFileAsync(Start, End, "csv", none),
        })
        {
            var refused = Assert.Throws<ArgumentException>(call);
            Assert.Equal("radioIds", refused.ParamName);
            Assert.Contains("list is empty", refused.Message);
        }
        Assert.Empty(api.Asked);
    }

    [Fact]
    public async Task OneStream_IsSentLikeAListWithOne()
    {
        var extra = new Dictionary<string, string> { ["new"] = "1" };
        var api = new FakeApi(
            Page("null"), Page("null"), Page("null"), Page("null"), Success(Rows), Success(Rows), CsvFile(), CsvFile());
        await ReadAll(api.Streams.PlaysAsync(7, Start, End, "desc", 5, extra));
        await ReadAll(api.Streams.PlaysAsync([7], Start, End, "desc", 5, extra));
        await api.Streams.PlaysPageAsync(7, Start, End, "desc", 5, "abc", extra);
        await api.Streams.PlaysPageAsync([7], Start, End, "desc", 5, "abc", extra);
        await api.Streams.ReportAsync(Start, End, 7, "song", "Asia/Tokyo", extra);
        await api.Streams.ReportAsync(Start, End, [7], "song", "Asia/Tokyo", extra);
        await api.Streams.ReportFileAsync(Start, End, "csv", 7, "song", "Asia/Tokyo", extra);
        await api.Streams.ReportFileAsync(Start, End, "csv", [7], "song", "Asia/Tokyo", extra);

        var expected = new[]
        {
            "from_time=1797724800 limit=5 new=1 order=desc radio_id=7 to_time=1797811200",
            "cursor=abc from_time=1797724800 limit=5 new=1 order=desc radio_id=7 to_time=1797811200",
            "from_time=1797724800 group_by=song new=1 radio_id=7 timezone=Asia/Tokyo to_time=1797811200",
            "format=csv from_time=1797724800 group_by=song new=1 radio_id=7 timezone=Asia/Tokyo to_time=1797811200",
        };
        Assert.Equal(expected.SelectMany(fields => new[] { fields, fields }), api.Asked);
    }

    [Fact]
    public async Task Numbers_DoNotDependOnTheCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        CultureInfo.CurrentCulture = culture;
        var api = new FakeApi(Page("null"));
        await api.Streams.PlaysPageAsync([-7, -8], -5, -4, limit: -1);
        Assert.Equal(new[] { "from_time=-5 limit=-1 radio_id=-7,-8 to_time=-4" }, api.Asked);
    }

    // ---- All the plays ----

    [Fact]
    public async Task Plays_GoesThroughAllPages()
    {
        var api = new FakeApi(Page("\"one\"", FirstPlay, SecondPlay), Page("\"two\""), Page("null", ThirdPlay));
        var streams = new List<long> { 7, 8 };
        var plays = api.Streams.PlaysAsync(streams, Start, End, pageSize: 2);
        streams.Clear(); // a change after the call has no effect
        Assert.Empty(api.Asked); // the first request is sent when the first play is read

        await using var reader = plays.GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal("pl_47960ecf3bd0259a", reader.Current.PlayId);
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal("pl_1c05a7e2f4b8d913", reader.Current.PlayId);
        Assert.Single(api.Asked); // the next page is requested when it's needed

        Assert.True(await reader.MoveNextAsync()); // an empty page with a cursor isn't the end
        Assert.Equal("pl_5e21bb07c96f3a48", reader.Current.PlayId);
        Assert.False(await reader.MoveNextAsync());
        Assert.Equal(new[]
        {
            "from_time=1797724800 limit=2 order=asc radio_id=7,8 to_time=1797811200",
            "cursor=one limit=2",
            "cursor=two limit=2",
        }, api.Asked);
    }

    [Theory]
    [InlineData("""{"plays": [], "next_cursor": null}""")]
    [InlineData("""{"plays": [], "next_cursor": ""}""")]
    [InlineData("""{"plays": []}""")]
    public async Task Plays_EndsWithoutACursor(string result)
    {
        var api = new FakeApi(Success(result), Success(result));
        Assert.Empty(await ReadAll(api.Streams.PlaysAsync()));
        Assert.Empty(await ReadAll(api.Streams.PlaysAsync(toTime: End, order: "desc")));
        Assert.Equal(new[] { "limit=100 order=asc", "limit=100 order=desc to_time=1797811200" }, api.Asked);
    }

    [Fact]
    public async Task Plays_StopsWithTheLoop()
    {
        var api = new FakeApi(Page("\"one\"", FirstPlay, SecondPlay));
        await foreach (var play in api.Streams.PlaysAsync())
        {
            Assert.Equal("pl_47960ecf3bd0259a", play.PlayId);
            break;
        }
        Assert.Single(api.Asked);
    }

    [Fact]
    public async Task Plays_CanBeReadTwice()
    {
        var api = new FakeApi(
            Page("\"one\"", FirstPlay), Page("null", SecondPlay), Page("\"one\"", FirstPlay), Page("null", SecondPlay));
        var plays = api.Streams.PlaysAsync(7);
        Assert.Equal(new[] { "pl_47960ecf3bd0259a", "pl_1c05a7e2f4b8d913" }, await ReadAll(plays));
        Assert.Equal(new[] { "pl_47960ecf3bd0259a", "pl_1c05a7e2f4b8d913" }, await ReadAll(plays));
        Assert.Equal(api.Asked.Take(2), api.Asked.Skip(2));
    }

    [Fact]
    public async Task Plays_StopsAtAnError()
    {
        var api = new FakeApi(Page("\"one\"", FirstPlay), Error(900, "The token is not active."));
        var read = new List<string>();
        await Assert.ThrowsAsync<AudDAuthenticationException>(async () =>
        {
            await foreach (var play in api.Streams.PlaysAsync()) read.Add(play.PlayId);
        });
        Assert.Equal(new[] { "pl_47960ecf3bd0259a" }, read);
    }

    [Fact]
    public async Task Plays_UsesTheCurrentToken()
    {
        var api = new FakeApi(Page("\"one\"", FirstPlay), Page("null", SecondPlay));
        await foreach (var _ in api.Streams.PlaysAsync()) api.Client.SetApiToken("second-token");
        Assert.Equal(new[] { "first-token", "second-token" }, api.Tokens);
    }

    [Fact]
    public async Task Plays_WithCancellation_StopsTheRequest()
    {
        using var stop = new CancellationTokenSource();
        var api = new FakeApi(Page("\"one\"", FirstPlay), Hangs);
        var read = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in api.Streams.PlaysAsync().WithCancellation(stop.Token))
            {
                read++;
                stop.CancelAfter(50);
            }
        });
        Assert.Equal(1, read);
    }

    // ---- Long ranges ----

    [Theory]
    [InlineData("asc")]
    [InlineData("desc")]
    public async Task Plays_SplitsALongRange(string order)
    {
        // The first part has two pages, and the second part has no plays.
        var api = new FakeApi(Page("\"more\"", FirstPlay), Page("null"), Page("null"), Page("null", SecondPlay));
        var end = Start.AddDays(250).AddSeconds(5);
        Assert.Equal(
            new[] { "pl_47960ecf3bd0259a", "pl_1c05a7e2f4b8d913" },
            await ReadAll(api.Streams.PlaysAsync(7, Start, end, order, pageSize: 10)));

        var parts = new[]
        {
            $"from_time=1797724800 limit=10 order={order} radio_id=7 to_time=1805500800",
            $"from_time=1805500800 limit=10 order={order} radio_id=7 to_time=1813276800",
            $"from_time=1813276800 limit=10 order={order} radio_id=7 to_time=1819324805",
        };
        if (order == "desc") Array.Reverse(parts);
        Assert.Equal(new[] { parts[0], "cursor=more limit=10", parts[1], parts[2] }, api.Asked);
    }

    [Theory]
    [InlineData(90, 5, 1)]
    [InlineData(91, 0, 1)]
    [InlineData(91, 1, 2)]
    [InlineData(180, 5, 2)]
    [InlineData(181, 0, 2)]
    [InlineData(181, 1, 3)]
    public async Task Plays_SplitsOnlyWhatIsTooLong(int days, int seconds, int parts)
    {
        foreach (var order in new[] { "asc", "desc" })
        {
            var api = new FakeApi(Enumerable.Repeat(Page("null"), parts).ToArray());
            api.Streams.Clock = () => Start.AddDays(days).AddSeconds(seconds).AddMilliseconds(999);
            await ReadAll(api.Streams.PlaysAsync(fromTime: Start, order: order));

            const long Part = 90 * 86_400;
            var expected = Enumerable.Range(0, parts).Select(i => 1797724800 + i * Part).Select(begin =>
                begin == 1797724800 + (parts - 1) * Part
                    ? $"from_time={begin} limit=100 order={order}" // the server knows when it's now
                    : $"from_time={begin} limit=100 order={order} to_time={begin + Part}");
            Assert.Equal(order == "asc" ? expected : expected.Reverse(), api.Asked);
        }
    }

    [Fact]
    public async Task Plays_UntilNow_UsesTheClock()
    {
        var api = new FakeApi(Page("null"), Page("null"), Page("null"));
        await ReadAll(api.Streams.PlaysAsync(fromTime: DateTime.UtcNow.AddDays(-90)));
        Assert.Single(api.Asked);
        await ReadAll(api.Streams.PlaysAsync(fromTime: DateTime.UtcNow.AddDays(-92)));
        Assert.Equal(3, api.Asked.Count);
    }

    [Fact]
    public void Plays_RefusesMoreThanAHundredYears()
    {
        var api = new FakeApi();
        api.Streams.Clock = () => Start;
        var longAgo = Start.AddDays(-36_525);
        api.Streams.PlaysAsync(fromTime: longAgo, toTime: Start);
        api.Streams.PlaysAsync(fromTime: longAgo);
        foreach (var call in new Action[]
        {
            () => api.Streams.PlaysAsync(fromTime: longAgo, toTime: Start.AddSeconds(1)),
            () => api.Streams.PlaysAsync(fromTime: longAgo.AddSeconds(-1)),
        })
        {
            var refused = Assert.Throws<ArgumentException>(call);
            Assert.Contains("more than 100 years", refused.Message);
            Assert.Contains("leave out toTime", refused.Message);
        }
        Assert.Empty(api.Asked);
    }

    [Theory]
    [InlineData("page")]
    [InlineData("report")]
    [InlineData("file")]
    public async Task OtherMethods_LeaveALongRangeToTheApi(string method)
    {
        var api = new FakeApi(Error(612, "From `from_time` to `to_time` can be at most 92 days."));
        var refused = await Assert.ThrowsAsync<AudDInvalidRequestException>(
            () => Call(method, api.Streams, Start, Start.AddDays(400)));
        Assert.Equal(612, refused.ErrorCode);
        Assert.Contains("from_time=1797724800", Assert.Single(api.Asked));
        Assert.Contains("to_time=1832284800", api.Asked[0]);
    }

    // ---- Extra parameters ----

    [Fact]
    public async Task ExtraParameters_GoWithEveryRequestForPlays()
    {
        var extra = new Dictionary<string, string> { ["new"] = "1", ["radio_id"] = "9", ["limit"] = "5" };
        var api = new FakeApi(Page("\"one\""), Page("null"));
        var plays = api.Streams.PlaysAsync(7, extraParameters: extra);
        extra.Clear(); // a change after the call has no effect
        await ReadAll(plays);
        Assert.Equal(new[] { "limit=100 new=1 order=asc radio_id=7", "cursor=one limit=100 new=1" }, api.Asked);

        api = new FakeApi(Page("null"), Page("null"));
        await ReadAll(api.Streams.PlaysAsync(7, Start, Start.AddDays(100), extraParameters: new Dictionary<string, string> { ["new"] = "1" }));
        Assert.Equal(new[]
        {
            "from_time=1797724800 limit=100 new=1 order=asc radio_id=7 to_time=1805500800",
            "from_time=1805500800 limit=100 new=1 order=asc radio_id=7 to_time=1806364800",
        }, api.Asked);
    }

    [Fact]
    public async Task ExtraParameters_LeaveTheRangeToTheCursor()
    {
        var extra = new Dictionary<string, string>
        {
            ["new"] = "1", ["radio_id"] = "9", ["from_time"] = "5", ["to_time"] = "6", ["order"] = "up", ["cursor"] = "zero",
        };
        var api = new FakeApi(Page("\"one\""), Page("null"));
        await ReadAll(api.Streams.PlaysAsync(extraParameters: extra));
        Assert.Equal(new[]
        {
            "cursor=zero from_time=5 limit=100 new=1 order=asc radio_id=9 to_time=6",
            "cursor=one limit=100 new=1",
        }, api.Asked);
        Assert.Equal(6, extra.Count); // your dictionary stays as it was
    }

    [Fact]
    public async Task ExtraParameters_OfTheOtherMethods()
    {
        var extra = new Dictionary<string, string>
        {
            ["new"] = "1", ["radio_id"] = "9", ["from_time"] = "5", ["order"] = "desc", ["timezone"] = "Asia/Tokyo", ["format"] = "json",
        };
        var api = new FakeApi(Page("null"), Success(Rows), CsvFile());
        await api.Streams.PlaysPageAsync(7, cursor: "abc", extraParameters: extra);
        await api.Streams.ReportAsync(Start, End, timeZone: "Europe/Berlin", extraParameters: extra);
        await api.Streams.ReportFileAsync(Start, End, "csv", 7, extraParameters: extra);
        Assert.Equal(new[]
        {
            "cursor=abc format=json from_time=5 new=1 order=desc radio_id=7 timezone=Asia/Tokyo",
            "format=json from_time=1797724800 new=1 order=desc radio_id=9 timezone=Europe/Berlin to_time=1797811200",
            "format=csv from_time=1797724800 new=1 order=desc radio_id=7 timezone=Asia/Tokyo to_time=1797811200",
        }, api.Asked);
    }

    // ---- The report ----

    [Fact]
    public async Task Report_ReturnsTypedRows()
    {
        var api = new FakeApi(Success(Rows), Success(Rows));
        var rows = await api.Streams.ReportAsync(Start, End, [7, 8], groupBy: "stream,song,day", timeZone: "Europe/Berlin");
        await api.Streams.ReportAsync(Start, End);
        Assert.Equal("POST https://api.audd.io/getStreamReport/", api.Urls[0]);
        Assert.Equal(new[]
        {
            "from_time=1797724800 group_by=stream,song,day radio_id=7,8 timezone=Europe/Berlin to_time=1797811200",
            "from_time=1797724800 to_time=1797811200",
        }, api.Asked);

        Assert.Equal(3, rows.Count);
        Assert.Equal(7, rows[0].RadioId);
        Assert.Equal("2026-12-20", rows[0].Date);
        Assert.Equal("Alan Walker, A$AP Rocky", rows[0].Artist);
        Assert.Equal("Live Fast (PUBGM)", rows[0].Title);
        Assert.Equal("Live Fast (PUBGM)", rows[0].Album);
        Assert.Equal("MER Recordings", rows[0].Label);
        Assert.Equal("", rows[0].Isrc);
        Assert.Null(rows[0].AudioId);
        Assert.Equal(14, rows[0].Plays);
        Assert.Equal(1554, rows[0].PlayLength);
        Assert.Equal(146, rows[1].AudioId);
        Assert.Equal("NOG841903010", rows[2].Isrc);
        Assert.Equal("886447859193", rows[2].Upc);
        Assert.All(rows, row => Assert.Empty(row.Extras));
    }

    [Fact]
    public async Task Report_ReadsWrongTypes()
    {
        const string Odd = """
            {"radio_id": "8", "date": 20261220, "artist": null, "title": ["x"], "upc": 886447859193, "audio_id": "x",
             "plays": "3", "play_length": null, "new_field": "n"}
            """;
        var api = new FakeApi(
            Success("{\"rows\": [\"no row\", " + Odd + ", null, {}]}"),
            Success("{\"rows\": []}"), Success("{\"rows\": 5}"), Success("{}"), Success("null"), Success("[1]"));

        var rows = await api.Streams.ReportAsync(Start, End);
        Assert.Equal(2, rows.Count); // an entry that isn't an object is skipped
        Assert.Equal(8, rows[0].RadioId);
        Assert.Equal("20261220", rows[0].Date);
        Assert.Equal("", rows[0].Artist);
        Assert.Equal("", rows[0].Title);
        Assert.Equal("886447859193", rows[0].Upc);
        Assert.Null(rows[0].AudioId);
        Assert.Equal(3, rows[0].Plays);
        Assert.Equal(0, rows[0].PlayLength);
        Assert.Equal("new_field", Assert.Single(rows[0].Extras).Key);
        Assert.Equal("n", rows[0].Extras["new_field"].GetString());

        var empty = rows[1];
        Assert.Null(empty.RadioId);
        Assert.Null(empty.Date);
        Assert.All(new[] { empty.Artist, empty.Title, empty.Album, empty.Label, empty.Isrc, empty.Upc }, text => Assert.Equal("", text));
        Assert.Equal(0, empty.Plays);

        for (var i = 0; i < 5; i++) Assert.Empty(await api.Streams.ReportAsync(Start, End));
    }

    // ---- The report as a file ----

    [Fact]
    public async Task ReportFile_ReturnsTheBytesAndTheName()
    {
        var api = new FakeApi(
            CsvFile("attachment; filename=\"audd-airplay-20261220-20261220.csv\""), FileOf(Xlsx, XlsxType, disposition: null));
        var csv = await api.Streams.ReportFileAsync(Start, End, "csv");
        Assert.Equal(Csv, csv.Content);
        Assert.Equal("audd-airplay-20261220-20261220.csv", csv.FileName);
        Assert.Equal("StreamReportFile { Content = System.Byte[], FileName = audd-airplay-20261220-20261220.csv }", csv.ToString());

        var xlsx = await api.Streams.ReportFileAsync(Start, End, "xlsx", [7, 8], groupBy: "song", timeZone: "Europe/Berlin");
        Assert.Equal(Xlsx, xlsx.Content);
        Assert.Equal("audd-airplay.xlsx", xlsx.FileName);

        Assert.Equal("POST https://api.audd.io/getStreamReport/", api.Urls[0]);
        Assert.Equal(new[]
        {
            "format=csv from_time=1797724800 to_time=1797811200",
            "format=xlsx from_time=1797724800 group_by=song radio_id=7,8 timezone=Europe/Berlin to_time=1797811200",
        }, api.Asked);
    }

    [Theory]
    [InlineData("attachment; filename=plain.csv", "plain.csv")]
    [InlineData("attachment; filename=\"../../etc/name.csv\"", "name.csv")]
    [InlineData("attachment; filename=\"C:\\reports\\name.csv\"", "name.csv")]
    [InlineData("attachment; filename=\"/tmp\\mixed/up\\name.csv\"", "name.csv")]
    [InlineData("attachment; filename=\"..\"", "audd-airplay.csv")]
    [InlineData("attachment; filename=\" . \"", "audd-airplay.csv")]
    [InlineData("attachment; filename=\"reports/\"", "audd-airplay.csv")]
    [InlineData("attachment; filename=\"\"", "audd-airplay.csv")]
    [InlineData("attachment; filename=../name.csv", "audd-airplay.csv")] // not a valid header
    [InlineData("attachment", "audd-airplay.csv")]
    [InlineData(";;;", "audd-airplay.csv")]
    public async Task ReportFile_TheNameHasNoFolder(string disposition, string name)
    {
        var file = await new FakeApi(CsvFile(disposition)).Streams.ReportFileAsync(Start, End, "csv");
        Assert.Equal(name, file.FileName);
        Assert.Equal(Csv, file.Content);
    }

    [Fact]
    public async Task ReportFile_OnlyAFileIsAFile()
    {
        const string WebPage = "<html>Sign in to this network</html>";
        foreach (var (what, answer, expected) in new (string, Answer, Type)[]
        {
            ("an error of the API", Error(612, "at most 92 days"), typeof(AudDInvalidRequestException)),
            ("an error with an HTTP status", Error(906, "wrong `timezone`", 400), typeof(AudDInvalidRequestException)),
            ("JSON without an error", Success(Rows), typeof(AudDSerializationException)),
            ("JSON in capitals", FileOf(Encoding.UTF8.GetBytes("{\"status\": \"success\"}"), "APPLICATION/JSON"), typeof(AudDSerializationException)),
            ("JSON that ends too early", FileOf(Encoding.UTF8.GetBytes("{\"status\": \"succ"), "application/json"), typeof(AudDSerializationException)),
            ("a web page", FileOf(Encoding.UTF8.GetBytes(WebPage), "text/html; charset=utf-8"), typeof(AudDSerializationException)),
            ("no content type", FileOf(Csv, type: null), typeof(AudDSerializationException)),
            ("HTTP 404", FileOf(Csv, "text/csv", status: 404), typeof(AudDServerException)),
        })
        {
            var api = new FakeApi(answer);
            var error = await Record.ExceptionAsync(() => api.Streams.ReportFileAsync(Start, End, "csv"));
            Assert.True(expected.IsInstanceOfType(error), $"{what}: {error}");
            Assert.Equal(AudDEventKind.Exception, api.Events[^1].Kind);
            if (what == "a web page") Assert.Equal(WebPage, ((AudDSerializationException)error!).RawText);
            if (what == "JSON without an error") Assert.Contains("csv file", error!.Message);
        }
    }

    // ---- Repeating, time limits, cancellation, events ----

    [Theory]
    [MemberData(nameof(Methods))]
    public async Task Requests_AreRepeatedLikeOtherReads(string method)
    {
        var web = Encoding.UTF8.GetBytes("<html>502</html>");
        var api = new FakeApi(
            FileOf(web, "text/html", status: 429), FileOf(web, "text/html", status: 502),
            _ => throw new HttpRequestException("connection refused"), Good(method));
        await Call(method, api.Streams, Start, End, [7]);
        Assert.Equal(4, api.Asked.Count);
        Assert.Single(api.Asked.Distinct());
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public async Task Requests_HaveTheWholeTimeForEachAttempt(string method)
    {
        // The API gives up after 1 minute for plays, and after 2 minutes for a report.
        var api = new FakeApi(Hangs, Hangs, Good(method));
        Assert.Equal(TimeSpan.FromSeconds(90), api.Streams.PlaysTimeout);
        Assert.Equal(TimeSpan.FromSeconds(150), api.Streams.ReportTimeout);

        if (method is "plays" or "page") api.Streams.PlaysTimeout = TimeSpan.FromMilliseconds(250);
        else api.Streams.ReportTimeout = TimeSpan.FromMilliseconds(250);
        await Call(method, api.Streams);
        Assert.Equal(3, api.Asked.Count);
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public async Task Requests_StopWhenTheyAreCancelled(string method)
    {
        foreach (var streams in new[] { null, new long[] { 7 } })
        {
            using var stop = new CancellationTokenSource(50);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => Call(method, new FakeApi(Hangs).Streams, radioIds: streams, cancellationToken: stop.Token));
        }
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public async Task Events_AreTheOnesOfOtherCalls(string method)
    {
        var api = new FakeApi(Good(method), Error(612, "at most 92 days"));
        await Call(method, api.Streams);
        await Assert.ThrowsAsync<AudDInvalidRequestException>(() => Call(method, api.Streams));
        Assert.Equal(
            new[] { AudDEventKind.Request, AudDEventKind.Response, AudDEventKind.Request, AudDEventKind.Exception },
            api.Events.Select(e => e.Kind));
        var name = method is "plays" or "page" ? "getStreamPlays" : "getStreamReport";
        Assert.All(api.Events, e => Assert.Equal($"{name} https://api.audd.io/{name}/", $"{e.Method} {e.Url}"));
        Assert.Equal("a-request", api.Events[1].RequestId);
        Assert.Equal(200, api.Events[1].HttpStatus);
        Assert.Equal(612, api.Events[3].ErrorCode);
    }

    // ---- The stub ----

    private delegate Task<HttpResponseMessage> Answer(CancellationToken cancellationToken);

    private static Answer FileOf(byte[] body, string? type, string? disposition = null, int status = 200) => _ =>
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(body) };
        response.Headers.Add("X-Request-Id", "a-request");
        if (type is not null) response.Content.Headers.TryAddWithoutValidation("Content-Type", type);
        if (disposition is not null) response.Content.Headers.TryAddWithoutValidation("Content-Disposition", disposition);
        return Task.FromResult(response);
    };

    private static Answer CsvFile(string? disposition = null) => FileOf(Csv, "text/csv; charset=utf-8", disposition);

    private static Answer Json(string body, int status = 200)
        => FileOf(Encoding.UTF8.GetBytes(body), "application/json; charset=utf-8", status: status);

    private static Answer Success(string result) => Json("{\"status\": \"success\", \"result\": " + result + "}");

    private static Answer Error(int code, string message, int status = 200)
        => Json("{\"status\": \"error\", \"error\": {\"error_code\": " + code + ", \"error_message\": \"" + message + "\"}}", status);

    /// <summary>A page with these plays. The cursor is a JSON value.</summary>
    private static Answer Page(string cursor, params string[] plays)
        => Success("{\"plays\": [" + string.Join(",", plays) + "], \"next_cursor\": " + cursor + "}");

    private static async Task<HttpResponseMessage> Hangs(CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
        throw new InvalidOperationException("Nobody ended this request.");
    }

    private static Answer Good(string method) => method switch
    {
        "report" => Success(Rows),
        "file" => CsvFile(),
        _ => Page("null", FirstPlay),
    };

    private static async Task<List<string>> ReadAll(IAsyncEnumerable<StreamPlay> plays)
    {
        var ids = new List<string>();
        await foreach (var play in plays) ids.Add(play.PlayId);
        return ids;
    }

    /// <summary>Calls one of the methods, for a list of streams or for the only one in it, and reads all of its answer.</summary>
    private static Task Call(
        string method, Streams streams, UnixTime? fromTime = null, UnixTime? toTime = null, IEnumerable<long>? radioIds = null,
        CancellationToken cancellationToken = default)
    {
        var start = fromTime ?? Start;
        var end = toTime ?? End;
        if (radioIds?.Single() is { } radioId)
        {
            return method switch
            {
                "plays" => ReadAll(streams.PlaysAsync(radioId, fromTime, toTime, cancellationToken: cancellationToken)),
                "page" => streams.PlaysPageAsync(radioId, fromTime, toTime, cancellationToken: cancellationToken),
                "report" => streams.ReportAsync(start, end, radioId, cancellationToken: cancellationToken),
                _ => streams.ReportFileAsync(start, end, "csv", radioId, cancellationToken: cancellationToken),
            };
        }
        return method switch
        {
            "plays" => ReadAll(streams.PlaysAsync(fromTime: fromTime, toTime: toTime, cancellationToken: cancellationToken)),
            "page" => streams.PlaysPageAsync(fromTime: fromTime, toTime: toTime, cancellationToken: cancellationToken),
            "report" => streams.ReportAsync(start, end, cancellationToken: cancellationToken),
            _ => streams.ReportFileAsync(start, end, "csv", cancellationToken: cancellationToken),
        };
    }

    /// <summary>Each method with this time as the start, and with this time as the end. Nothing is awaited.</summary>
    private static (string Parameter, Action Call)[] CallsWith(Streams streams, UnixTime time) => new (string, Action)[]
    {
        ("fromTime", () => streams.PlaysAsync(fromTime: time)),
        ("toTime", () => streams.PlaysAsync(toTime: time)),
        ("fromTime", () => streams.PlaysPageAsync(fromTime: time)),
        ("toTime", () => streams.PlaysPageAsync(toTime: time)),
        ("fromTime", () => streams.ReportAsync(time, End)),
        ("toTime", () => streams.ReportAsync(Start, time)),
        ("fromTime", () => streams.ReportFileAsync(time, End, "csv")),
        ("toTime", () => streams.ReportFileAsync(Start, time, "csv")),
    };

    /// <summary>Gives its answers one after another, and keeps what was asked. Nothing leaves this machine.</summary>
    private sealed class FakeApi : HttpMessageHandler
    {
        private readonly Queue<Answer> _answers;

        public FakeApi(params Answer[] answers)
        {
            _answers = new Queue<Answer>(answers);
            Client = new global::AudD.AudD("first-token", maxRetries: 4, backoffFactor: 0,
                httpClient: new HttpClient(this), onEvent: Events.Add);
        }

        public global::AudD.AudD Client { get; }
        public Streams Streams => Client.Streams;

        /// <summary>The form fields of each request without the token, sorted by name: <c>limit=100 order=asc</c>.</summary>
        public List<string> Asked { get; } = new();
        public List<string> Tokens { get; } = new();
        public List<string> Urls { get; } = new();
        public List<AudDEvent> Events { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var fields = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in Assert.IsType<MultipartFormDataContent>(request.Content))
            {
                fields.Add(part.Headers.ContentDisposition!.Name!.Trim('"'), await part.ReadAsStringAsync(CancellationToken.None));
            }
            Tokens.Add(fields["api_token"]);
            fields.Remove("api_token");
            Asked.Add(string.Join(" ", fields.Select(field => $"{field.Key}={field.Value}")));
            Urls.Add($"{request.Method} {request.RequestUri}");
            return _answers.TryDequeue(out var answer)
                ? await answer(cancellationToken)
                : throw new InvalidOperationException($"Request {Asked.Count} wasn't expected: {Asked[^1]}");
        }
    }
}
