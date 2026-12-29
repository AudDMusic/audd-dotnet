namespace AudD;

/// <summary>
/// The start or the end of a time range, for the plays and reports of <see cref="Streams"/>. You don't have to
/// make one yourself: pass a <see cref="DateTimeOffset"/>, a <see cref="DateTime"/> that is UTC or local, or
/// seconds since 1970, and it's converted.
/// </summary>
public readonly struct UnixTime
{
    // As seconds, a larger number is a time after the year 5000.
    private const long MaxSeconds = 100_000_000_000;

    private readonly long _seconds;
    private readonly string? _problem;

    private UnixTime(long seconds, string? problem = null)
    {
        _seconds = seconds;
        _problem = problem;
    }

    /// <summary>The time in whole seconds, rounded down.</summary>
    public static implicit operator UnixTime(DateTimeOffset time) => new(time.ToUnixTimeSeconds());

    /// <summary>
    /// The time in whole seconds, rounded down. A method that gets a <see cref="DateTime"/> without a time zone
    /// (<see cref="DateTimeKind.Unspecified"/>) throws an <see cref="ArgumentException"/>.
    /// </summary>
    public static implicit operator UnixTime(DateTime time)
    {
        if (time.Kind != DateTimeKind.Unspecified) return new DateTimeOffset(time);
        return new(0, $"The DateTime {time:s} has no time zone. Pass a DateTimeOffset, or say that it's UTC: " +
            "DateTime.SpecifyKind(time, DateTimeKind.Utc).");
    }

    /// <summary>
    /// Whole seconds since 1970. A method that gets a number of milliseconds throws an <see cref="ArgumentException"/>.
    /// </summary>
    public static implicit operator UnixTime(long seconds)
        => new(seconds, seconds <= MaxSeconds ? null
            : $"As seconds since 1970, {seconds} is after the year 5000. Is it in milliseconds? " +
              $"Then pass DateTimeOffset.FromUnixTimeMilliseconds({seconds}).");

    /// <summary>Whole seconds since 1970, or an exception about the parameter with this name.</summary>
    internal long Seconds(string parameter)
        => _problem is null ? _seconds : throw new ArgumentException(_problem, parameter);
}
