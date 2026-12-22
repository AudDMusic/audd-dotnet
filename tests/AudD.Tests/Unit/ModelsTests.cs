using System.Text.Json;
using AudD;
using Xunit;

namespace AudD.Tests.Unit;

public class ModelsTests
{
    [Fact]
    public void RecognitionResult_PublicMatch_ParsesAndReportsTrue()
    {
        var json = """
        {
          "timecode":"00:56",
          "artist":"Tears For Fears",
          "title":"Everybody Wants To Rule The World",
          "song_link":"https://lis.tn/NbkVb"
        }
        """;
        var r = JsonSerializer.Deserialize<RecognitionResult>(json)!;
        Assert.False(r.IsCustomMatch);
        Assert.True(r.IsPublicMatch);
        Assert.Equal("Tears For Fears", r.Artist);
        Assert.Equal("https://lis.tn/NbkVb?thumb", r.ThumbnailUrl);
    }

    [Fact]
    public void RecognitionResult_CustomMatch_HasAudioId()
    {
        var json = """{"timecode":"01:45","audio_id":146}""";
        var r = JsonSerializer.Deserialize<RecognitionResult>(json)!;
        Assert.True(r.IsCustomMatch);
        Assert.False(r.IsPublicMatch);
        Assert.Equal(146L, r.AudioId);
        Assert.Null(r.ThumbnailUrl);
    }

    [Fact]
    public void RecognitionResult_NonListnSongLink_NoThumbnail()
    {
        var json = """{"timecode":"00:00","artist":"x","title":"y","song_link":"https://www.youtube.com/watch?v=abc"}""";
        var r = JsonSerializer.Deserialize<RecognitionResult>(json)!;
        Assert.Null(r.ThumbnailUrl);
    }

    [Fact]
    public void RecognitionResult_ThumbnailUrl_AppendsAmpWhenQueryExists()
    {
        var json = """{"timecode":"00:00","artist":"x","title":"y","song_link":"https://lis.tn/abc?id=1"}""";
        var r = JsonSerializer.Deserialize<RecognitionResult>(json)!;
        Assert.Equal("https://lis.tn/abc?id=1&thumb", r.ThumbnailUrl);
    }

    [Fact]
    public void Extras_CapturesUnknownFields()
    {
        var json = """{"timecode":"00:00","tidal":{"id":"future-field"}}""";
        var r = JsonSerializer.Deserialize<RecognitionResult>(json)!;
        Assert.True(r.Extras.ContainsKey("tidal"));
    }

    [Fact]
    public void StreamCallback_Match_ParsesViaCallbackEvent()
    {
        var json = """
        {
          "status": "success",
          "result": {
            "radio_id": 7,
            "timestamp": "2020-04-13 10:31:43",
            "play_length": 111,
            "results": [{"artist":"A","title":"T","score":100}]
          }
        }
        """;
        var ev = AudDHelpers.ParseCallback(json);
        var match = Assert.IsType<CallbackEvent.Match>(ev);
        Assert.Equal(7, match.Value.RadioId);
        Assert.Equal("A", match.Value.Song.Artist);
        Assert.Equal(100, match.Value.Song.Score);
        Assert.Empty(match.Value.Alternatives);
    }

    [Fact]
    public void StreamCallback_CarriesTheAudioIdOfASongFromYourOwnCatalog()
    {
        var ev = AudDHelpers.ParseCallback("""{"result":{"results":[{"audio_id":146,"title":"T"},{"title":"U"}]}}""");
        var match = Assert.IsType<CallbackEvent.Match>(ev).Value;
        Assert.Equal(146, match.Song.AudioId);
        Assert.False(match.Song.Extras.ContainsKey("audio_id"));
        Assert.Null(match.Alternatives[0].AudioId);
    }

