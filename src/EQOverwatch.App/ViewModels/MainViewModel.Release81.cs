using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Experience;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Services;

namespace EQOverwatch.App.ViewModels;

// Release 81: follow and pet buff alerts, rolls and linkdead players on the Tells overlay, level-up notifications and the bonus XP notice.
public partial class MainViewModel
{
    /// <summary>The same character's follow alert is not repeated sooner than this.</summary>
    public static readonly TimeSpan FollowQuiet = TimeSpan.FromSeconds(20);

    /// <summary>A Windows notification when one of your characters gains a level while EverQuest is not the active window.</summary>
    [ObservableProperty]
    private bool _levelUpToast = true;

    /// <summary>Speak "X stopped following" when one of your characters stops auto-following.</summary>
    [ObservableProperty]
    private bool _followAlert = true;

    /// <summary>Speak "pet X faded" when a buff on one of your pets wears off.</summary>
    [ObservableProperty]
    private bool _petBuffAlert;

    /// <summary>Show /random rolls and players gone linkdead on the Tells overlay for 30 seconds.</summary>
    [ObservableProperty]
    private bool _tellsOverlayNotices = true;

    /// <summary>"Bonus XP looks active (+50%)" on the Leveling tab while your kills give well over the usual experience, else empty.</summary>
    [ObservableProperty]
    private string _bonusXpText = string.Empty;

    /// <summary>
    /// Raised on the tailing thread for a notification that only shows while EverQuest is not the active window (a level-up) or always
    /// (bonus XP started). The app shows it on the UI thread.
    /// </summary>
    public event Action<NoticeInfo, bool>? LiveNoticeRequested;

    private readonly BonusXpDetector _bonusXp = new();

    partial void OnLevelUpToastChanged(bool value) => SaveUnlessRestoring();

    partial void OnFollowAlertChanged(bool value) => SaveUnlessRestoring();

    partial void OnPetBuffAlertChanged(bool value) => SaveUnlessRestoring();

    /// <summary>Auto-detect your groups and raids and leave everyone else out of the DPS parse (off: everybody shows).</summary>
    [ObservableProperty]
    private bool _onlyPartyInParse;

    /// <summary>The notice under the tick: raids need a raid dump.</summary>
    public const string PartyDetectNotice =
        "Raids need a raid dump: after you join and when the raid changes, open the Raid window and click Dump (or type /outputfile raid). " +
        "Restricted instances (the Agent of Change) are detected by themselves. Groups are learned from joins, group chat, and who fights and heals with you.";

    partial void OnOnlyPartyInParseChanged(bool value)
    {
        _pipeline.LiveDps.OnlyParty = value;
        _pipeline.HistoricalDps.OnlyParty = value;
        if (_restoring)
        {
            return;
        }

        RequestSave();
        RestartReloadAll(); // every fight is parsed again with or without the filter
    }

    private int _partyDirty;

    /// <summary>Saves the groups and raids when they changed (the logs' lines arrive on the tailing thread).</summary>
    private void SavePartyIfChanged()
    {
        if (Interlocked.Exchange(ref _partyDirty, 0) == 1)
        {
            SaveUnlessRestoring();
        }
    }

    /// <summary>The raid roster dumps go to both parses, so a raid you joined is known in full once you /outputfile raid.</summary>
    private void PushRaidRosters()
    {
        var rosters = _raidRoster.Records().Select(r => (r.Taken, r.Members.Select(m => m.Name))).ToList();
        _pipeline.LiveDps.Party.SetRosters(rosters);
        _pipeline.HistoricalDps.Party.SetRosters(rosters);
    }

    private void InitializeParty()
    {
        PartyTracker party = _pipeline.LiveDps.Party;
        _pipeline.Buffs.SetPartyProbe((name, server) => party.Membership(name, DateTime.Now, server));
        _pipeline.LiveDps.OnlyParty = OnlyPartyInParse;
        _pipeline.HistoricalDps.OnlyParty = OnlyPartyInParse;
        _pipeline.LiveDps.Party.Changed += () => Interlocked.Exchange(ref _partyDirty, 1);
        _raidRoster.Changed += PushRaidRosters;
        PushRaidRosters();
    }

    partial void OnTellsOverlayNoticesChanged(bool value) => SaveUnlessRestoring();

