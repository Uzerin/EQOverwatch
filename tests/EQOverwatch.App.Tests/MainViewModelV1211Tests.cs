using System.Globalization;
using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Firsts;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public async Task A_raid_boss_kill_skipped_right_after_a_bigger_boss_is_shared_once_from_the_kept_fights()
    {
        using var h = new Harness((s, _) => s.ShareServerFirsts = true);
        string eq = Path.Combine(h.Dir, "EQ");
        Directory.CreateDirectory(Path.Combine(eq, "Resources"));
        Directory.CreateDirectory(Path.Combine(eq, "Logs"));
        File.WriteAllText(Path.Combine(eq, "Resources", "ZoneNames.txt"), "158^Vex Thal^0^0^4^4\n");
        string[] raid = { "Aldric", "Brenna", "Corwin", "Dalia", "Eamon", "Fiora", "Garrik", "Helsa", "Ivor", "Jessa", "Kellan", "Lirien", "Morwen", "Nolan" };
        var lines = new List<string> { "[Fri Jun 19 21:59:00 2026] You have entered Vex Thal." };
        void Fight(string mob, DateTime start, int perHit)
        {
            for (int i = 0; i <= 30; i++)
            {
                string t = start.AddSeconds(i * 2).ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture);
                lines.Add($"[{t}] You slash {mob} for {perHit} points of damage.");
                foreach (string name in raid)
                {
                    lines.Add($"[{t}] {name} slashes {mob} for {perHit} points of damage.");
                }
            }

            lines.Add($"[{start.AddSeconds(61).ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}] You have slain {mob}!");
        }

        Fight("Lord Big", new DateTime(2026, 6, 19, 22, 0, 0), 1000);
        Fight("Lord Bob", new DateTime(2026, 6, 19, 23, 0, 0), 1200); // about the size of the boss before it: the old check skipped it
        string log = Path.Combine(eq, "Logs", "eqlog_Kaelith_frostreaver.txt");
        File.WriteAllLines(log, lines);
        var service = new CollectFirsts();
        h.Vm.ConfigureServerFirsts(service);
        h.Vm.SetRaidBoss("Lord Big", true);
        h.Vm.SetRaidBoss("Lord Bob", true);
        await h.Vm.ApplyEqFolderAsync(eq);
        h.Vm.Logs.AddFile(log);
        await h.Vm.StartSessionAsync();
        h.Vm.RecheckLogsCommand.Execute(null);
        await h.Vm.ReloadAllTask;

        for (int i = 0; i < 300 && service.Sent.Count == 0; i++)
        {
            h.Vm.Refresh();
            await h.Vm.FirstsTask;
            await Task.Delay(10);
        }

        Assert.Contains(service.Sent, f => f.Mob == "Lord Bob" && f.Killed && f.Players.Count >= ServerFirstRules.MinPlayers);
        Assert.DoesNotContain(service.Sent, f => f.Mob == "Lord Big"); // passed the old check: shared when it was killed
        int sent = service.Sent.Count;
        h.Vm.Refresh();
        await h.Vm.FirstsTask;
        Assert.Equal(sent, service.Sent.Count); // once only
    }

    private sealed class CollectFirsts : IServerFirstService
    {
        public List<FirstFight> Sent { get; } = new();

        public Task<bool> UploadAsync(string server, string id, string key, IReadOnlyList<FirstFight> fights, CancellationToken cancellation = default)
        {
            Sent.AddRange(fights);
            return Task.FromResult(true);
        }

        public Task<ServerFirsts> DownloadAsync(string server, string id, CancellationToken cancellation = default) => Task.FromResult(ServerFirsts.Empty);

        public Task DeleteAsync(string server, string id, string key, CancellationToken cancellation = default) => Task.CompletedTask;
    }
}
