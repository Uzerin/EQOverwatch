using System.Globalization;
using EQOverwatch.Core.Attendance;
using EQOverwatch.Core.Experience;
using EQOverwatch.Core.Tlp;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class V1_4_3Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqv143-" + Guid.NewGuid().ToString("N"));

    public V1_4_3Tests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Stamp(int seconds) =>
        new DateTime(2026, 7, 17, 20, 50, 0).AddSeconds(seconds).ToString("[ddd MMM dd HH:mm:ss yyyy] ", CultureInfo.InvariantCulture);

    [Fact]
    public void Kills_after_a_class_persona_switch_count_at_that_personas_level()
    {
        string log = Path.Combine(_dir, "eqlog_Stackprime_frostreaver.txt");
        File.WriteAllLines(log, new[]
        {
            Stamp(0) + "[60 Druid] Stackprime (Wood Elf) ZONE: gfaydark",
            Stamp(10) + "You gain experience! (0.100%)",
            Stamp(10) + "You have slain a fairy dragon!",
            Stamp(20) + "Your Druid equipment set has been saved.",
            Stamp(25) + "You successfully loaded your Bard equipment set.",
            Stamp(30) + "You gain party experience (with a bonus)! (11.700%)",
            Stamp(30) + "You have slain orc pawn!",
            Stamp(40) + "You have gained a level! Welcome to level 2!",
            Stamp(40) + "You gain party experience (with a bonus)! (11.700%)",
            Stamp(40) + "You have slain orc pawn!",
            Stamp(50) + "You successfully loaded your Druid equipment set.",
            Stamp(60) + "You gain experience! (0.100%)",
            Stamp(60) + "You have slain a fairy dragon!",
        });
        var store = new MobExperienceStore();
        Assert.True(store.ScanLog(log, "Stackprime", "frostreaver", currentLevel: 60));

        Assert.Equal(
            new[] { (60, "a fairy dragon", 2), (1, "orc pawn", 2) }, // the level-up kill counts at 1, the one before waits for it
            store.Rows("Stackprime", "frostreaver").Select(r => (r.Level, r.Mob, r.Kills)).ToArray());
    }

    [Fact]
    public void A_new_persona_starts_at_level_one_and_a_persona_switched_to_without_a_loaded_line_is_not_the_old_one()
    {
        string log = Path.Combine(_dir, "eqlog_Oodles_frostreaver.txt");
        File.WriteAllLines(log, new[]
        {
            Stamp(0) + "[60 Virtuoso (Bard)] Oodles (Half Elf) ZONE: gfaydark",
            Stamp(10) + "Your Bard equipment set has been saved.",
            Stamp(10) + "It will take you about 30 seconds to create a new persona. ",
            Stamp(60) + "You gain experience! (9.000%)",
            Stamp(60) + "You have slain a decaying skeleton!",
            Stamp(100) + "Your Cleric equipment set has been saved.", // the new persona gets its name
            Stamp(105) + "You successfully loaded your Bard equipment set.",
            Stamp(110) + "You gain experience! (0.100%)",
            Stamp(110) + "You have slain a fairy dragon!",
            Stamp(200) + "Your Bard equipment set has been saved.", // left with no "loaded" line: on a persona not named yet
            Stamp(260) + "You gain experience! (8.000%)",
            Stamp(260) + "You have slain a decaying skeleton!",
            Stamp(300) + "Your Cleric equipment set has been saved.", // names the persona those kills were made on
        });
        var store = new MobExperienceStore();
        Assert.True(store.ScanLog(log, "Oodles", "frostreaver", currentLevel: 60));

        Assert.Equal(new[] { (60, "a fairy dragon", 1), (1, "a decaying skeleton", 2) },
            store.Rows("Oodles", "frostreaver").Select(r => (r.Level, r.Mob, r.Kills)).ToArray());
    }

    [Fact]
    public void Live_kills_after_a_persona_switch_are_not_counted_at_the_characters_level()
    {
        var store = new MobExperienceStore();
        store.SetLevelProvider((_, _) => 60);
        var t = new DateTime(2026, 7, 18, 3, 0, 0, DateTimeKind.Utc);
        store.OnLine("Stackprime", "frostreaver", "Your Druid equipment set has been saved.", t);
        store.OnLine("Stackprime", "frostreaver", "You successfully loaded your Bard equipment set.", t.AddSeconds(1));
        store.OnLine("Stackprime", "frostreaver", "[3 Bard] Stackprime (Wood Elf) ZONE: gfaydark", t.AddSeconds(2));
        store.OnLine("Stackprime", "frostreaver", "You gain party experience! (11.700%)", t.AddSeconds(10));
        store.OnLine("Stackprime", "frostreaver", "You have slain orc pawn!", t.AddSeconds(10));
        store.OnLine("Stackprime", "frostreaver", "You successfully loaded your Druid equipment set.", t.AddSeconds(20));
        store.OnLine("Stackprime", "frostreaver", "You gain experience! (0.100%)", t.AddSeconds(30));
        store.OnLine("Stackprime", "frostreaver", "You have slain a fairy dragon!", t.AddSeconds(30));
        store.OnLine("Stackprime", "frostreaver", "Auto attack is on.", t.AddSeconds(40));

        Assert.Equal(new[] { (60, "a fairy dragon"), (3, "orc pawn") },
            store.Rows("Stackprime", "frostreaver").Select(r => (r.Level, r.Mob)).ToArray());
    }

    [Fact]
    public void Every_guild_with_a_roster_dump_can_be_read()
    {
        File.WriteAllLines(Path.Combine(_dir, "Frost Knights_frostreaver-20261120-200000.txt"), new[] { "Brakaeth\t60\tCleric\tOfficer\t\t11/20/26\t" });
        File.WriteAllLines(Path.Combine(_dir, "Ember Pact_frostreaver-20261121-200000.txt"), new[] { "Kolur\t60\tWarrior\tMember\t\t11/21/26\t" });

        Assert.Equal(new[] { ("Ember Pact", "frostreaver"), ("Frost Knights", "frostreaver") }, GuildRoster.Guilds(_dir));
        Assert.Equal("Brakaeth", GuildRoster.ReadNewest(_dir, "frostreaver", "Frost Knights")!.Value.Members.Single().Name);
        Assert.Equal("Ember Pact", GuildRoster.ReadNewest(_dir, "frostreaver")!.Value.Guild);
    }

    [Theory]
    [InlineData("frostreaver", "Frostreaver")]
    [InlineData("others", "Normal Loot Servers")]
    [InlineData("All servers", "All servers")]
    [InlineData("test", "Test")]
    public void Server_names_are_shown_capitalized(string server, string shown) => Assert.Equal(shown, ServerNames.Display(server));
}
