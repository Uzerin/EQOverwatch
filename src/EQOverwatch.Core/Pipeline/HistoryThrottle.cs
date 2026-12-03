namespace EQOverwatch.Core.Pipeline;

/// <summary>
/// Keeps reading old log history out of the way of live play: readers of old history call <see cref="Wait"/> now and then, which holds
/// them while <see cref="Busy"/> says a fight is in progress (overlays, DPS and triggers come first), and old history is read on a
/// below-normal-priority thread (<see cref="Run{T}"/>).
/// </summary>
public static class HistoryThrottle
{
    /// <summary>Set by the app: true while a live fight is going on.</summary>
    public static Func<bool>? Busy { get; set; }

    /// <summary>How often a waiting reader looks again.</summary>
    public static TimeSpan PollEvery { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Holds the calling reader while a live fight is in progress.</summary>
    public static void Wait(CancellationToken cancellation = default)
    {
        while (Busy?.Invoke() == true)
        {
            cancellation.ThrowIfCancellationRequested();
            Thread.Sleep(PollEvery);
        }
    }

    /// <summary>Holds the calling reader while a live fight is in progress (async readers).</summary>
    public static async Task WaitAsync(CancellationToken cancellation = default)
    {
        while (Busy?.Invoke() == true)
        {
            await Task.Delay(PollEvery, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Runs <paramref name="work"/> on a below-normal-priority thread, so live play keeps the CPU.</summary>
    public static Task<T> Run<T>(Func<T> work) => Task.Factory.StartNew(() =>
    {
        Thread thread = Thread.CurrentThread;
        ThreadPriority before = thread.Priority;
        try
        {
            thread.Priority = ThreadPriority.BelowNormal;
            return work();
        }
        finally
        {
            thread.Priority = before;
        }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}

/// <summary>Notes when the last live combat line arrived, so old history can wait while a fight is in progress.</summary>
public sealed class LiveCombatClock : IDpsEventSink
{
    private long _lastTicks;

    /// <summary>When the last live combat line arrived (UTC), or <see cref="DateTime.MinValue"/>.</summary>
    public DateTime LastCombatUtc => new(Interlocked.Read(ref _lastTicks), DateTimeKind.Utc);

    /// <summary>True when a live combat line arrived within <paramref name="window"/>.</summary>
    public bool InCombat(TimeSpan window) => DateTime.UtcNow - LastCombatUtc < window;

    public void BeginBatch()
    {
    }

    private string _owner = string.Empty;

    public void OnLogOwner(string characterName) => _owner = characterName;

    public void OnCombatEvent(in Models.CombatEvent combatEvent)
    {
        // A bystander's disease ticking nearby is not a fight.
        if (!Parsing.CombatLineParser.IsBystanderTick(in combatEvent, _owner))
        {
            Interlocked.Exchange(ref _lastTicks, DateTime.UtcNow.Ticks);
        }
    }

    public void EndBatch()
    {
    }
}
