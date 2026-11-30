using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Models;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    private static string V130Log(string dir, string name, int lines)
    {
        string path = Path.Combine(dir, name);
        var start = new DateTime(2026, 11, 20, 18, 0, 0);
        File.WriteAllLines(path, Enumerable.Range(0, lines).Select(i =>
            "[" + start.AddSeconds(i).ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture) + "] " +
            (i % 2 == 0 ? $"Longrange hits a frost giant for {i} points of damage." : $"You hit a frost giant for {i} points of damage.")));
        return path;
    }

    [Fact]
    public async Task A_duplicate_log_shows_whose_copy_it_is_and_can_be_sent_to_the_recycle_bin()
    {
        using var h = new Harness();
        string original = V130Log(h.Dir, "eqlog_Abundance_oakwynd.txt", 4000);
        string copy = Path.Combine(h.Dir, "eqlog_Brakaeth_oakwynd.txt");
        File.WriteAllLines(copy, File.ReadLines(original).Take(3000));
        h.Vm.Logs.AddFile(original);
        WatchedLogConfig dup = h.Vm.Logs.AddFile(copy);

        await h.Vm.CheckDuplicateLogsAsync();
        Assert.Equal("Duplicate of Abundance", dup.DuplicateText);
        Assert.False(h.Vm.Logs.First(l => l.CharacterName == "Abundance").IsDuplicate);
        Assert.Equal("Skipped 3,000 duplicate lines found in more than one log.", h.Vm.DuplicateLinesText);

        dup.IsActiveNow = true;
        h.Vm.DeleteLogFileCommand.Execute(dup);
        Assert.Contains("camp first", h.Vm.StatusMessage);
        Assert.Empty(h.Dialogs.Recycled);

        dup.IsActiveNow = false;
        h.Dialogs.ConfirmAnswer = true;
        h.Vm.DeleteLogFileCommand.Execute(dup);
        Assert.Equal(new[] { copy }, h.Dialogs.Recycled);
        Assert.False(File.Exists(copy));
        Assert.DoesNotContain(dup, h.Vm.Logs);
        Assert.Equal(string.Empty, h.Vm.DuplicateLinesText);
    }

    [Fact]
    public void Same_as_is_filled_in_once_from_the_renamed_logs_list_and_saved()
    {
        using var h = new Harness();
        V130Log(h.Dir, "eqlog_Reampets_vaniki.txt", 10);
        V130Log(h.Dir, "eqlog_Garia_vaniki.txt", 10);
        File.WriteAllLines(Path.Combine(h.Dir, MainViewModel.RenamesFileName), new[]
        {
            "archive file,new file,original character,new character",
            "x_eqlog_Reampets_vaniki.txt,eqlog_Reampets_vaniki.txt,Reampets,Reampets",
            "y_eqlog_Reampets_vaniki.txt,eqlog_Garia_vaniki.txt,Reampets,Garia",
        });
        WatchedLogConfig reampets = h.Vm.Logs.AddFile(Path.Combine(h.Dir, "eqlog_Reampets_vaniki.txt"));
        WatchedLogConfig garia = h.Vm.Logs.AddFile(Path.Combine(h.Dir, "eqlog_Garia_vaniki.txt"));

        Assert.Equal(1, h.Vm.FillSameAsFromRenames());
        Assert.Equal("Reampets", garia.SameAs);
        Assert.Equal(string.Empty, reampets.SameAs);
        Assert.Equal(new[] { WatchedLogConfig.NoSameAs, "Reampets" }, garia.SameAsChoices);

        garia.SameAsChoice = WatchedLogConfig.NoSameAs; // taken away by hand: stays away
        Assert.Equal(0, h.Vm.FillSameAsFromRenames());
        Assert.Equal(string.Empty, garia.SameAs);

        garia.SameAs = "Reampets";
        Assert.Equal("Reampets", h.Saved().WatchedLogs.Single(l => l.FilePath == garia.FilePath).SameAs);
    }

    [Fact]
    public async Task The_played_tab_lists_days_newest_first_with_linked_logs()
    {
        using var h = new Harness();
        string main = Path.Combine(h.Dir, "eqlog_Oodles_frostreaver.txt");
        string linked = Path.Combine(h.Dir, "eqlog_Tadaen_frostreaver.txt");
        static string L(DateTime t, string m) => "[" + t.ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture) + "] " + m;
        var day1 = new DateTime(2026, 11, 18, 18, 0, 0);
        var day2 = new DateTime(2026, 11, 20, 20, 0, 0);
        File.WriteAllLines(main, Enumerable.Range(0, 40).Select(i => L(day2.AddMinutes(i * 3), "You sit down.")));
        File.WriteAllLines(linked, Enumerable.Range(0, 20).Select(i => L(day1.AddMinutes(i * 3), "You sit down.")));
        h.Vm.Logs.AddFile(main);
        h.Vm.Logs.AddFile(linked).SameAs = "Oodles";

        var vm = new CharacterDataViewModel(h.CharacterStore, () => h.Dir, "Oodles", "frostreaver", () => string.Empty, CharacterDataViewModel.PlayedTab,
            progress: new CharacterProgressSource(_ => Array.Empty<SkillRowView>(), Array.Empty<TradeskillRowView>, _ => Array.Empty<FactionRowView>(),
                Played: () => h.Vm.PlayedReaderFor("Oodles", "frostreaver")));
        await vm.PlayedTask;

        Assert.Equal(new[] { "Fri Nov 20, 2026", "Wed Nov 18, 2026" }, vm.PlayedRows.Select(r => r.Date));
        Assert.Equal("1h 57m", vm.PlayedRows[0].Played);
        Assert.Equal("6:00 PM – 6:57 PM", vm.PlayedRows[1].Sessions);
        Assert.Equal(240 * 20 / 24.0, vm.PlayedRows[0].Bars.Single().Left, 3);
        Assert.Equal("2 days played · 2h 54m in all", vm.PlayedStatus);
    }

    [Theory]
    [InlineData(60, 0.5, "about 1 min left")]
    [InlineData(60, 0.2, "about 4 min left")]
    [InlineData(10, 0.9, "under a minute left")]
    [InlineData(2, 0.5, "")]
    public void The_reading_bar_says_about_how_long_is_left(int seconds, double fraction, string expected) =>
        Assert.Equal(expected, MainViewModel.TimeLeft(TimeSpan.FromSeconds(seconds), fraction));
}

