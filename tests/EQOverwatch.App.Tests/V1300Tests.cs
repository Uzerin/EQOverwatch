using EQOverwatch.Core.GameNotes;
using EQOverwatch.Core.Leveling;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.30.0: Leveling's Hot Zones tab.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public async Task Hot_zones_show_what_was_seen_since_the_last_game_update()
    {
        DateTimeOffset update = DateTimeOffset.UtcNow.AddDays(-10);
        long U(double days) => update.AddDays(days).ToUnixTimeSeconds();
        var pages = new Dictionary<string, string>
        {
            [GameNote.ForumUrl] = NotesList((206, "hotfix-notes-x", "Hotfix Notes - X", U(5)), (204, "game-update-notes-x", "Game Update Notes - X", U(0))),
            ["https://forums.everquest.com/index.php?threads/hotfix-notes-x.206/"] = NotesThread("<p>Fixed.</p>"),
            ["https://forums.everquest.com/index.php?threads/game-update-notes-x.204/"] = NotesThread("<p>Changed.</p>"),
        };
        using var h = new Harness();
        h.Vm.UseSharedLeveling = true;
        h.Vm.SelectedLevelingServer = "vaniki";
        h.Vm.SetSharedHotZones(new HotZoneSighting[]
        {
            new("vaniki", 65, "Torden", U(-3), U(4)),
            new("vaniki", 65, "Barren Coast", U(2), U(3)), // before the hotfix: still current
            new("vaniki", 60, "Barindu", U(-3), U(1)),
            new("teek", 55, "Riwwi", U(2), 0),
        });
        h.Vm.ConfigureGameNotes(new GameNoteService((url, _) => Task.FromResult(pages[url]), null, TimeSpan.Zero));
        await h.Vm.CheckGameNotesAsync(manual: true);

        ViewModels.HotZoneView Level(int level) => h.Vm.HotZoneRows.Single(r => r.Level == level);
        Assert.Equal(18, h.Vm.HotZoneRows.Count);
        Assert.Equal(("Barren Coast", true, "Drunder, Torden"), (Level(65).HotNow, Level(65).IsHot, Level(65).Others));
        Assert.NotEmpty(Level(65).Confirmed);
        Assert.Equal(("Not seen since the update (was Barindu)", false, ""), (Level(60).HotNow, Level(60).IsHot, Level(60).Confirmed));
        Assert.Equal("Not seen yet", Level(55).HotNow);

        h.Vm.UseSharedLeveling = false;
        h.Vm.SelectedLevelingServer = "frostreaver";
        Assert.StartsWith("Opens with ", Level(105).HotNow, StringComparison.Ordinal);
    }
}
