namespace EQOverwatch.Core.RaidLink;

/// <summary>
/// Which of this PC's characters are in the Raid Link. Joining links every character whose log is active; a character that joins the raid
/// later is added. A character leaves the link when it leaves the raid (removed, raid disbanded, or left), finishes camping, or its log
/// has been quiet for an hour (a disconnect). The link ends once no character is left. Not thread-safe: the app calls it from the UI tick.
/// </summary>
public sealed class RaidLinkSession
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(60);

    /// <summary>After "It will take you about 30 seconds to prepare your camp." with no "abandon" and no other line: logged out.</summary>
    public static readonly TimeSpan CampLimit = TimeSpan.FromSeconds(40);

    /// <summary>How long the camp countdown's own lines keep coming.</summary>
    private static readonly TimeSpan CampCountdown = TimeSpan.FromSeconds(32);

    private sealed class Member
    {
        public DateTime LastLineUtc;
        public DateTime? CampUtc;
    }

    private readonly Dictionary<string, Member> _members = new(StringComparer.OrdinalIgnoreCase);

    public RaidLinkSession(string key, DateTime joinedUtc, string joinedFrom)
    {
        Key = key;
        JoinedUtc = joinedUtc;
        JoinedFrom = joinedFrom;
        LastReportUtc = joinedUtc;
    }

    public string Key { get; }

    public DateTime JoinedUtc { get; }

    /// <summary>Who said the key ("Vanozza"), "you" when it was started or typed here.</summary>
    public string JoinedFrom { get; }

    /// <summary>The end of the newest fight already reported (UTC): the next report starts after it.</summary>
    public DateTime LastReportUtc { get; set; }

    /// <summary>The linked characters, in name order.</summary>
    public IReadOnlyList<string> Characters => _members.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

    public bool IsEmpty => _members.Count == 0;

    public bool Has(string character) => _members.ContainsKey(character);

    /// <summary>Adds a character (when the link starts, or when it joins the raid).</summary>
    public void Add(string character, DateTime utcNow)
    {
        if (character.Length > 0 && !_members.ContainsKey(character))
        {
            _members[character] = new Member { LastLineUtc = utcNow };
        }
    }

    public bool Remove(string character) => _members.Remove(character);

    /// <summary>
    /// A line from one of this PC's logs. Returns the character when the line took it out of the link, else null. "You have joined the
    /// raid." adds the character.
    /// </summary>
    public string? OnLine(string character, ReadOnlySpan<char> message, DateTime utcNow)
    {
        if (character.Length == 0)
        {
            return null;
        }

        if (message.SequenceEqual("You have joined the raid."))
        {
            Add(character, utcNow);
            return null;
        }

        if (!_members.TryGetValue(character, out Member? member))
        {
            return null;
        }

        if (Discord.RaidLootLines.IsRaidLeft(message))
        {
            _members.Remove(character);
            return character;
        }

        bool campLine = message.StartsWith("It will take you about ", StringComparison.Ordinal) && message.EndsWith("to prepare your camp.", StringComparison.Ordinal);
        if (campLine)
        {
            member.CampUtc = utcNow;
        }
        else if (message.SequenceEqual("You abandon your preparations to camp.") || message.StartsWith("Welcome to EverQuest!", StringComparison.Ordinal))
        {
            member.CampUtc = null;
        }

        if (utcNow > member.LastLineUtc)
        {
            member.LastLineUtc = utcNow;
        }

        return null;
    }

    /// <summary>The character's log had a line at <paramref name="lastLineUtc"/> (the app's activity tracker).</summary>
    public void Seen(string character, DateTime lastLineUtc)
    {
        if (_members.TryGetValue(character, out Member? member) && lastLineUtc > member.LastLineUtc)
        {
            member.LastLineUtc = lastLineUtc;
        }
    }

    /// <summary>
    /// Takes out characters that camped (a camp started and the log went quiet once the countdown was over) or went quiet for an hour;
    /// returns them.
    /// </summary>
    public IReadOnlyList<string> Tick(DateTime utcNow)
    {
        var gone = new List<string>();
        foreach ((string name, Member member) in _members)
        {
            if (member.CampUtc is { } camp && member.LastLineUtc > camp + CampCountdown)
            {
                member.CampUtc = null; // still playing after the countdown: the camp was broken off
            }

            if ((member.CampUtc is { } started && utcNow - started >= CampLimit) || utcNow - member.LastLineUtc >= IdleLimit)
            {
                gone.Add(name);
            }
        }

        foreach (string name in gone)
        {
            _members.Remove(name);
        }

        return gone;
    }

    /// <summary>For saving: each character and its last line.</summary>
    public IReadOnlyDictionary<string, DateTime> LastLines => _members.ToDictionary(m => m.Key, m => m.Value.LastLineUtc, StringComparer.OrdinalIgnoreCase);

    /// <summary>Puts a saved character back.</summary>
    public void Restore(string character, DateTime lastLineUtc) => _members[character] = new Member { LastLineUtc = lastLineUtc };
}