    [Fact]
    public void StreamCallback_MultipleCandidates_SplitsIntoSongAndAlternatives()
    {
        var json = """
        {
          "result": {
            "radio_id": 9,
            "results": [
              {"artist":"Top","title":"Live","score":100},
              {"artist":"Variant","title":"Live (Remastered)","score":90},
              {"artist":"OtherArtist","title":"Different","score":75}
            ]
          }
        }
        """;
        var ev = AudDHelpers.ParseCallback(json);
        var match = Assert.IsType<CallbackEvent.Match>(ev);
        Assert.Equal("Top", match.Value.Song.Artist);
        Assert.Equal(2, match.Value.Alternatives.Count);
        // Documented: alternatives may carry different artist/title.
        Assert.Equal("OtherArtist", match.Value.Alternatives[1].Artist);
    }

    [Fact]
    public void StreamCallback_Notification_ParsesViaCallbackEvent()
    {
        var json = """
        {
          "status":"-",
          "notification":{"radio_id":3,"stream_running":false,"notification_code":650,"notification_message":"oops"},
          "time": 1587939136
        }
        """;
        var ev = AudDHelpers.ParseCallback(json);
        var notif = Assert.IsType<CallbackEvent.Notification>(ev);
        Assert.Equal(650, notif.Value.NotificationCode);
        Assert.Equal(1587939136L, notif.Value.Time);
    }

    [Fact]
    public void EnterpriseResponse_SongWithoutScore_ParsesWithNullScoreAndDoesNotThrow()
    {
        // The enterprise endpoint legitimately returns matches with no `score`
        // (and no isrc/upc/label). Parsing must never throw, and a missing score
        // must surface as null rather than 0.
        var json = """
        {
          "status":"success",
          "result":[
            {
              "songs":[
                {
                  "artist":"Tears For Fears",
                  "title":"Everybody Wants To Rule The World",
                  "timecode":"00:57",
                  "song_link":"https://lis.tn/NbkVb"
                }
              ],
              "offset":"00:00"
            }
          ]
        }
        """;

        using var doc = JsonDocument.Parse(json);
        var result = doc.RootElement.GetProperty("result");

        var matches = new List<EnterpriseMatch>();
        foreach (var chunkEl in result.EnumerateArray())
        {
            var chunk = chunkEl.Deserialize<EnterpriseChunkResult>()!;
            matches.AddRange(chunk.Songs);
        }

        var match = Assert.Single(matches);
        Assert.Null(match.Score);
        Assert.Equal("Tears For Fears", match.Artist);
        Assert.Null(match.Isrc);
        Assert.Null(match.Upc);
        Assert.Null(match.Label);
    }

    [Theory]
    [InlineData("""{"result":{"radio_id":[7],"timestamp":{"a":1},"play_length":[1],"results":[]}}""")]
    [InlineData("""{"result":{"results":"x"}}""")]
    [InlineData("""{"result":{"results":{"title":"T"}}}""")]
    [InlineData("""{"result":{"results":null}}""")]
    public void Callback_FieldsOfTheWrongKind_AreNotAnError(string json)
    {
        var match = Assert.IsType<CallbackEvent.Match>(AudDHelpers.ParseCallback(json)).Value;
        Assert.Null(match.RadioId);
        Assert.Null(match.Timestamp);
        Assert.Null(match.PlayLength);
        Assert.Empty(match.Song.Title);
        Assert.Empty(match.Alternatives);
    }

    [Fact]
    public void Callback_EntriesThatAreNotSongs_AreSkipped()
    {
        var json = """{"result":{"results":[1,null,"x",{"title":7,"score":"85"}]}}""";
        var match = Assert.IsType<CallbackEvent.Match>(AudDHelpers.ParseCallback(json)).Value;
        Assert.Equal("7", match.Song.Title);
        Assert.Equal(85, match.Song.Score);
        Assert.Empty(match.Alternatives);
    }

    [Fact]
    public void Callback_NotificationWithFieldsOfTheWrongKind_IsNotAnError()
    {
        var json = """{"notification":{"radio_id":[3],"notification_code":{"a":1},"notification_message":"can't connect"},"time":{"a":1}}""";
        var note = Assert.IsType<CallbackEvent.Notification>(AudDHelpers.ParseCallback(json)).Value;
        Assert.Null(note.RadioId);
        Assert.Null(note.NotificationCode);
        Assert.Null(note.Time);
        Assert.Equal("can't connect", note.NotificationMessage);
    }