public partial class MainViewModelTests
{
    [Fact]
    public void Settings_shows_how_big_the_logs_are_and_the_biggest_ones()
    {
        using var h = new Harness();
        for (int i = 1; i <= 6; i++)
        {
            string path = Path.Combine(h.Dir, $"eqlog_Size{(char)('a' + i)}_oakwynd.txt");
            File.WriteAllBytes(path, new byte[i * 1024 * 1024]);
            h.Vm.Logs.AddFile(path);
        }

        h.Vm.SelectedMainTab = MainViewModel.SettingsMainTab;

        Assert.Equal("Your logs: 21 MB in 6 files", h.Vm.LogsSizeText.Replace(',', '.'));
        Assert.Equal(new[] { "eqlog_Sizeg_oakwynd.txt", "eqlog_Sizef_oakwynd.txt", "eqlog_Sizee_oakwynd.txt", "eqlog_Sized_oakwynd.txt", "eqlog_Sizec_oakwynd.txt" },
            h.Vm.BiggestLogs.Select(r => r.Name));
        Assert.Equal("6 MB", h.Vm.BiggestLogs[0].Size);
        Assert.Equal(Path.GetFullPath(h.Dir).TrimEnd(Path.DirectorySeparatorChar), h.Vm.LogsFolder.TrimEnd(Path.DirectorySeparatorChar));
        Assert.Equal("8.32 GB", MainViewModel.Size(8933531975, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Double_clicking_a_character_opens_its_profile()
    {
        using var h = new Harness();
        WatchedLogConfig log = h.Vm.Logs.AddFile(h.CreateLog("Clicky", "[Wed Nov 25 21:06:00 2026] You sit down."));
        Assert.True(h.Vm.OpenProfileCommand.CanExecute(log));
        h.Vm.OpenProfileCommand.Execute(log);
        Assert.NotEmpty(h.CharacterPresenter.Shown);
    }
}

public partial class MainViewModelTests
{
    [Fact]
    public void A_same_as_drop_down_being_refilled_does_not_clear_the_link()
    {
        var log = new WatchedLogConfig(Path.Combine(Path.GetTempPath(), "eqlog_Garia_vaniki.txt")) { SameAs = "Reampets" };
        var changed = new List<string?>();
        log.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        log.SameAsChoice = null!; // what a ComboBox sends while its list is swapped
        log.SameAsChoices = new[] { WatchedLogConfig.NoSameAs, "Reampets" };

        Assert.Equal("Reampets", log.SameAs);
        Assert.Contains(nameof(WatchedLogConfig.SameAsChoice), changed);
    }
}

public partial class MainViewModelTests
{
    [Fact]
    public void Restored_same_as_links_are_among_their_choices()
    {
        using var h = new Harness((s, dir) =>
        {
            s.WatchedLogs.Add(new EQOverwatch.Core.Settings.WatchedLogSettings { FilePath = Path.Combine(dir, "eqlog_Bamon_oakwynd.txt"), SameAs = "Plethora" });
            s.WatchedLogs.Add(new EQOverwatch.Core.Settings.WatchedLogSettings { FilePath = Path.Combine(dir, "eqlog_Plethora_oakwynd.txt") });
        });
        WatchedLogConfig bamon = h.Vm.Logs.Single(l => l.CharacterName == "Bamon");
        Assert.Equal("Plethora", bamon.SameAsChoice);
        Assert.Contains("Plethora", bamon.SameAsChoices);
        Assert.Equal(1, bamon.SameAsChoices.Count(c => c == "Plethora"));
    }
}

public partial class MainViewModelTests
{
    [Fact]
    public void A_log_being_read_can_still_be_deleted()
    {
        using var h = new Harness();
        string path = V130Log(h.Dir, "eqlog_Openlog_oakwynd.txt", 10);
        using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            File.Delete(path); // what the Recycle Bin needs from every reader
        }

        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task A_duplicate_that_cant_be_deleted_goes_back_on_the_list()
    {
        using var h = new Harness();
        string original = V130Log(h.Dir, "eqlog_Abundance_oakwynd.txt", 4000);
        string copy = Path.Combine(h.Dir, "eqlog_Brakaeth_oakwynd.txt");
        File.WriteAllLines(copy, File.ReadLines(original).Take(3000));
        h.Vm.Logs.AddFile(original);
        WatchedLogConfig dup = h.Vm.Logs.AddFile(copy);
        await h.Vm.CheckDuplicateLogsAsync();

        h.Dialogs.ConfirmAnswer = true;
        h.Dialogs.RecycleFails = true;
        h.Vm.DeleteLogFileCommand.Execute(dup);

        Assert.Contains(dup, h.Vm.Logs);
        Assert.True(File.Exists(copy));
        Assert.StartsWith("Couldn't delete", h.Vm.StatusMessage);
    }
}
