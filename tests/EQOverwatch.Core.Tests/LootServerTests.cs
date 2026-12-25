using EQOverwatch.Core.Drops;
using EQOverwatch.Core.Loot;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>Loot is filed under the server of the log it came from, kept once, and read in every shape.</summary>
public sealed class LootServerTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 21, 5, 30, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqo-lootsrv-" + Guid.NewGuid().ToString("N"));

    public LootServerTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Live_loot_uses_the_logs_server_and_a_you_line_is_the_same_loot()
    {
        // The same name plays on two servers: the name alone would guess the wrong one.
        var loot = new LootTracker { ServerLookup = _ => "vaniki" };
        loot.OnLine("Shieldwall", "frostreaver", "--You have looted a Spell: Cloak of the Akheva from Diabo Xi Xin's corpse.--", Now);
        loot.OnLine("Mendwell", "frostreaver", "--Shieldwall has looted a Spell: Cloak of the Akheva from Diabo Xi Xin's corpse.--", Now.AddSeconds(1));
        loot.OnLine("Mendwell", "frostreaver", "--Gearbox has looted a Glowing Orb of Luclinite from Diabo Xi Xin.--", Now.AddSeconds(2));

        Assert.Equal(new[] { "Shieldwall|Spell: Cloak of the Akheva|Diabo Xi Xin|frostreaver", "Gearbox|Glowing Orb of Luclinite|Diabo Xi Xin|frostreaver" },
            loot.Entries.Select(e => $"{e.Looter}|{e.Item}|{e.Mob}|{e.Server}"));
    }

    [Fact]
    public void Reading_the_logs_again_puts_misfiled_and_doubled_loot_right()
    {
        string a = Path.Combine(_dir, "eqlog_Shieldwall_frostreaver.txt");
        string b = Path.Combine(_dir, "eqlog_Mendwell_frostreaver.txt");
        File.WriteAllLines(a, new[]
        {
            "[Fri Nov 20 21:29:51 2026] --Porter has looted a Cloak of the Black Wind from Diabo Xi Xin's corpse.--",
            "[Fri Nov 20 21:30:07 2026] --You have looted a Spell: Cloak of the Akheva from Diabo Xi Xin's corpse.--",
        });
        File.WriteAllLines(b, new[]
        {
            "[Fri Nov 20 21:29:51 2026] --Porter has looted a Cloak of the Black Wind from Diabo Xi Xin's corpse.--",
            "[Fri Nov 20 21:30:07 2026] Shieldwall won the need roll on 1 item(s): Spell: Cloak of the Akheva with a roll of 981.",
            "[Fri Nov 20 21:30:07 2026] --Shieldwall has looted a Spell: Cloak of the Akheva from Diabo Xi Xin's corpse.--",
        });

        var oldLive = new DateTime(2026, 11, 20, 21, 29, 52);
        File.WriteAllText(Path.Combine(_dir, "loot.json"), System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new LootEntry(oldLive, "Porter", "Cloak of the Black Wind", "Diabo Xi Xin", Server: "vaniki"),
            new LootEntry(oldLive.AddSeconds(16), "Shieldwall", "Spell: Cloak of the Akheva", "Diabo Xi Xin", "need", 981, "vaniki"),
            new LootEntry(oldLive.AddSeconds(16), "Shieldwall", "Spell: Cloak of the Akheva", "Diabo Xi Xin", Server: "frostreaver"),
        }));
        var loot = new LootTracker();
        loot.SetStoragePath(Path.Combine(_dir, "loot.json"));
        Assert.Equal(3, loot.Entries.Count);

        Assert.True(loot.Repair(new[] { a, b }, new DateTime(2026, 11, 14)) > 0);
        Assert.Equal(new[] { "Cloak of the Black Wind|frostreaver|0", "Spell: Cloak of the Akheva|frostreaver|981" },
            loot.Entries.Select(e => $"{e.Item}|{e.Server}|{e.Roll}"));
        Assert.Equal(0, loot.Repair(new[] { a, b }, new DateTime(2026, 11, 14)));
    }

    [Fact]
    public void A_stacks_size_is_kept_apart_from_the_items_name()
    {
        // Saved by an older version, with the size in the name.
        string path = Path.Combine(_dir, "loot.json");
        File.WriteAllText(path, """[{"Time":"2026-11-20T21:00:00","Looter":"Mendwell","Item":"3 Bone Chips","Mob":"a skeleton","RollType":"","Roll":0,"Server":"frostreaver"}]""");
        var loot = new LootTracker();
        loot.SetStoragePath(path);
        loot.OnLine("Mendwell", "frostreaver", "--You have looted 4 Phosphorous Powder from a zol ghoul knight's corpse.--", Now);
        loot.OnLine("Porter", "frostreaver", "--Mendwell has looted 4 Phosphorous Powder from a zol ghoul knight's corpse.--", Now.AddSeconds(1));
        loot.OnLine("Mendwell", "frostreaver", "--You have looted a Bat Wing from a bat's corpse.--", Now.AddSeconds(2));

        string[] want = { "Bone Chips x3", "Phosphorous Powder x4", "Bat Wing x1" };
        Assert.Equal(want, loot.Entries.Select(e => $"{e.Item} x{e.Quantity}"));

        var again = new LootTracker();
        again.SetStoragePath(path);
        Assert.Equal(want, again.Entries.Select(e => $"{e.Item} x{e.Quantity}"));

        // The same loot from a PC on an older version is not added twice; a stack of another size is its own loot.
        LootEntry bones = again.Entries[0];
        Assert.Equal(0, again.Merge(new[] { bones with { Item = "3 Bone Chips", Quantity = 1 } }, null));
        Assert.Equal(1, again.Merge(new[] { bones, bones with { Quantity = 2 } }, null));
    }

    [Fact]
    public void Reading_a_log_again_finds_the_stacks_it_already_has()
    {
        string log = Path.Combine(_dir, "eqlog_Mendwell_frostreaver.txt");
        File.WriteAllLines(log, new[]
        {
            "[Fri Nov 20 21:29:51 2026] --You have looted 2 Giant Blood from a veteran's corpse.--",
            "[Fri Nov 20 21:29:52 2026] --You have looted 3 Giant Blood from a veteran's corpse.--",
        });
        var loot = new LootTracker();
        Assert.Equal(2, loot.ScanLog(log));
        Assert.Equal(0, loot.ScanLog(log));
        Assert.Equal(0, loot.Repair(new[] { log }, new DateTime(2026, 11, 14)));
        Assert.Equal(new[] { "Giant Blood x2", "Giant Blood x3" }, loot.Entries.Select(e => $"{e.Item} x{e.Quantity}"));
    }

    [Fact]
    public void Stacks_items_left_on_the_corpse_and_loot_without_corpse_count_as_drops()
    {
        var store = new DropStore();
        DateTime t = Now;
        store.OnLine("Mendwell", "frostreaver", "Diabo Xi Xin was slain by Gearbox!", t);
        store.OnLine("Mendwell", "frostreaver", "--Taijo has looted 2 Spell: Hammer of Souls from Diabo Xi Xin's corpse.--", t.AddSeconds(60));
        store.OnLine("Mendwell", "frostreaver", "--Gearbox has looted a Glowing Orb of Luclinite from Diabo Xi Xin.--", t.AddSeconds(90));
        store.OnLine("Mendwell", "frostreaver", "--a Shissar Fangs was left on Diabo Xi Xin's corpse.--", t.AddSeconds(900));

        DropMobRow diabo = Assert.Single(store.Table("frostreaver", false));
        Assert.Equal(1, diabo.Kills);
        Assert.Equal(new[] { "Glowing Orb of Luclinite 1", "Shissar Fangs 1", "Spell: Hammer of Souls 1" },
            diabo.Items.Select(i => $"{i.Item} {i.Drops}"));
    }
}
