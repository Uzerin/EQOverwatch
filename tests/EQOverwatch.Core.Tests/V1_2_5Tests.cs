using System.Text.Json.Nodes;
using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class V1_2_5Tests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 11, 14, 20, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqv125-" + Guid.NewGuid().ToString("N"));

    public V1_2_5Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("Topdamage", "General Reparm", true)]        // a player slain by a mob
    [InlineData("Gibartik", "a frost giant", true)]          // a pet slain by a mob
    [InlineData("Trakanon", "Rahtoo", false)]                // a named mob slain by a player
    [InlineData("Tijoely", "Rahtoo`s warder", false)]        // slain by a player's pet
    [InlineData("a frost giant", "Lord Ghiosk", false)]      // a charmed mob's kill is still a kill
    [InlineData("Vulak`Aerr", "General Reparm", false)]      // no player has a ` in the name
    [InlineData("phoboplasm", "a dark wolf", false)]         // players' names start with a capital
    public void A_death_by_a_mob_is_not_a_kill(string victim, string killer, bool death) =>
        Assert.Equal(death, DropStore.IsDeathByMob(victim, killer));

    private static DropStore Store()
    {
        var store = new DropStore();
        store.SetZoneProvider((_, _) => "Crushbone");
        return store;
    }

    [Fact]
    public void Logs_read_under_old_rules_replace_what_was_shared()
    {
        string path = Path.Combine(_dir, "drops.json");
        DropStore store = Store();
        store.SetStoragePath(path);
        store.OnLine("Kel", "frostreaver", "Topdamage has been slain by General Reparm!", T0);
        store.OnLine("Kel", "frostreaver", "Orc pawn was slain by Kel!", T0.AddSeconds(60));
        store.OnLine("Kel", "frostreaver", "--Kel has looted an Orc Scalp from orc pawn's corpse.--", T0.AddSeconds(62));
        SharedDropsUpload first = store.ExportShared("frostreaver")!;
        Assert.Equal((1, 1, false), (first.Kills, first.Drops, first.Replace)); // the player's death is not a kill
        store.RecordSharedUpload("frostreaver", T0.AddMinutes(5), first.Through);
        store.Flush();

        // Saved by an older version: the logs are read again, and the next upload replaces the old one.
        JsonNode saved = JsonNode.Parse(File.ReadAllText(path))!;
        saved["ReadRules"] = 2;
        File.WriteAllText(path, saved.ToJsonString());
        DropStore again = Store();
        again.SetStoragePath(path);
        Assert.True(again.ReplacesUploads("frostreaver"));
        SharedDropsUpload replace = again.ExportShared("frostreaver")!;
        Assert.True(replace.Replace);
        Assert.Equal(1, replace.Kills); // everything, not just what is new
        again.RecordSharedUpload("frostreaver", T0.AddDays(1), replace.Through);
        Assert.False(again.ReplacesUploads("frostreaver"));
    }
}
