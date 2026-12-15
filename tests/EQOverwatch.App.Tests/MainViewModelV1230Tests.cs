using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.GameNotes;
using Xunit;

namespace EQOverwatch.App.Tests;

public partial class MainViewModelTests
{
    private static string NotesList(params (long Id, string Slug, string Title, long Unix)[] items) =>
        "<html>" + string.Concat(items.Select(i =>
            $@"<div class=""structItem js-threadListItem-{i.Id}""><div class=""structItem-title""><a href=""/index.php?threads/{i.Slug}.{i.Id}/"">{i.Title}</a></div>"
            + $@"<li class=""structItem-startDate""><time data-time=""{i.Unix}"">x</time></li></div>")) + "</html>";

    private static string NotesThread(string html) =>
        $@"<article class=""message""><div class=""bbWrapper"">{html}</div><div class=""js-selectToQuoteEnd""></div></article>";

    [Fact]
    public async Task Game_Updates_lists_searches_filters_and_marks_new_notes()
    {
        using var h = new Harness();
        var pages = new Dictionary<string, string>
        {
            [GameNote.ForumUrl] = NotesList((100, "game-update-faq", "Game Update FAQ", 1600000000),
                (205, "hotfix-notes-march-2-2026", "Hotfix Notes - March 2, 2026", 1772500000),
                (204, "game-update-notes-february-18-2026", "Game Update Notes - February 18, 2026", 1771400000)),
            ["https://forums.everquest.com/index.php?threads/game-update-faq.100/"] = NotesThread("<p>Updates come monthly.</p>"),
            ["https://forums.everquest.com/index.php?threads/hotfix-notes-march-2-2026.205/"] = NotesThread("<h3>Items</h3><ul><li>Fixed a sword.</li></ul>"),
            ["https://forums.everquest.com/index.php?threads/game-update-notes-february-18-2026.204/"] = NotesThread("<h3>Spells</h3><ul><li>Taunt changes.</li><li>Other.</li></ul>"),
            ["https://forums.everquest.com/index.php?threads/hotfix-notes-march-9-2026.206/"] = NotesThread("<ul><li>Fixed a shield.</li></ul>"),
        };
        h.Vm.ConfigureGameNotes(new GameNoteService((url, _) => Task.FromResult(pages[url]), null, TimeSpan.Zero));

        await h.Vm.CheckGameNotesAsync();

        Assert.Equal(new[] { "Hotfix Notes - March 2, 2026", "Game Update Notes - February 18, 2026", "Game Update FAQ" }, h.Vm.GameNoteRows.Select(r => r.Title));
        Assert.All(h.Vm.GameNoteRows, r => Assert.False(r.IsNew)); // the first read marks nothing as new
        Assert.False(h.Vm.HasNewGameNotes);
        Assert.Equal("Hotfix Notes - March 2, 2026", h.Vm.GameNoteHeader);
        Assert.Equal(new[] { ("Items", true), ("• Fixed a sword.", false) }, h.Vm.GameNoteLines.Select(l => (l.Text, l.IsHeading)));

        h.Vm.GameNotesFilter = 1;
        Assert.Equal(new[] { 204L }, h.Vm.GameNoteRows.Select(r => r.Note.Id));
        h.Vm.GameNotesFilter = 0;
        h.Vm.GameNotesSearch = "taunt";
        Assert.Equal(new[] { 204L }, h.Vm.GameNoteRows.Select(r => r.Note.Id));
        Assert.Equal(new[] { false, true, false }, h.Vm.GameNoteLines.Select(l => l.IsMatch));
        h.Vm.GameNotesSearch = string.Empty;

        // A new hotfix while another tab is open: a dot on the tab, and on the note while the tab is open.
        pages[GameNote.ForumUrl] = NotesList((100, "game-update-faq", "Game Update FAQ", 1600000000),
            (206, "hotfix-notes-march-9-2026", "Hotfix Notes - March 9, 2026", 1773100000),
            (205, "hotfix-notes-march-2-2026", "Hotfix Notes - March 2, 2026", 1772500000));
        await h.Vm.CheckGameNotesNowCommand.ExecuteAsync(null);
        Assert.True(h.Vm.HasNewGameNotes);

        h.Vm.SelectedMainTab = MainViewModel.GameUpdatesTab;
        Assert.False(h.Vm.HasNewGameNotes);
        Assert.Equal(new[] { true, false, false, false }, h.Vm.GameNoteRows.Select(r => r.IsNew));

        h.Vm.SelectedMainTab = 0;
        Assert.All(h.Vm.GameNoteRows, r => Assert.False(r.IsNew));
        Assert.StartsWith("Next game update: about ", h.Vm.NextPatchText, StringComparison.Ordinal);
    }
}
