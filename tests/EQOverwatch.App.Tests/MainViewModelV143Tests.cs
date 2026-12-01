using System.IO;
using EQOverwatch.App.ViewModels;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void The_guild_tab_lets_you_pick_which_guild_to_look_at()
    {
        using var h = new Harness((settings, dir) => settings.EqFolderPath = dir);
        File.WriteAllLines(Path.Combine(h.Dir, "Frost Knights_frostreaver-20261120-200000.txt"), new[] { "Brakaeth\t60\tCleric\tOfficer\t\t11/20/26\t" });
        File.WriteAllLines(Path.Combine(h.Dir, "Ember Pact_oakwynd-20261121-200000.txt"),
            new[] { "Kolur\t60\tWarrior\tMember\t\t11/21/26\t", "Drimal\t58\tBard\tMember\tA\t11/19/26\t" });

        h.Vm.SelectedToolsServer = MainViewModel.AllServers;
        h.Vm.SelectedRaidTab = MainViewModel.GuildRaidTab;

        Assert.Equal(new[] { "Ember Pact · Oakwynd", "Frost Knights · Frostreaver" }, h.Vm.GuildChoices); // newest roster first
        h.Vm.SelectedGuildChoice = "Frost Knights · Frostreaver";
        Assert.Equal("Frost Knights · Frostreaver", h.Vm.GuildTitle);
        Assert.Equal("Brakaeth", Assert.Single(h.Vm.GuildRows).Name);
        Assert.Equal("Frost Knights · Frostreaver", h.Saved().GuildPick);
    }

    [Fact]
    public void The_attendance_timeframe_is_remembered()
    {
        using var h = new Harness();
        h.Vm.AttendanceRangeIndex = 2;
        Assert.Equal(2, h.Saved().AttendanceRange);
    }

    [Fact]
    public void Characters_made_while_the_app_runs_are_found_within_the_hour()
    {
        string logs = string.Empty;
        using var h = new Harness((settings, dir) =>
        {
            logs = Path.Combine(dir, "Logs");
            Directory.CreateDirectory(logs);
            File.WriteAllText(Path.Combine(logs, "eqlog_Stackprime_frostreaver.txt"), string.Empty);
            settings.EqFolderPath = dir;
        });
        Assert.Single(h.Vm.Logs);
        DateTime start = DateTime.UtcNow.AddDays(1);
        h.Vm.CheckForNewCharacters(start);

        File.WriteAllText(Path.Combine(logs, "eqlog_Newalt_frostreaver.txt"), string.Empty);
        h.Vm.CheckForNewCharacters(start.AddMinutes(30));
        Assert.Single(h.Vm.Logs);

        h.Vm.CheckForNewCharacters(start + MainViewModel.NewCharactersEvery);
        Assert.Contains(h.Vm.Logs, l => l.CharacterName == "Newalt");
    }

    [Fact]
    public async Task Experience_by_mob_lists_the_characters_of_the_server_picked_at_the_top()
    {
        using var h = new Harness();
        foreach ((string name, string server) in new[] { ("Kaelith", "frostreaver"), ("Borvik", "oakwynd") })
        {
            string path = Path.Combine(h.Dir, $"eqlog_{name}_{server}.txt");
            File.WriteAllLines(path, new[]
            {
                "[Wed May 27 12:00:00 2026] [24 Warrior] " + name + " (Human) ZONE: qeytoqrg",
                "[Wed May 27 12:01:00 2026] You gain experience! (8.000%)",
                "[Wed May 27 12:01:00 2026] You have slain a werebat!",
            });
            h.Vm.Logs.AddFile(path);
        }

        await h.Vm.ScanMobExperienceCommand.ExecuteAsync(null);
        h.Vm.SelectedToolsServer = MainViewModel.AllServers;
        Assert.Equal(2, h.Vm.MobExperienceCharacters.Count);

        h.Vm.SelectedToolsServer = "oakwynd";
        Assert.Equal("Borvik (Oakwynd)", Assert.Single(h.Vm.MobExperienceCharacters).Label);
        Assert.Equal("Borvik", h.Vm.SelectedMobExperienceCharacter?.Character);
    }
}
