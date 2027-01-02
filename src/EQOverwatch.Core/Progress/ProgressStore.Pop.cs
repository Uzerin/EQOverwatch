using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Epics;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Progress;

/// <summary>A character's Planes of Power checklist: what its log showed done (UTC), what was ticked or unticked by hand, and where it is.</summary>
/// <param name="Steps">Steps the log showed, by <see cref="PopStep.Id"/>.</param>
/// <param name="Lines">Walkthrough lines the log showed, by <see cref="PopLine.Key"/>.</param>
/// <param name="Waiting">Lines said that the NPC hasn't answered yet, and when they were said.</param>
/// <param name="Hand">Steps and lines ticked (true) or unticked (false) by hand.</param>
public sealed record PopProgress(
    string Zone, DateTime ZoneSince, IReadOnlyDictionary<string, DateTime> Steps, IReadOnlyDictionary<string, DateTime> Lines,
    IReadOnlyDictionary<string, DateTime> Waiting, IReadOnlyDictionary<string, bool> Hand)
{
    public bool IsDone(string key) => Hand.TryGetValue(key, out bool on) ? on : Steps.ContainsKey(key) || Lines.ContainsKey(key);

    /// <summary>When the seer last listed the flags, or null.</summary>
    public DateTime? SeerAt { get; init; }

    public bool InZone(string zone) => zone.Length == 0 || Zone.Contains(zone, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The Planes of Power checklist, read from the logs. A step is done when "You've received a character flag!" comes with what the
/// character just said, hailed or handed in (or the boss it killed); a line of a walkthrough when the NPC answers it.
/// </summary>
public sealed partial class ProgressStore
{
    private const int FlagAfterSay = 6;
    private const int AnswerWithin = 10;
    private const int FlagToZone = 90;
    private const int StoneAfterKill = 30 * 60;
    private const int HandInWithin = 30 * 60;

    private static readonly string[] PopBosses = { "Vallon Zek", "Tallon Zek", "Rallos Zek", "Xuzl", "Arlyxir", "Jiva", "Rizlona", "Dresolik" };

    private readonly Dictionary<string, Dictionary<string, bool>> _popHand = new(StringComparer.OrdinalIgnoreCase);
    private long _popVersion;

    [GeneratedRegex(@"^You offered (?<count>\d+) (?<item>.+) to (?<npc>.+?)\.$", RegexOptions.CultureInvariant)]
    private static partial Regex OfferedRegex();

    /// <summary>Goes up when a checklist changes.</summary>
    public long PopVersion => Interlocked.Read(ref _popVersion);

    public PopProgress Pop(string character, string server)
    {
        string key = Key(character, server);
        lock (_gate)
        {
            PopState? pop = _characters.GetValueOrDefault(key)?.Pop;
            static Dictionary<string, DateTime> Times(Dictionary<string, long>? from) =>
                from?.ToDictionary(p => p.Key, p => LogHistoryReader.FromUnix(p.Value)) ?? new();
            return new PopProgress(pop?.Zone ?? string.Empty, LogHistoryReader.FromUnix(pop?.ZoneSince ?? 0), Times(pop?.Steps), Times(pop?.Lines), Times(pop?.Waiting),
                new Dictionary<string, bool>(_popHand.GetValueOrDefault(key) ?? new()))
            {
                SeerAt = pop is { SeerAt: > 0 } ? LogHistoryReader.FromUnix(pop.SeerAt) : null,
            };
        }
    }

    /// <summary>Ticks (true) or unticks (false) a step or a line by hand; null goes back to what the log says.</summary>
    public void SetPopHand(string character, string server, string stepOrLine, bool? on)
    {
        string key = Key(character, server);
        lock (_gate)
        {
            if (!_popHand.TryGetValue(key, out Dictionary<string, bool>? hand))
            {
                _popHand[key] = hand = new Dictionary<string, bool>(StringComparer.Ordinal);
            }

            if (stepOrLine.Contains(':'))
            {
                // A line of a walkthrough: the log goes on from what was ticked.
                PopState pop = State(_characters, key).Pop ??= new PopState();
                pop.Mark(stepOrLine, on == true);
                on = on == true ? true : null;
            }

            if (on is { } value)
            {
                hand[stepOrLine] = value;
            }
            else
            {
                hand.Remove(stepOrLine);
            }

            Changed();
        }

        Interlocked.Increment(ref _popVersion);
    }

    private void LoadPopHand(Dictionary<string, Dictionary<string, bool>>? saved)
    {
        foreach ((string key, Dictionary<string, bool> value) in saved ?? new())
        {
            _popHand[key] = new Dictionary<string, bool>(value ?? new(), StringComparer.Ordinal);
        }
    }

    /// <summary>Reads one line for the checklist. True when something changed.</summary>
    private bool ReadPop(Dictionary<string, CharacterState> states, string key, string text, long time)
    {
        bool slain = text[^1] == '!' && text.Contains(" slain ", StringComparison.Ordinal);
        if (slain && !PopBosses.Any(b => text.Contains(b, StringComparison.Ordinal)))
        {
            return false;
        }

        CharacterState state = State(states, key);
        PopState pop = state.Pop ??= new PopState();
        bool changed = slain ? pop.Killed(KillRegex().Match(text).Groups["mob"].Value, time) : ReadPopLine(state, pop, text, time);
        if (changed)
        {
            Interlocked.Increment(ref _popVersion);
        }

        return changed;
    }

    private static bool ReadPopLine(CharacterState state, PopState pop, string text, long time)
    {
        if (text.StartsWith("You say, '", StringComparison.Ordinal))
        {
            return pop.Say(PopFlags.Squash(text[10..]), time);
        }

        if (IsFlagLine(text))
        {
            return pop.Flag(state, time);
        }

        if (text.StartsWith("You have entered ", StringComparison.Ordinal))
        {
            string zone = text[17..].TrimEnd('.');
            return !zone.StartsWith("an ", StringComparison.Ordinal) && !zone.StartsWith("a ", StringComparison.Ordinal) && pop.Enter(state, zone, time);
        }

        if (text.StartsWith("You offered ", StringComparison.Ordinal))
        {
            return OfferedRegex().Match(text) is { Success: true } m
                && pop.Offer(m.Groups["item"].Value, int.Parse(m.Groups["count"].Value, CultureInfo.InvariantCulture), m.Groups["npc"].Value, time);
        }

        if (text.StartsWith("You have fashioned the items", StringComparison.Ordinal))
        {
            string made = MadeRegex().Match(text).Groups["item"].Value;
            return pop.Got(PopLineKind.Combine, made, 1, string.Empty, time) | (made == "Quintessence of Elements" && pop.Done("time-quintessence", time));
        }

        if (text.StartsWith("--You have looted ", StringComparison.Ordinal))
        {
            if (EpicCatalog.Gained(text) is not { } got)
            {
                return false;
            }

            bool mark = got.Item.StartsWith("Mark of ", StringComparison.Ordinal) && pop.Zone.Contains("Justice", StringComparison.Ordinal);
            return pop.Got(PopLineKind.Loot, got.Item, got.Count, text, time) | (mark && pop.Done("justice-mark", time));
        }

        if (text.StartsWith("An ethereal mist descends", StringComparison.Ordinal))
        {
            return (text.Contains("Trydan Faye", StringComparison.Ordinal) && pop.Done("honor-trydan", time))
                || (text.Contains("Rhaliq Trell", StringComparison.Ordinal) && pop.Done("honor-rhaliq", time))
                || (text.Contains("Alekson Garn", StringComparison.Ordinal) && pop.Done("honor-alekson", time));
        }

        if (text.EndsWith(KeyRingSuffix, StringComparison.Ordinal) || text.StartsWith(AchievementPrefix, StringComparison.Ordinal))
        {
            return pop.Earned(text, time);
        }

        if (PopFlags.SeerSteps(text) is { } listed)
        {
            bool any = time - pop.SeerAt >= 60;
            pop.SeerAt = Math.Max(pop.SeerAt, time);
            foreach (string step in listed)
            {
                any |= step == PopNext.Factory ? pop.Factory(time) : pop.Done(step, time);
            }

            return any;
        }

        return pop.Answer(state, text, PopFlags.NpcOf(text), time);
    }

    /// <summary>One character's checklist as the log showed it, and what was just said, handed in and killed.</summary>
    public sealed class PopState
    {
        public string Zone { get; set; } = string.Empty;

        public long ZoneSince { get; set; }

        /// <summary>When the seer last listed the flags.</summary>
        public long SeerAt { get; set; }

        public Dictionary<string, long> Steps { get; set; } = new(StringComparer.Ordinal);

        public Dictionary<string, long> Lines { get; set; } = new(StringComparer.Ordinal);

        [JsonIgnore]
        public Dictionary<string, long> Waiting { get; } = new(StringComparer.Ordinal);

        private readonly List<(string Text, long Time)> _said = new();
        private readonly List<(string Item, int Count, string Npc, long Time)> _offers = new();
        private readonly List<(string Text, long Time)> _heard = new();
        private readonly List<string> _unanswered = new();
        private (string Mob, long Time) _kill;
        private long _flag; // a flag not placed yet

        internal bool Killed(string mob, long time)
        {
            _kill = (mob, time);
            return false;
        }

        /// <summary>Ticks a step, with its whole walkthrough. False when it already was.</summary>
        internal bool Done(string id, long time)
        {
            if (!Steps.TryAdd(id, time))
            {
                return false;
            }

            foreach (PopLine line in PopFlags.Find(id)?.Lines ?? Enumerable.Empty<PopLine>())
            {
                if (line.Kind != PopLineKind.Note)
                {
                    Lines.TryAdd(line.Key, time);
                    Waiting.Remove(line.Key);
                }
            }

            if (id == "decay-elder")
            {
                Done("decay-bertoxxulous", time); // he only says it once Bertoxxulous is slain
            }

            if (id == "justice-tribunal")
            {
                Done("justice-mark", time); // The Tribunal only answers this after a won trial
            }
            else if (id == "justice-done")
            {
                Done("justice-info", time);
                Done("justice-tribunal", time);
            }

            return true;
        }

        /// <summary>A line ticked or unticked by hand.</summary>
        internal void Mark(string line, bool on)
        {
            Waiting.Remove(line);
            if (on)
            {
                Lines.TryAdd(line, LogHistoryReader.ToUnix(DateTime.UtcNow));
            }
            else
            {
                Lines.Remove(line);
            }
        }

        private bool Tick(PopLine line, long time)
        {
            Waiting.Remove(line.Key);
            return Lines.TryAdd(line.Key, time);
        }

        internal bool Enter(CharacterState state, string zone, long time)
        {
            bool changed = zone != Zone;
            if (_flag > 0 && time - _flag <= FlagToZone)
            {
                // The flag that comes with clicking the stone or the tunnel, a moment before the next zone.
                string? step = zone.Contains("Bastion of Thunder", StringComparison.Ordinal) && Zone.Contains("Storms", StringComparison.Ordinal) ? "storms-bastion"
                    : zone.Contains("Halls of Honor", StringComparison.Ordinal) && Zone.Contains("Valor", StringComparison.Ordinal) ? "valor-honor" : null;
                changed |= step is not null && Place(state, step);
            }

            if (zone.Contains("Doomfire", StringComparison.Ordinal))
            {
                changed |= Done("solusek-fire", time);
            }

            Zone = zone;
            ZoneSince = time;
            _flag = 0;
            _unanswered.Clear();
            Waiting.Clear();
            return changed;
        }

        /// <summary>The lines this phrase could be: for each NPC, the first part of its talk that isn't finished.</summary>
        private IEnumerable<(PopSection Section, PopLine Line)> Open(string said)
        {
            foreach (PopStep step in PopFlags.Steps)
            {
                var busy = new HashSet<string>(StringComparer.Ordinal);
                foreach (PopSection section in step.Sections)
                {
                    PopLine? open = section.Lines.FirstOrDefault(l => l.IsTalk && !Lines.ContainsKey(l.Key));
                    if (open is null || !Here(section) || !busy.Add(section.NpcName))
                    {
                        continue;
                    }

                    PopLine? line = section.Lines.FirstOrDefault(l => l.Kind is PopLineKind.Say or PopLineKind.Hail && !Lines.ContainsKey(l.Key) && PopFlags.Means(said, l.Match[0]));
                    if (line is not null)
                    {
                        yield return (section, line);
                    }
                }
            }
        }

        private bool Here(PopSection section) => section.Zone.Length == 0 || Zone.Contains(section.Zone, StringComparison.OrdinalIgnoreCase);

        internal bool Say(string said, long time)
        {
            _said.RemoveAll(s => time - s.Time > AnswerWithin);
            _said.Add((said, time));
            bool changed = false;
            (PopSection Section, PopLine Line) first = Open(said).FirstOrDefault(o => !o.Line.MayBeSilent || o.Section.Lines.First(l => !Lines.ContainsKey(l.Key)) == o.Line);
            if (first.Line is { } line)
            {
                if (line.MayBeSilent)
                {
                    return Tick(line, time);
                }

                changed = first.Section.Npc.Length > 0;
                if (changed)
                {
                    Waiting[line.Key] = time;
                    _unanswered.Add(said);
                }
            }

            return changed;
        }

        internal bool Answer(CharacterState state, string text, string? npc, long time)
        {
            _heard.RemoveAll(h => time - h.Time > FlagAfterSay);
            _heard.Add((text, time));
            bool changed = false;
            if (npc is not null)
            {
                // One answer for the oldest phrase this NPC could have heard.
                foreach ((string said, long at) in _said.Where(s => time - s.Time <= AnswerWithin && _unanswered.Contains(s.Text)).ToList())
                {
                    (PopSection Section, PopLine Line) hit = Open(said).FirstOrDefault(o => o.Section.Npc == npc);
                    if (hit.Line is not null)
                    {
                        _unanswered.Remove(said);
                        changed = Tick(hit.Line, time);
                        break;
                    }
                }
            }

            // The words that come with a flag can follow it.
            if (_flag > 0 && time - _flag <= 3 && Which(_flag) is { } step)
            {
                changed |= Place(state, step);
            }

            return changed;
        }

        internal bool Offer(string item, int count, string npc, long time)
        {
            _offers.RemoveAll(o => time - o.Time > HandInWithin);
            _offers.Add((PopFlags.Squash(item), count, npc, time));
            foreach (PopSection section in PopFlags.Steps.SelectMany(s => s.Sections).Where(s => s.NpcName == npc && Here(s)))
            {
                PopLine? give = section.Lines.FirstOrDefault(l => l.Kind == PopLineKind.Give && !Lines.ContainsKey(l.Key)
                    && l.Match.Any(m => PopFlags.Squash(m) == PopFlags.Squash(item)));
                if (give is not null)
                {
                    bool all = give.Match.GroupBy(PopFlags.Squash).All(g => _offers.Where(o => o.Npc == npc && o.Item == g.Key).Sum(o => o.Count) >= g.Count());
                    return all && Tick(give, time);
                }
            }

            return false;
        }

        /// <summary>An item looted or made.</summary>
        internal bool Got(PopLineKind kind, string item, int count, string text, long time)
        {
            string got = PopFlags.Squash(item);
            bool changed = false;
            for (int i = 0; i < count; i++)
            {
                List<PopLine> open = PopFlags.Steps.SelectMany(s => s.Lines)
                    .Where(l => l.Kind == kind && !Lines.ContainsKey(l.Key) && (l.Key.StartsWith("justice-mark", StringComparison.Ordinal) ? item.StartsWith("Mark of ", StringComparison.Ordinal) && Zone.Contains("Justice", StringComparison.Ordinal) : PopFlags.Squash(l.Match[0]) == got))
                    .ToList();
                bool named = text.Contains(" from ", StringComparison.Ordinal);
                PopLine? line = open.FirstOrDefault(l => l.From.Length == 0 || !named || text.Contains(l.From, StringComparison.OrdinalIgnoreCase));
                if (line is null)
                {
                    break;
                }

                changed |= Tick(line, time);
            }

            return changed;
        }

        /// <summary>A key ring or achievement line.</summary>
        internal bool Earned(string text, long time)
        {
            (string Name, string Step)[] known =
            {
                ("Talisman of Thunderous Foyer", "storms-askr"), ("Lxanvom, Lower Depths Key", "decay-carprin"), ("Globe of Dancing Flame", "fire-fennin"),
                ("Amorphous Cloud of Air", "air-xegony"), ("Sphere of Coalesced Water", "water-coirnav"), ("Passkey of the Twelve", "earth-arbitor"),
                ("Mound of Living Stone", "earth-rathe"), ("Quintessence of Elements", "time-quintessence"),
            };
            foreach ((string name, string step) in known)
            {
                if (text.Contains(name, StringComparison.Ordinal))
                {
                    return Done(step, time);
                }
            }

            return text.Contains("Factory Code", StringComparison.Ordinal) && Factory(time);
        }

        /// <summary>The factory door opens: its items were handed in.</summary>
        internal bool Factory(long time)
        {
            bool changed = false;
            foreach (PopLine line in PopFlags.Find("innovation-behemoth")!.Lines.Where(l => l.Kind is PopLineKind.Loot or PopLineKind.Give))
            {
                changed |= Tick(line, time);
            }

            return changed;
        }

        internal bool Flag(CharacterState state, long time)
        {
            _flag = time;
            return Which(time) is { } step && Place(state, step);
        }

        private bool Place(CharacterState state, string step)
        {
            long time = _flag;
            _flag = 0;
            if (step.Length == 0)
            {
                return false;
            }

            if (state.Flags?.LastOrDefault(f => f.Time == time) is { } mark)
            {
                mark.Step = step;
            }

            return Done(step, time);
        }

        /// <summary>The step a flag is for; empty when it is for none of them, null when not known (yet).</summary>
        private string? Which(long time)
        {
            if (_offers.LastOrDefault() is { Npc: "Askr the Lost" } offer && time - offer.Time <= AnswerWithin && !_said.Any(s => s.Time > offer.Time))
            {
                return offer.Item == "esotericmeld" ? "storms-askr" : string.Empty; // the first flag of the quest is halfway
            }

            List<string> said = _said.Where(s => time - s.Time is >= 0 and <= FlagAfterSay).Select(s => s.Text).Reverse().ToList();
            foreach (string phrase in said)
            {
                if (OfSaid(phrase) is { } step)
                {
                    return step;
                }
            }

            foreach ((string text, long at) in _heard.Where(h => Math.Abs(h.Time - time) <= 3))
            {
                if (OfAnswer(text) is { } step && said.Count > 0)
                {
                    return step;
                }
            }

            if (InTower && time - _kill.Time <= StoneAfterKill)
            {
                foreach ((string boss, string step) in new[] { ("Xuzl", "solusek-xuzl"), ("Arlyxir", "solusek-arlyxir"), ("Jiva", "solusek-jiva"), ("Rizlona", "solusek-rizlona"), ("Dresolik", "solusek-dresolik") })
                {
                    if (_kill.Mob.Contains(boss, StringComparison.Ordinal))
                    {
                        return step;
                    }
                }
            }

            return null;
        }

        private bool InTower => Zone.Contains("Solusek Ro", StringComparison.Ordinal) && !Zone.Contains("Temple", StringComparison.Ordinal);

        private bool In(string zone) => Zone.Contains(zone, StringComparison.Ordinal);

        private string? OfSaid(string said)
        {
            bool hail = said.StartsWith("hail", StringComparison.Ordinal);
            bool Has(string phrase) => hail ? said.Contains(PopFlags.Squash(phrase), StringComparison.Ordinal) : PopFlags.Means(said, phrase);
            if (hail)
            {
                return Has("Planar Projection") ? Projection()
                    : Has("Seer Mal") || Has("Nitram") ? string.Empty
                    : Has("Mavuin") ? "justice-done"
                    : Has("Giwin") ? "innovation-behemoth"
                    : Has("Thelin") ? "nightmare-maze"
                    : Has("Elder Poxbourne") ? "nightmare-elder"
                    : Has("Elder Fuirstel") ? (Steps.ContainsKey("decay-bertoxxulous") || Heard("Welcome back friend") ? "decay-elder" : "decay-ward")
                    : Has("Tarkil") ? "decay-carprin"
                    : Has("Tylis") ? (In("Tranquility") ? "torment-tylis" : "torment-keeper")
                    : Has("Fahlia") ? "torment-fahlia"
                    : null;
            }

            return Has("Unlock my memories") ? string.Empty
                : Has("what ward") ? "disease-ward"
                : Has("mavuin sent me") || Has("What evidence of Mavuin") ? "justice-tribunal"
                : Has("I will test the machine") ? "innovation-test"
                : Has("tortured by nightmares") ? "nightmare-adroha"
                : Has("i will go") ? "torment-go"
                : Has("I will follow the path of the Fallen") ? "bastion-karana"
                : Has("portal's destination") ? "solusek-miak"
                : Has("what lore") ? "knowledge-maelin"
                : Has("information") ? (In("Knowledge") ? "knowledge-maelin" : "justice-info")
                : null;
        }

        /// <summary>A planar projection is the same in every zone: the zone, and the boss killed last, tell which it is.</summary>
        private string? Projection() =>
            Heard("Bertoxxulous is slain") ? "decay-bertoxxulous"
            : In("Plane of Disease") ? "disease-grummus"
            : In("Lxanvom") ? "decay-bertoxxulous"
            : In("Terris") ? "nightmare-terris"
            : In("Torment") ? "torment-saryrn"
            : In("Plane of Valor") ? "valor-aerindar"
            : In("Temple of Marr") ? "honor-marr"
            : In("Drunder") ? (_kill.Mob.Contains("Vallon", StringComparison.Ordinal) ? "tactics-vallon" : _kill.Mob.Contains("Tallon", StringComparison.Ordinal) ? "tactics-tallon"
                : _kill.Mob.Contains("Rallos", StringComparison.Ordinal) ? "tactics-rallos" : null)
            : InTower ? "solusek-ro"
            : In("Doomfire") ? "fire-fennin"
            : In("Eryslai") ? "air-xegony"
            : In("Coirnav") ? "water-coirnav"
            : In("Vegarlson") ? "earth-arbitor"
            : In("Ragrax") ? "earth-rathe"
            : Heard("return to me with the ward") ? "disease-grummus"
            : Heard("recognize the voice in your mind to be Thelin") ? "nightmare-terris"
            : Heard("knowledge that Mithaniel Marr once held") ? "honor-marr"
            : null;

        private bool Heard(string words) => _heard.Any(h => h.Text.Contains(words, StringComparison.Ordinal));

        /// <summary>For a phrase that wasn't recognised: who answered.</summary>
        private static string? OfAnswer(string text) =>
            text.StartsWith("Adler Fuirstel tells you, 'The ward", StringComparison.Ordinal) ? "disease-ward"
            : text.StartsWith("The Tribunal tells you, 'You have completed a trial", StringComparison.Ordinal) ? "justice-tribunal"
            : text.StartsWith("Karana begins to laugh", StringComparison.Ordinal) ? "bastion-karana"
            : null;
    }
}