    private void InitializeNotices()
    {
        _pipeline.LiveDps.Notice += OnNotice;
        InitializeInterruptAlerts();
        _pipeline.MobExperience.SetWeakProbe(mob => _mobLevels.Find(mob)?.Traits.HasFlag(Core.Parsing.MobTraits.Weak) == true);
        _pipeline.MobExperience.LiveKill += _bonusXp.Observe;
        _bonusXp.Changed += active =>
        {
            UpdateBonusXpText(DateTime.UtcNow);
            if (active)
            {
                LiveNoticeRequested?.Invoke(new NoticeInfo("Bonus XP looks active", "Your last kills gave well over the usual experience."), false);
            }
        };
    }

    /// <summary>The Leveling tab's bonus line: Lesson of the Devoted while it runs, and a bonus your kills show on top of it.</summary>
    private void UpdateBonusXpText(DateTime nowUtc)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        var lines = new List<string>();
        if (LessonText(nowUtc) is { Length: > 0 } lesson)
        {
            lines.Add(lesson);
        }

        if (_bonusXp.Active)
        {
            lines.Add($"Bonus XP looks active (+{((_bonusXp.Boost - 1) * 100).ToString("0", culture)}% over your usual kills).");
        }

        BonusXpText = string.Join(Environment.NewLine, lines);
    }

    /// <summary>"Lesson of the Devoted: +100% XP, 24 min left." for your characters in the game, by name when it isn't the same for all.</summary>
    private string LessonText(DateTime nowUtc)
    {
        var playing = Logs.Where(l => !string.IsNullOrEmpty(l.CharacterName) && _pipeline.Activity.LastLineOn(l.CharacterName, l.ServerName) is var last
                && nowUtc - last <= TimeSpan.FromMinutes(5))
            .Select(l => (l.CharacterName, Minutes: (int)Math.Ceiling(_pipeline.Lessons.Left(l.CharacterName, l.ServerName ?? string.Empty, nowUtc).TotalMinutes)))
            .ToList();
        var on = playing.Where(p => p.Minutes > 0).ToList();
        if (on.Count == 0)
        {
            return string.Empty;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        string left = on.Count == playing.Count && on.Max(p => p.Minutes) - on.Min(p => p.Minutes) <= 1
            ? $"{on.Min(p => p.Minutes).ToString(culture)} min left"
            : string.Join(", ", on.Select(p => $"{p.CharacterName} {p.Minutes.ToString(culture)} min left"));
        return $"{Core.Experience.LessonClock.SpellName}: +100% XP, {left}.";
    }

    /// <summary>The bonus XP detector, for tests.</summary>
    public BonusXpDetector BonusXp => _bonusXp;

    internal void OnNotice(string character, NoticeLine notice)
    {
        DateTime now = BoxAlertClock();
        if (OnControlNotice(character, notice, now))
        {
            return;
        }

        if (notice.Kind == NoticeKind.LevelUp && _ownCharacters.ContainsKey(character))
        {
            NoticeNewSpells(character, notice.Value, now);
        }

        switch (notice.Kind)
        {
            case NoticeKind.FollowBroke when FollowAlert && _ownCharacters.ContainsKey(character):
                if (!RecentlyAlerted("follow|" + character, now, FollowQuiet))
                {
                    _pipeline.Triggers.PublishAudio(BoxAlertSourceId, BoxAlertSourceName, character, $"{character} stopped following", now);
                }

                break;

            case NoticeKind.PetBuffFaded when PetBuffAlert && _ownCharacters.ContainsKey(character):
                _pipeline.Triggers.PublishAudio(BoxAlertSourceId, BoxAlertSourceName, character, $"pet {notice.Name} faded", now);
                break;

            case NoticeKind.Linkdead when TellsOverlayNotices && !_ownCharacters.ContainsKey(notice.Name):
                _pipeline.Notices.Add("linkdead", $"{notice.Name} went linkdead", now);
                break;

            case NoticeKind.Roll when TellsOverlayNotices:
                CultureInfo culture = CultureInfo.CurrentCulture;
                _pipeline.Notices.Add("roll",
                    $"Roll  {notice.Name}  {notice.Value.ToString(culture)}  ({notice.Low.ToString(culture)}–{notice.High.ToString(culture)})", now);
                break;

            case NoticeKind.LevelUp when LevelUpToast && _ownCharacters.ContainsKey(character):
                LiveNoticeRequested?.Invoke(new NoticeInfo($"{character} reached level {notice.Value.ToString(CultureInfo.CurrentCulture)}", "Ding!"), true);
                break;
        }
    }
}
