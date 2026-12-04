using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Settings;
using Xunit;

namespace EQOverwatch.App.Tests;

public sealed class V183AppTests
{
    [Fact]
    public void A_spell_starts_on_my_characters_and_saves_its_track_on_ticks()
    {
        int changes = 0;
        var row = new TrackedSpellRowViewModel(new TrackedSpellSetting { SpellId = 7, SpellName = "Spirit of Wolf" }, null, _ => changes++);
        Assert.Equal(TrackTargets.MyCharacters, row.TrackOn);
        Assert.True(row.TrackMine);

        row.TrackRaid = true;
        row.TrackOog = true;
        row.TrackMine = false;
        Assert.Equal(3, changes);
        Assert.Equal(TrackTargets.Raid | TrackTargets.Oog, row.ToSetting().TrackOn);
    }

    [Fact]
    public void An_extra_character_can_be_treated_as_oog()
    {
        int changes = 0;
        var row = new CharacterInfoRow("Friendo", "frostreaver", treatChanged: _ => changes++);
        Assert.Equal("My Characters", row.TreatAs);
        row.TreatAs = "OOG";
        Assert.True(row.IsOog);
        Assert.Equal(1, changes);
    }
}
