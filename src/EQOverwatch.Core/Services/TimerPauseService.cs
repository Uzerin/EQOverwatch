using System.Text.Json;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Services;

/// <summary>What one character's buff and debuff bars are doing, and why.</summary>
public enum TimerClockState
{
    /// <summary>Counting down.</summary>
    Running,

    /// <summary>In a safe zone (such as the Plane of Knowledge): the game does not tick buffs there, so the bars are stopped but still shown.</summary>
    SafeZone,

    /// <summary>Logged out: the bars are stopped and hidden until the character logs in again.</summary>
    LoggedOut,
}

/// <summary>
/// Keeps each character's buff, debuff and DoT bars honest about the game's clock. From the log it learns when a character
/// <list type="bullet">
/// <item>enters a safe zone ("You have entered The Bazaar.") or leaves it: the bars stop, then start again with the time they stopped for given back;</item>
/// <item>logs out (it prepared to camp and did not abandon it) or in again (any new line from its log): the bars are hidden and stopped, then shown and started again;</item>
/// <item>dies ("You have been slain by ..."): the bars are removed, as the game removes the buffs.</item>
/// </list>
/// The bars and the state are saved to a file, so closing and reopening the app does not lose them. Bars that were running keep their
/// end time, because the game's clock went on; stopped bars keep the time they had left.
/// <para>Songs are stopped only when the character logs out, not in a safe zone. Thread-safe.</para>
/// </summary>
public sealed class TimerPauseService : ITriggerLineSink
{
    /// <summary>The zones that stop buff timers unless the user changes the list.</summary>
    public static readonly IReadOnlyList<string> DefaultSafeZones = new[] { "Plane of Knowledge", "Guild Lobby", "Guild Hall", "Bazaar", "Nexus" };

    /// <summary>How long after "prepare your camp" without "abandon" the character counts as logged out (the camp takes 30 seconds).</summary>
    public static readonly TimeSpan CampTime = TimeSpan.FromSeconds(33);

    private const string CampLine = "It will take you about 30 seconds to prepare your camp.";
    private const string AbandonCampLine = "You abandon your preparations to camp.";
    private const string EnteredPrefix = "You have entered ";
    private const string SlainPrefix = "You have been slain by ";
    private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(5);

    /// <summary>A character whose log has been silent this long counts as gone even without a camp (the game was closed or crashed).</summary>
    public static readonly TimeSpan QuietLimit = TimeSpan.FromHours(2);

    private sealed class CharacterState(string name, string server)
    {
        public string Name { get; } = name;
        public string Server { get; } = server; // empty: saved before characters had a server
        public DateTime? LastLineUtc;
        public bool LoggedOut;
        public bool InSafeZone;
        public DateTime? CampStartedUtc;
        public TimerClockState Applied = TimerClockState.Running;
    }

    internal sealed record SavedCharacter(string Name, bool LoggedOut, bool InSafeZone, string? Server = null);

    internal sealed record SavedBar(
        string Subject, string Label, string SourceName, double DurationSeconds, DateTime StartedUtc, DateTime ExpiresUtc,
        DateTime? PausedUtc, bool Hidden, TimerOverlayCategory Category, string? Note = null, string? Server = null);

    internal sealed record SavedState(DateTime SavedUtc, List<SavedCharacter> Characters, List<SavedBar> Bars);

    private readonly TriggerEngineService _engine;
    private readonly Guid _sourceId;
    private readonly object _gate = new();
    private readonly Dictionary<string, CharacterState> _characters = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _safeZones = Normalize(DefaultSafeZones);
    private string? _filePath;
    private long _savedVersion = -1;
    private DateTime _lastSaveUtc;
    private volatile bool _dirty;

    public TimerPauseService(TriggerEngineService engine, Guid? sourceId = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _sourceId = sourceId ?? BuffTrackerService.TimerSourceId;
    }

