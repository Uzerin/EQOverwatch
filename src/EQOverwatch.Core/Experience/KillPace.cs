namespace EQOverwatch.Core.Experience;

/// <summary>
/// Adds up the time spent killing: the time between one experience gain and the next in the same zone, at most <see cref="MaxGap"/> each
/// (as the shared leveling does). Travel and time in a zone without kills count for nothing.
/// </summary>
public sealed class KillPace
{
    /// <summary>The most a gap between two gains counts.</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(5);

    private DateTime _last;
    private DateTime _taskUpdated;
    private bool _group;

    /// <summary>A task update: plain experience in the same second is its reward, when your kills give party or raid experience.</summary>
    public void TaskUpdated(DateTime time) => _taskUpdated = time;

    /// <summary>The character went to another zone: the next gain starts again.</summary>
    public void Leave() => _last = default;

    /// <summary>
    /// The seconds since the previous gain that count, or null for the first gain in a zone (there is no time to set it against).
    /// </summary>
    public double? Gain(DateTime time, string kind)
    {
        _group = kind.Length > 0;
        double? seconds = _last == default || time < _last ? null : Math.Min(MaxGap.TotalSeconds, (time - _last).TotalSeconds);
        _last = time;
        return seconds;
    }

    /// <summary>True when a gain is a task's reward and not a kill.</summary>
    public bool IsReward(DateTime time, string kind) =>
        kind.Length == 0 && _group && _taskUpdated != default && (time - _taskUpdated).Duration() <= TimeSpan.FromSeconds(1);

    public static bool IsTaskUpdate(ReadOnlySpan<char> message) =>
        message.StartsWith("Your task '", StringComparison.Ordinal) && message.EndsWith("has been updated.", StringComparison.Ordinal);
}