    [Theory]
    [InlineData("1e19")]
    [InlineData("-1e19")]
    [InlineData("1e999")]
    [InlineData("99999999999999999999")]
    [InlineData("-99999999999999999999")]
    [InlineData("9223372036854775808")]
    [InlineData("\"1e19\"")]
    [InlineData("\"99999999999999999999\"")]
    public void Callback_ANumberThatDoesNotFit_LeavesOnlyItsFieldEmpty(string number)
    {
        var match = MatchWithEveryNumber(number);
        Assert.Null(match.RadioId);
        Assert.Null(match.PlayLength);
        Assert.Equal("T", match.Song.Title);
        Assert.Null(match.Song.Score);
        Assert.Null(match.Song.AudioId);

        var note = NotificationWithEveryNumber(number);
        Assert.Null(note.RadioId);
        Assert.Null(note.NotificationCode);
        Assert.Null(note.Time);
        Assert.Equal("can't connect", note.NotificationMessage);
    }

    [Theory]
    [InlineData("5000000000")]
    [InlineData("5e9")]
    [InlineData("\"5000000000\"")]
    [InlineData("\"5e9\"")]
    public void Callback_ANumberThatOnlyFitsALong_LeavesTheIntFieldsEmpty(string number)
    {
        var match = MatchWithEveryNumber(number);
        Assert.Equal(5_000_000_000, match.RadioId);
        Assert.Equal(5_000_000_000, match.PlayLength);
        Assert.Equal("T", match.Song.Title);
        Assert.Null(match.Song.Score);
        Assert.Equal(5_000_000_000, match.Song.AudioId);

        var note = NotificationWithEveryNumber(number);
        Assert.Equal(5_000_000_000, note.RadioId);
        Assert.Null(note.NotificationCode);
        Assert.Equal(5_000_000_000, note.Time);
        Assert.Equal("can't connect", note.NotificationMessage);
    }

    [Fact]
    public void Callback_AWrongTypeInsideAProviderBlock_KeepsTheSong()
    {
        var json = """
            {"result":{"radio_id":7,"results":[{"artist":"A","title":"T","score":90,
              "apple_music":{"name":"N","trackNumber":5000000000},"spotify":{"name":"S","popularity":"high"}}]}}
            """;
        var song = Assert.IsType<CallbackEvent.Match>(AudDHelpers.ParseCallback(json)).Value.Song;
        Assert.Equal(("A", "T", 90), (song.Artist, song.Title, song.Score));
        Assert.Equal("N", song.AppleMusic!.Name);
        Assert.Null(song.AppleMusic.TrackNumber);
        Assert.Equal("S", song.Spotify!.Name);
        Assert.Null(song.Spotify.Popularity);
    }

    private static StreamCallbackMatch MatchWithEveryNumber(string number)
    {
        var json = """{"result":{"radio_id":#,"play_length":#,"results":[{"title":"T","score":#,"audio_id":#}]}}""";
        return Assert.IsType<CallbackEvent.Match>(AudDHelpers.ParseCallback(json.Replace("#", number))).Value;
    }

    private static StreamCallbackNotification NotificationWithEveryNumber(string number)
    {
        var json = """{"notification":{"radio_id":#,"notification_code":#,"notification_message":"can't connect"},"time":#}""";
        return Assert.IsType<CallbackEvent.Notification>(AudDHelpers.ParseCallback(json.Replace("#", number))).Value;
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("null")]
    [InlineData("7")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"result":null}""")]
    [InlineData("""{"result":[]}""")]
    [InlineData("""{"notification":null}""")]
    [InlineData("""{"notification":[]}""")]
    public void BodiesThatAreNotCallbacks_ThrowTheSdksException(string body)
    {
        Assert.Throws<AudDSerializationException>(() => AudDHelpers.ParseCallback(body));
    }
}
