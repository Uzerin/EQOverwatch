using EQOverwatch.Core.Firsts;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1290SharedTimerTests
{
    private const string Boss = "Lord Testmaker";
    private static readonly DateTime Start = new(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);

    private static EncounterSnapshot Fight(int id, params (int Seconds, string Spell)[] casts) =>
        new(id, Boss, Start, Start.AddMinutes(5), 300, 1000, false, Array.Empty<ParticipantSnapshot>(),
            BossCasts: casts.Select(c => new BossCastSnapshot(Start.AddSeconds(c.Seconds), c.Spell)).ToArray());

    [Fact]
    public void Shared_timers_fill_in_spells_your_fights_do_not_show_and_your_recast_wins()
    {
        var fights = new[] { Fight(1, (10, "Fire Rain"), (40, "Fire Rain"), (70, "Fire Rain"), (100, "Fire Rain")) };
        var shared = new[]
        {
            new SharedBossTimer(Boss, "Fire Rain", 33, 50, 9, 4),
            new SharedBossTimer(Boss, "Mind Shatter", 45, 38, 6, 2),
            new SharedBossTimer("Someone Else", "Gaze", 60, 10, 2, 1),
        };

        IReadOnlyList<RaidTriggerSuggestion> found = RaidTriggerSuggester.Suggest(Boss, fights, shared);

        Assert.Equal(2, found.Count);
        RaidTriggerSuggestion fire = found.Single(f => f.SpellName == "Fire Rain");
        Assert.Equal(30, fire.RecastSeconds);
        Assert.True(fire.Yours);
        Assert.Equal(4, fire.SharedBy);
        Assert.Equal(54, fire.Casts);
        Assert.Equal(10, fire.Fights);

        RaidTriggerSuggestion mind = found.Single(f => f.SpellName == "Mind Shatter");
        Assert.False(mind.Yours);
        Assert.Equal(45, mind.RecastSeconds);
        Assert.Equal(2, mind.SharedBy);
        Assert.Equal("begins casting Mind Shatter.", mind.MatchText);
    }

    [Fact]
    public void A_boss_you_never_fought_gets_the_shared_suggestions()
    {
        RaidTriggerSuggestion only = Assert.Single(RaidTriggerSuggester.Suggest(Boss, Array.Empty<EncounterSnapshot>(),
            new[] { new SharedBossTimer(Boss, "Wail", 25, 140, 31, 1) }));
        Assert.Equal("Wail", only.SpellName);
        Assert.Equal(1, only.SharedBy);
    }

    [Fact]
    public void Gather_keeps_every_spells_gaps_even_when_too_few_to_suggest()
    {
        IReadOnlyDictionary<string, SpellGaps> gaps = RaidTriggerSuggester.Gather(Boss, new[] { Fight(1, (10, "Smash"), (25, "Smash"), (26, "Smash")) });
        SpellGaps smash = gaps["smash"];
        Assert.Equal(new[] { 15.0 }, smash.Gaps); // the 1-second gap is too short to count
        Assert.Equal(3, smash.Casts);
        Assert.Null(RaidTriggerSuggester.Evaluate(Boss, smash));
    }

    [Fact]
    public void Timers_pack_and_parse()
    {
        string packed = HttpRaidBossMarksService.PackTimers(new[]
        {
            new BossTimerGaps(Boss, "Wail", 4, 1, Enumerable.Repeat(25, 300).ToList()),
            new BossTimerGaps(Boss, "Empty", 1, 1, Array.Empty<int>()),
        });
        Assert.Contains("\"format\":\"EQOverwatchTimers\"", packed);
        Assert.DoesNotContain("Empty", packed);
        Assert.Equal(HttpRaidBossMarksService.MaxGaps, packed.Split("25").Length - 1);

        SharedBossTimer timer = Assert.Single(HttpRaidBossMarksService.ParseTimers(
            "{\"timers\":[{\"m\":\"Lord Testmaker\",\"s\":\"Wail\",\"r\":25,\"c\":140,\"f\":31,\"n\":3},{\"m\":\"\",\"s\":\"x\",\"r\":1}]}"));
        Assert.Equal(new SharedBossTimer(Boss, "Wail", 25, 140, 31, 3), timer);
    }
}