    /// <summary>The safe zones, as the user wrote them.</summary>
    public IReadOnlyList<string> SafeZones
    {
        get
        {
            lock (_gate)
            {
                return _safeZones.OrderBy(z => z, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
    }

    /// <summary>Replaces the safe zone list (an empty list means no zone stops the timers). Characters already in a zone are re-checked at their next zone line.</summary>
    public void SetSafeZones(IEnumerable<string> zones)
    {
        ArgumentNullException.ThrowIfNull(zones);
        lock (_gate)
        {
            _safeZones = Normalize(zones);
        }
    }

    /// <summary>What <paramref name="character"/>'s bars are doing now.</summary>
    public TimerClockState StateOf(string character, string server = "")
    {
        lock (_gate)
        {
            return _characters.TryGetValue(Key(character, server), out CharacterState? state) ? Describe(state) : TimerClockState.Running;
        }
    }

    /// <summary>
    /// True while the character is in the game: its log has written since it last camped out, and not too long ago. An idle box
    /// stays logged in, unlike the 60-second activity window.
    /// </summary>
    public bool IsLoggedIn(string character, DateTime nowUtc) => IsLoggedIn(character, string.Empty, nowUtc);

    /// <summary>The same on one server (empty: on any).</summary>
    public bool IsLoggedIn(string character, string server, DateTime nowUtc)
    {
        lock (_gate)
        {
            return _characters.Values.Any(s => s.Name.Equals(character, StringComparison.OrdinalIgnoreCase) && IsOn(s, server) && LoggedIn(s, nowUtc));
        }
    }

    /// <summary>True while any character is in the game (see <see cref="IsLoggedIn"/>).</summary>
    public bool AnyLoggedIn(DateTime nowUtc) => AnyLoggedIn(string.Empty, nowUtc);

    /// <summary>The same on one server (empty: on any).</summary>
    public bool AnyLoggedIn(string server, DateTime nowUtc)
    {
        lock (_gate)
        {
            return _characters.Values.Any(s => IsOn(s, server) && LoggedIn(s, nowUtc));
        }
    }

    private static bool IsOn(CharacterState state, string server) =>
        server.Length == 0 || state.Server.Length == 0 || state.Server.Equals(server, StringComparison.OrdinalIgnoreCase);

    private static bool LoggedIn(CharacterState state, DateTime nowUtc) =>
        !state.LoggedOut && state.LastLineUtc is { } last && nowUtc - last < QuietLimit;

    public void OnLine(string characterName, ReadOnlySpan<char> message, DateTime receivedUtc) =>
        OnLine(characterName, string.Empty, message, receivedUtc);

    public void OnLine(string characterName, string serverName, ReadOnlySpan<char> message, DateTime receivedUtc)
    {
        if (message.IsEmpty || string.IsNullOrWhiteSpace(characterName))
        {
            return;
        }

        bool camp = message.SequenceEqual(CampLine);
        bool abandon = message.SequenceEqual(AbandonCampLine);
        bool slain = message.StartsWith(SlainPrefix, StringComparison.Ordinal);
        string? zone = message.StartsWith(EnteredPrefix, StringComparison.Ordinal) ? ParseZone(message) : null;

        lock (_gate)
        {
            CharacterState state = StateFor(characterName, serverName ?? string.Empty);
            state.LastLineUtc = receivedUtc;

            // Any line at all means the character is in the game: a log only grows while someone is logged in.
            if (!camp)
            {
                state.LoggedOut = false;
            }

            if (camp)
            {
                state.CampStartedUtc = receivedUtc;
            }
            else if (abandon)
            {
                state.CampStartedUtc = null;
            }

            if (zone is not null)
            {
                state.InSafeZone = IsSafeZone(zone);
            }

            if (slain)
            {
                _engine.CancelSubject(_sourceId, state.Name, state.Server);
            }

            ApplyLocked(state, receivedUtc);
        }
    }

    /// <summary>Call about every quarter second: finishes a camp that was not abandoned, and saves changes every few seconds.</summary>
    public void Tick(DateTime nowUtc)
    {
        lock (_gate)
        {
            foreach (CharacterState state in _characters.Values)
            {
                if (state.CampStartedUtc is { } started && nowUtc - started >= CampTime)
                {
                    state.CampStartedUtc = null;
                    state.LoggedOut = true;
                    ApplyLocked(state, nowUtc);
                }
            }
        }

        if (_filePath is not null && nowUtc - _lastSaveUtc >= SaveEvery)
        {
            _lastSaveUtc = nowUtc;
            if (_dirty || _engine.Snapshot.Version != _savedVersion)
            {
                Save(nowUtc);
            }
        }
    }

    // ───────────────────────── state ─────────────────────────

    private static string Key(string name, string server) => server.Length == 0 ? name : name + "|" + server;

    private CharacterState StateFor(string name, string server)
    {
        string key = Key(name, server);
        if (!_characters.TryGetValue(key, out CharacterState? state))
        {
            state = new CharacterState(name, server);
            if (server.Length > 0 && _characters.Remove(name, out CharacterState? old))
            {
                // Saved before characters had a server: the first server it is seen on takes the state and the bars.
                state.LastLineUtc = old.LastLineUtc;
                state.LoggedOut = old.LoggedOut;
                state.InSafeZone = old.InSafeZone;
                state.CampStartedUtc = old.CampStartedUtc;
                state.Applied = old.Applied;
                _engine.AdoptSubject(_sourceId, name, server);
                _dirty = true;
            }

            _characters[key] = state;
        }

        return state;
    }

    private static TimerClockState Describe(CharacterState state) =>
        state.LoggedOut ? TimerClockState.LoggedOut : state.InSafeZone ? TimerClockState.SafeZone : TimerClockState.Running;

    private void ApplyLocked(CharacterState state, DateTime nowUtc)
    {
        TimerClockState wanted = Describe(state);
        if (wanted == state.Applied)
        {
            return;
        }

        // Stopped time is given back exactly once: leaving a stopped state resumes the bars, and a safe zone entered straight from
        // a logout resumes first (songs run again) and then stops the bars that belong to the safe zone.
        switch (wanted)
        {
            case TimerClockState.Running:
                _engine.ResumeSubject(_sourceId, state.Name, nowUtc, state.Server);
                break;
            case TimerClockState.SafeZone:
                if (state.Applied == TimerClockState.LoggedOut)
                {
                    _engine.ResumeSubject(_sourceId, state.Name, nowUtc, state.Server);
                }

                _engine.PauseSubject(_sourceId, state.Name, nowUtc, hidden: false, includeSongs: false, state.Server);
                break;
            case TimerClockState.LoggedOut:
                _engine.PauseSubject(_sourceId, state.Name, nowUtc, hidden: true, includeSongs: true, state.Server);
                break;
        }

        _dirty = true;
        state.Applied = wanted;
    }

    private static readonly HashSet<string> DefaultSafe = Normalize(DefaultSafeZones);

    /// <summary>True for a zone where the game doesn't count buffs down.</summary>
    public static bool IsDefaultSafeZone(string zone) => DefaultSafe.Contains(NormalizeZone(zone));

    private bool IsSafeZone(string zone) => _safeZones.Contains(NormalizeZone(zone));

    /// <summary>The zone in "You have entered The Bazaar.", or null for lines that only look like one ("You have entered an area where levitation is prohibited.").</summary>
    private static string? ParseZone(ReadOnlySpan<char> message)
    {
        ReadOnlySpan<char> name = message[EnteredPrefix.Length..].Trim();
        if (name.IsEmpty || name[^1] != '.')
        {
            return null;
        }

        name = name[..^1].Trim();
        if (name.IsEmpty || name.StartsWith("an area", StringComparison.OrdinalIgnoreCase) || name.StartsWith("a ", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(" stance adequately", StringComparison.OrdinalIgnoreCase) // a monk's drunken monkey style
            || name.StartsWith("an ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return name.ToString();
    }

    private static string NormalizeZone(string zone)
    {
        string text = zone.Trim();
        if (text.StartsWith("the ", StringComparison.OrdinalIgnoreCase))
        {
            text = text[4..].TrimStart();
        }

        return text.ToLowerInvariant();
    }

    private static HashSet<string> Normalize(IEnumerable<string> zones) =>
        new(zones.Where(z => !string.IsNullOrWhiteSpace(z)).Select(NormalizeZone), StringComparer.Ordinal);

    // ───────────────────────── saving and loading ─────────────────────────

    /// <summary>Where the bars are saved. Reads the file now and puts back what it holds.</summary>
    public void SetStoragePath(string path, DateTime? nowUtc = null)
    {
        _filePath = path;
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            SavedState? saved = JsonSerializer.Deserialize<SavedState>(File.ReadAllText(path));
            if (saved is null)
            {
                return;
            }

            DateTime now = nowUtc ?? DateTime.UtcNow;
            lock (_gate)
            {
                foreach (SavedCharacter c in saved.Characters ?? new List<SavedCharacter>())
                {
                    if (string.IsNullOrWhiteSpace(c.Name))
                    {
                        continue;
                    }

                    CharacterState state = StateFor(c.Name, c.Server ?? string.Empty);
                    state.LoggedOut = c.LoggedOut;
                    state.InSafeZone = c.InSafeZone;
                    state.LastLineUtc = saved.SavedUtc; // was in the game when the app closed, if it had not camped
                    state.Applied = Describe(state);
                    if (state.Applied == TimerClockState.LoggedOut)
                    {
                        _engine.RestorePausedSubject(_sourceId, c.Name, now, hidden: true, includeSongs: true, state.Server);
                    }
                    else if (state.Applied == TimerClockState.SafeZone)
                    {
                        _engine.RestorePausedSubject(_sourceId, c.Name, now, hidden: false, includeSongs: false, state.Server);
                    }
                }

                foreach (SavedBar bar in saved.Bars ?? new List<SavedBar>())
                {
                    if (string.IsNullOrWhiteSpace(bar.Subject) || string.IsNullOrWhiteSpace(bar.Label) || bar.DurationSeconds <= 0)
                    {
                        continue;
                    }

                    _engine.RestoreBar(
                        new ActiveTimerSnapshot(
                            0, _sourceId, bar.SourceName ?? BuffTrackerService.TimerSourceName, bar.Subject, TimerKind.Countdown, bar.Label,
                            bar.StartedUtc, bar.ExpiresUtc, bar.DurationSeconds, bar.Category, bar.PausedUtc, bar.Hidden)
                        {
                            Note = bar.Note ?? string.Empty,
                            Server = bar.Server ?? string.Empty,
                        },
                        now);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // a damaged file starts empty
        }
    }

    /// <summary>Writes the bars and each character's state to the file.</summary>
    public void Save(DateTime? nowUtc = null)
    {
        if (_filePath is null)
        {
            return;
        }

        try
        {
            TriggerSnapshot snapshot = _engine.Snapshot;
            List<SavedCharacter> characters;
            lock (_gate)
            {
                characters = _characters.Values
                    .Select(s => new SavedCharacter(s.Name, s.LoggedOut, s.InSafeZone, s.Server))
                    .ToList();
            }

            var bars = _engine.BarsOf(_sourceId)
                .Where(b => !b.Cured)
                .Select(b => new SavedBar(b.CharacterName, b.Text, b.TriggerName, b.DurationSeconds, b.StartedUtc, b.ExpiresUtc, b.PausedUtc, b.Hidden, b.Category, b.Note, b.Server))
                .ToList();
            string json = JsonSerializer.Serialize(new SavedState(nowUtc ?? DateTime.UtcNow, characters, bars));
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = _filePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _filePath, overwrite: true);
            _savedVersion = snapshot.Version;
            _dirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // saved again at the next change
        }
    }
}
