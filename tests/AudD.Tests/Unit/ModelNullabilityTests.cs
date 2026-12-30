using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using AudD;
using AudD.Internal;
using Xunit;

namespace AudD.Tests.Unit;

/// <summary>
/// A property whose type says that it can't be null is empty, and never null, if the API's answer doesn't have
/// a value for it. The compiler doesn't check this for the generated JSON code.
/// </summary>
public class ModelNullabilityTests
{
    /// <summary>How the records are read that the generated JSON code doesn't know.</summary>
    private static readonly Dictionary<Type, Func<string, object>> ReadByHand = new()
    {
        [typeof(StreamPlay)] = json => StreamHistory.ReadPage(Json("{\"result\":{\"plays\":[" + json + "]}}")).Plays[0],
        [typeof(StreamPlaysPage)] = json => StreamHistory.ReadPage(Json("{\"result\":" + json + "}")),
        [typeof(StreamReportRow)] = json => StreamHistory.ReadRows(Json("{\"result\":{\"rows\":[" + json + "]}}"))[0],
        [typeof(CatalogSong)] = json => CustomCatalog.ReadSongs(Json("{\"result\":[" + json + "]}"))[0],
        [typeof(CallbackEvent.Match)] = json => AudDHelpers.ParseCallback("{\"result\":" + json + "}"),
        [typeof(CallbackEvent.Notification)] = json => AudDHelpers.ParseCallback("{\"notification\":" + json + "}"),
    };

    /// <summary>All public records, except for the two that aren't read from JSON.</summary>
    public static TheoryData<Type> Models => new(typeof(Stream).Assembly.GetExportedTypes()
        .Where(type => !type.IsAbstract && type.GetMethods().Any(method => method.Name == "<Clone>$"))
        .Except(new[] { typeof(AudDEvent), typeof(StreamReportFile) }));

    [Theory]
    [MemberData(nameof(Models))]
    public void MissingFields_AreEmptyAndNotNull(Type model)
        => Assert.Empty(NotEmpty(Read(model, new { })));

    [Theory]
    [MemberData(nameof(Models))]
    public void Nulls_AreEmptyAndNotNull(Type model)
    {
        var answer = model.GetProperties().ToDictionary<PropertyInfo, string, string?>(FieldOf, _ => null);
        answer["results"] = null; // for Song and Alternatives
        Assert.Empty(NotEmpty(Read(model, answer)));
    }

    [Theory]
    [MemberData(nameof(Models))]
    public void Texts_StayAsTheyAre(Type model)
    {
        var texts = model.GetProperties().Where(property => property.PropertyType == typeof(string) && property.CanWrite).ToList();
        var read = Read(model, texts.ToDictionary(FieldOf, property => $" {property.Name}\n"));
        Assert.All(texts, property => Assert.Equal($" {property.Name}\n", property.GetValue(read)));
    }

    [Fact]
    public void Records_KeepWhatTheyAreGiven()
    {
        var song = new StreamCallbackSong { Artist = "A", Title = "T" };
        var other = song with { Title = "U" };
        Assert.Equal(("A", "T"), (song.Artist, song.Title));
        Assert.Equal(("A", "U"), (other.Artist, other.Title));
        Assert.NotEqual(song, other);
        Assert.Equal(song, other with { Title = "T" });
        Assert.Equal(song with { Artist = "" }, song with { Artist = null! });

        var songs = new[] { new EnterpriseMatch { Timecode = "00:57" } };
        Assert.Same(songs, new EnterpriseChunkResult { Songs = songs }.Songs);
        Assert.Empty(new EnterpriseChunkResult { Songs = null! }.Songs);
    }

    private static object Read(Type model, object answer)
    {
        var json = JsonSerializer.Serialize(answer);
        if (ReadByHand.TryGetValue(model, out var read)) return read(json);
        var generated = AudDJsonContext.Default.GetTypeInfo(model);
        Assert.NotNull(generated); // a new record that's read in another way belongs into ReadByHand
        return JsonSerializer.Deserialize(json, generated!)!;
    }

    /// <summary>The name of a property's field in the API's answer.</summary>
    private static string FieldOf(PropertyInfo property)
        => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name);

    /// <summary>The properties that can't be null, but are, or that have a text from somewhere else.</summary>
    private static IEnumerable<string> NotEmpty(object model)
    {
        var nullability = new NullabilityInfoContext();
        return model.GetType().GetProperties()
            .Where(property => nullability.Create(property).ReadState != NullabilityState.Nullable
                && property.GetValue(model) is null or (string and not ""))
            .Select(property => property.Name);
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;
}
