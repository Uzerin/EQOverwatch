using Xunit;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Services;

namespace EQOverwatch.Core.Tests;

public sealed class YourAlertsOnceTests
{
    private static readonly DateTime T0 = new(2026, 12, 18, 20, 0, 0, DateTimeKind.Utc);

    private static TriggerDefinition Aoe(string display) => new()
    {
        Name = "AoE",
        Pattern = @"^You have taken \d+ points of damage",
        Actions = TriggerActions.TextOverlay | TriggerActions.Audio | TriggerActions.CountdownTimer,
        DisplayText = display,
        AudioText = "AoE hit",
        DurationSeconds = 20,
    };

    [Fact]
    public void An_aoe_that_hits_every_character_you_play_speaks_and_shows_once_but_times_each()
    {
        var engine = new TriggerEngineService();
        engine.SetTriggers(new[] { Aoe("AoE hit") });
        var heard = new List<TriggerFiredEvent>();
        engine.TriggerFired += heard.Add;

        string[] chars = { "Alphatank", "Betaheals", "Gammanuke", "Deltaslow", "Epsilonbard" };
        for (int i = 0; i < chars.Length; i++)
        {
            engine.OnLine(chars[i], "You have taken 4200 points of damage.", T0.AddMilliseconds(150 * i));
        }

        Assert.Equal(1, heard.Count(e => e.Actions.HasFlag(TriggerActions.Audio)));
        Assert.Equal(1, heard.Count(e => e.Actions.HasFlag(TriggerActions.TextOverlay)));
        Assert.Equal(5, heard.Count(e => e.Actions.HasFlag(TriggerActions.CountdownTimer)));

        // The next AoE a few seconds later alerts again; the same character hit twice alerts each time.
        engine.OnLine("Alphatank", "You have taken 3900 points of damage.", T0.AddSeconds(6));
        engine.OnLine("Betaheals", "You have taken 3900 points of damage.", T0.AddSeconds(6.2));
        engine.OnLine("Alphatank", "You have taken 100 points of damage.", T0.AddSeconds(6.5));
        Assert.Equal(3, heard.Count(e => e.Actions.HasFlag(TriggerActions.Audio)));
    }

    [Fact]
    public void Text_with_the_characters_name_still_shows_for_each_while_the_same_words_are_spoken_once()
    {
        var engine = new TriggerEngineService();
        engine.SetTriggers(new[] { Aoe("${Character} hit") });
        var heard = new List<TriggerFiredEvent>();
        engine.TriggerFired += heard.Add;

        engine.OnLine("Alphatank", "You have taken 4200 points of damage.", T0);
        engine.OnLine("Betaheals", "You have taken 4200 points of damage.", T0.AddMilliseconds(300));

        Assert.Equal(2, heard.Count(e => e.Actions.HasFlag(TriggerActions.TextOverlay)));
        Assert.Equal(1, heard.Count(e => e.Actions.HasFlag(TriggerActions.Audio)));
    }

    [Fact]
    public void A_trigger_turned_off_may_no_longer_speak_what_it_queued()
    {
        var engine = new TriggerEngineService();
        TriggerDefinition aoe = Aoe("AoE hit");
        engine.SetTriggers(new[] { aoe });
        Assert.True(engine.MayStillAlert(aoe.Id, Guid.Empty, T0));
        engine.SetTriggers(Array.Empty<TriggerDefinition>());
        Assert.False(engine.MayStillAlert(aoe.Id, Guid.Empty, T0));
        Assert.True(engine.MayStillAlert(Guid.NewGuid(), Guid.Empty, T0)); // not a trigger (a spell timer's voice)
        engine.SetTriggers(new[] { aoe });
        Assert.True(engine.MayStillAlert(aoe.Id, Guid.Empty, T0));
    }
}
