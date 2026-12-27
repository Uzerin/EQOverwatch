using EQOverwatch.Core.GameNotes;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V1333Tests
{
    private static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

    private static string Item(long id, string address, string title, DateTime posted)
    {
        long unix = new DateTimeOffset(posted).ToUnixTimeSeconds();
        return $@"<div class=""structItem js-threadListItem-{id}""><div class=""structItem-title""><a href=""/index.php?threads/{address}.{id}/"" class="""">{title}</a></div>"
            + $@"<li class=""structItem-startDate""><time data-time=""{unix}""></time></li><time class=""structItem-latestDate"" data-time=""{unix}""></time></div>";
    }

    private static GameNoteService Service(string page, string? path, List<string> asked) => new((url, _) =>
    {
        asked.Add(url);
        return Task.FromResult(url == GameNote.NewsUrl ? page
            : @"<article class=""message""><div class=""bbWrapper"">Text</div><div class=""js-selectToQuoteEnd""></div></article>");
    }, path, TimeSpan.Zero, GameNote.NewsUrl, TimeSpan.FromDays(365), () => Now);

    [Fact]
    public async Task News_reads_posts_with_a_curly_apostrophe_and_gets_the_skipped_ones_once()
    {
        string dir = Directory.CreateTempSubdirectory("eqo-news").FullName;
        try
        {
            string path = Path.Combine(dir, "gamenews.json");
            string page = Item(1, "plain-post", "Plain post", Now.AddDays(-9))
                + Item(2, "let%E2%80%99s-welcome-2027", "Let’s welcome 2027!", Now.AddDays(-1))
                + Item(3, "newest", "Newest", Now.AddHours(-1));

            // A file from before the fix: marked complete, without the skipped post.
            File.WriteAllText(path, """{"Complete":true,"Notes":[{"Id":1,"Slug":"plain-post","Title":"Plain post","PostedUtc":"2026-12-17T12:00:00Z","Body":"Kept"},{"Id":3,"Slug":"newest","Title":"Newest","PostedUtc":"2026-12-26T11:00:00Z","Body":"Kept"}]}""");
            var asked = new List<string>();
            GameNoteService service = Service(page, path, asked);
            Assert.False(service.IsComplete); // reads the whole list again
            Assert.Equal(1, await service.CheckAsync(null, CancellationToken.None));
            Assert.Equal(new[] { "Newest", "Let’s welcome 2027!", "Plain post" }, service.Notes.Select(n => n.Title));
            Assert.Contains("https://forums.everquest.com/index.php?threads/let%E2%80%99s-welcome-2027.2/", asked);
            Assert.Equal("Kept", service.Notes[0].Body);

            Assert.True(Service(page, path, asked).IsComplete); // only once
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Patch_notes_are_not_read_again()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{"Complete":true,"Notes":[]}""");
            Assert.True(new GameNoteService((_, _) => Task.FromResult(string.Empty), path, TimeSpan.Zero).IsComplete);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
