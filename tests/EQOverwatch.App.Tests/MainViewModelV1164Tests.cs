using System.IO;
using EQOverwatch.Core.Models;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>v1.16.4: the spells a character can scribe after leveling, on the Tells overlay.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void A_level_up_lists_the_new_spells_out_on_the_server_on_the_tells_overlay()
    {
        using var h = new Harness((s, dir) =>
        {
            static string Row(int id, string name, int clericLevel)
            {
                string[] c = Enumerable.Repeat("0", 130).ToArray();
                c[0] = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                c[1] = name;
                c[37] = clericLevel.ToString(System.Globalization.CultureInfo.InvariantCulture);
                c[43] = "255";
                return string.Join('^', c);
            }

            string path = Path.Combine(dir, "spells_us.txt");
            File.WriteAllText(path, string.Join("\n",
                Row(1, "Banshee Aura", 52),                  // built-in data: Classic, from a merchant in The Overthere
                Row(2, "Illusion Deathfist Pawn", 52),       // built-in data: House of Thule, not out on Frostreaver
                Row(3, "Test Never Seen", 52),               // nobody has seen it: hidden on a TLP
                Row(4, "Augment Death", 53)) + "\n");        // another level
            s.SpellsFilePath = path;
        });
        string log = Path.Combine(h.Dir, "eqlog_Testcleric_frostreaver.txt");
        File.WriteAllText(log, string.Empty);
        h.Vm.Logs.AddFile(log);
        WatchedLogConfig entry = h.Vm.Logs.Single(l => l.CharacterName == "Testcleric");
        entry.ClassName = "Cleric";

        h.Vm.BoxAlertClock = () => MainViewModelTests.FightStart;
        h.Pipeline.LiveDps.OnLogOwner("Testcleric");
        h.Pipeline.LiveDps.OnNonCombatMessage("You have gained a level! Welcome to level 52!");

        string notice = Assert.Single(h.Pipeline.Notices.Current(MainViewModelTests.FightStart.AddSeconds(1))).Text;
        Assert.Equal("Testcleric 52: Banshee Aura (Grubmar Hartblak / The Overthere)", notice);
        Assert.True(h.Saved().LevelUpSpellsNotice);

        h.Vm.LevelUpSpellsNotice = false;
        h.Pipeline.LiveDps.OnNonCombatMessage("You have gained a level! Welcome to level 53!");
        Assert.Single(h.Pipeline.Notices.Current(MainViewModelTests.FightStart.AddSeconds(2)));
        Assert.False(h.Saved().LevelUpSpellsNotice);
    }
}
