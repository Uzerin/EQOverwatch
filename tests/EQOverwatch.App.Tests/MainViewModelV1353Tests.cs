using System.Globalization;
using EQOverwatch.App.ViewModels;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.35.3: the Leveling tab's time to level follows the zone being played in.</summary>
public partial class MainViewModelTests
{
    private static void Kills(Harness h, string who, string zone, DateTime from, int count, double percent)
    {
        void Line(string text, DateTime at)
        {
            h.Pipeline.Activity.OnLogLine(who, "frostreaver", text, at);
            h.Pipeline.Experience.OnLine(who, "frostreaver", text, at);
        }

        Line($"You have entered {zone}.", from);
        for (int i = 0; i < count; i++)
        {
            Line($"You gain party experience! ({percent.ToString("0.000", CultureInfo.InvariantCulture)}%)", from.AddSeconds(30 * (i + 1)));
        }
    }

    [Fact]
    public void Time_to_level_follows_the_zone_of_the_lowest_character_logged_in()
    {
        using Harness h = BoxedHarness();
        DateTime t = DateTime.UtcNow.AddMinutes(-30);
        h.Vm.SelectedLevelingServer = "frostreaver";
        h.Pipeline.Experience.SetStartingPoint("Borvik", 17, 40, "frostreaver");
        Kills(h, "Kaelith", "Karnor's Castle", t, 5, 0.25);
        Kills(h, "Borvik", "The Overthere", t, 11, 1); // 10 counted gains in 5 minutes: 120% an hour, 51% in
        h.Vm.SelectedMainTab = MainViewModel.ProgressTab;
        h.Vm.SelectedProgressTab = MainViewModel.LevelingProgressTab;
        h.Vm.Refresh(); // the tab alone brings it up to date

        string rate = 120.0.ToString("0.0", CultureInfo.CurrentCulture);
        Assert.Contains("Borvik: next level in ~24m", h.Vm.LevelingEtaText);
        Assert.Contains($"end of band in ~2h 54m in The Overthere at your current rate ({rate}%/hour)", h.Vm.LevelingEtaText);

        Kills(h, "Borvik", "Paludal Caverns", t.AddMinutes(10), 11, 2); // another zone, its own rate
        h.Vm.LevelingAa = true;
        h.Vm.LevelingExp = true;
        Assert.Contains("in Paludal Caverns at your current rate (" + 240.0.ToString("0.0", CultureInfo.CurrentCulture), h.Vm.LevelingEtaText);

        h.Pipeline.Activity.OnLogLine("Borvik", "frostreaver", "It will take you about 30 seconds to prepare your camp.", t.AddMinutes(20));
        h.Vm.LevelingAa = true;
        h.Vm.LevelingExp = true;
        Assert.StartsWith("Kaelith: next level in up to ~", h.Vm.LevelingEtaText); // how far into the level isn't known
        Assert.Contains("in Karnor's Castle", h.Vm.LevelingEtaText);
    }

    [Fact]
    public void Time_to_level_skips_retired_characters_and_is_empty_without_any_rate()
    {
        using Harness h = BoxedHarness();
        DateTime t = DateTime.UtcNow.AddMinutes(-30);
        h.Vm.SelectedLevelingServer = "frostreaver";
        Kills(h, "Borvik", "The Overthere", t, 11, 1);
        Kills(h, "Kaelith", "Karnor's Castle", t, 5, 0.25);
        h.Vm.RetireLogCommand.Execute(h.Vm.Logs.Single(l => l.CharacterName == "Borvik"));
        h.Vm.LevelingAa = true;
        Assert.Equal(string.Empty, h.Vm.LevelingEtaText); // no AA gained
        h.Vm.LevelingExp = true;
        Assert.StartsWith("Kaelith: ", h.Vm.LevelingEtaText);
    }
}
