using EQOverwatch.Core.Characters;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class V180Tests
{
    private static string L(string time, string message) => $"[Mon Oct 05 {time} 2026] {message}";

    [Fact]
    public void Gate_casts_count_completed_and_collapsed_but_not_fizzles()
    {
        var store = new LogTallyStore();
        store.ReadLines("Porter", "frostreaver", new[]
        {
            L("17:20:00", "You begin casting Gate."),
            L("17:20:05", "LOADING, PLEASE WAIT..."),
            L("17:22:55", "You begin casting Gate."),
            L("17:22:59", "Your gate is too unstable, and collapses."),
            L("17:25:00", "You begin casting Gate III."),
            L("17:25:01", "Your spell fizzles!"),
            L("17:26:00", "You begin casting Gate."),
            L("17:26:06", "You have entered The Plane of Knowledge."),
            L("17:27:00", "You begin casting Gatecaller's Bane."),
            L("17:27:05", "You have entered Greater Faydark."),
        });

        Assert.Equal((3, 1), store.Gate("Porter", "frostreaver"));
        Assert.Equal((3, 1), store.GateOnServer("frostreaver"));
        Assert.Equal((0, 0), store.Gate("Porter", "oakwynd"));
    }

    [Fact]
    public void Feign_failures_are_counted_by_the_skill_at_the_time()
    {
        var store = new LogTallyStore();
        store.ReadLines("Kickz", "frostreaver", new[]
        {
            L("10:00:00", "Kickz has fallen to the ground."),
            L("10:00:10", "You have become better at Feign Death! (9)"),
            L("10:00:20", "Kickz has fallen to the ground."),
            L("10:00:30", "You have become better at Feign Death! (10)"),
            L("10:00:40", "You have become better at Feign Death! (11)"),
            L("10:00:50", "Kickz has fallen to the ground."),
            L("10:01:00", "Otherguy has fallen to the ground."),
        });

        IReadOnlyList<FeignBracket> brackets = store.Feign("Kickz", "frostreaver");
        Assert.Equal(new[] { 0, 1, 11 }, brackets.Select(b => b.From));
        Assert.Equal(new[] { 1, 1, 1 }, brackets.Select(b => b.Fails));
        Assert.Equal(new[] { 0, 2, 1 }, brackets.Select(b => b.SkillUps));
        Assert.Equal("11–20", brackets[2].Range);
    }

    [Fact]
    public void Gate_and_feign_are_kept_per_persona_and_the_spell_counts_its_casts()
    {
        var store = new LogTallyStore();
        // The log says Warrior until 10:30, then Bard: the ability is still the monk's and the spell the necromancer's.
        store.SetPersonaResolver((_, _, utc) => utc.ToLocalTime().TimeOfDay < TimeSpan.FromHours(10.5) ? "Warrior" : "Bard");
        store.ReadLines("Kickz", "frostreaver", new[]
        {
            L("10:00:00", "You have become better at Feign Death! (25)"),
            L("10:00:10", "Kickz has fallen to the ground."),
            L("11:00:00", "You begin casting Feign Death."),
            L("11:00:03", "Kickz has fallen to the ground."),
            L("11:01:00", "You begin casting Death Peace."),
            L("11:02:00", "You begin casting Feign Death."),
            L("11:02:01", "Your spell is interrupted."),
            L("11:05:00", "You begin casting Gate."),
            L("11:05:05", "LOADING, PLEASE WAIT..."),
        });

        Assert.Equal((0, 0), store.Gate("Kickz", "frostreaver", "Warrior"));
        Assert.Equal((1, 0), store.Gate("Kickz", "frostreaver", "bard"));
        Assert.Empty(store.Feign("Kickz", "frostreaver", "Warrior"));
        Assert.Equal((1, 0), store.Gate("Kickz", "frostreaver"));
        FeignBracket monk = Assert.Single(store.Feign("Kickz", "frostreaver", "Monk"));
        Assert.Equal((21, 1, 1), (monk.From, monk.Fails, monk.SkillUps));
        FeignBracket spell = Assert.Single(store.Feign("Kickz", "frostreaver", "Necromancer"));
        Assert.Equal((FeignBracket.Spell, 1, 2, "Spell"), (spell.From, spell.Fails, spell.Casts, spell.Range));
        Assert.Equal(new[] { "Monk", "Necromancer" }, store.Feign("Kickz", "frostreaver").Select(b => b.Persona));
    }

    [Fact]
    public void Coin_counts_completed_trades_both_ways_and_daily_corpse_and_split()
    {
        var store = new LogTallyStore();
        store.ReadLines("Porter", "frostreaver", new[]
        {
            L("13:34:10", "Boxer has offered you 5 gold."),
            L("13:34:11", "Boxer has offered you 5 silver."),
            L("13:34:16", "You complete the trade with Boxer."),
            L("15:32:24", "You offered 5 Silver to Boxer."),
            L("15:32:28", "You complete the trade with Boxer."),
            L("15:40:00", "Boxer has offered you 9 platinum."),
            L("15:40:05", "Boxer has cancelled the trade."),
            L("15:41:00", "You complete the trade with Boxer."),
            L("16:00:00", "You receive 2 platinum and 3 gold from the corpse (with a bonus)."),
            L("16:05:00", "You receive 1 platinum as your split."),
            L("16:06:00", "You receive 4 gold as your split (with a bonus)."),
        });

        IReadOnlyList<CoinEntry> coin = store.Coin();
        Assert.Equal(new long[] { 550, -50 }, coin.Where(c => c.Source == CoinSource.Trade).Select(c => c.Copper));
        Assert.All(coin.Where(c => c.Source == CoinSource.Trade), c => Assert.Equal("Boxer", c.With));
        Assert.Equal(2300, coin.Single(c => c.Source == CoinSource.Corpse).Copper);
        Assert.Equal(1400, coin.Single(c => c.Source == CoinSource.Split).Copper);
    }

    private const string Ini = "[Defaults]\r\nA=1\r\n[Socials]\r\nPage10Button1Name=Mine\r\nPage10Button1Line1=/say hi\r\n\r\n[HotButtons6]\r\nPage1Button1=E0,@-1,0000000000000000,0,Mine,\r\n";

    [Fact]
    public void Hotbar_buttons_are_added_once_with_no_rods_only_for_classes_without_mana()
    {
        Assert.Equal(new[] { "Data 1", "Data 2", "Data 3" }, HotbarButtons.Missing(Ini, HotbarButtons.For("CLR")));
        Assert.Equal(new[] { "Data 1", "Data 2", "No Rods", "Data 3" }, HotbarButtons.Missing(Ini, HotbarButtons.For("MNK")));

        string? added = HotbarButtons.Add(Ini, HotbarButtons.For("MNK"));
        Assert.NotNull(added);
        Assert.Empty(HotbarButtons.Missing(added!, HotbarButtons.For("MNK")));
        Assert.Null(HotbarButtons.Add(added!, HotbarButtons.For("MNK")));
        Assert.Contains("Page10Button1Name=Mine\r\n", added, StringComparison.Ordinal); // the user's own social is kept
        Assert.Contains("Page9Button1Name=Data 1\r\n", added, StringComparison.Ordinal); // page 10 button 1 was taken
        Assert.Contains("Page10Button2Name=Data 2\r\n", added, StringComparison.Ordinal);
        Assert.Contains("Page1Button1=E0,", added, StringComparison.Ordinal);
        Assert.Contains("Page1Button2=E96,@-1,0000000000000000,0,Data 1,", added, StringComparison.Ordinal);
        Assert.Contains("Page1Button4=E110,@-1,0000000000000000,0,No Rods,", added, StringComparison.Ordinal);
        Assert.Equal("WAR", HotbarButtons.ClassCode("Warrior"));
        Assert.Equal("SHD", HotbarButtons.ClassCode("Shadow Knight"));
    }

    [Fact]
    public void Hotbar_buttons_create_missing_sections()
    {
        string? added = HotbarButtons.Add("[Defaults]\nA=1\n", HotbarButtons.For("WIZ"));
        Assert.NotNull(added);
        Assert.Contains("[Socials]\nPage10Button1Name=Data 1\n", added, StringComparison.Ordinal);
        Assert.Contains("[HotButtons6]\nPage1Button1=E108,", added, StringComparison.Ordinal);
        Assert.DoesNotContain("No Rods", added, StringComparison.Ordinal);
    }
}
