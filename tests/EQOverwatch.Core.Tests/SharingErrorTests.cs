using EQOverwatch.Core.Sharing;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class SharingErrorTests
{
    [Fact]
    public void Messages_lose_paths_ids_and_character_names_and_keep_the_reply_code()
    {
        string clean = SharingErrorStore.Clean(
            @"Response status code does not indicate success: 500 (Internal Server Error). Quillwick at C:\Users\someone\AppData\Local\x.json id abcdefghijklmnopqrstuvwxyz012345",
            new[] { "Quillwick" });
        Assert.Equal("Response status code does not indicate success: 500 (Internal Server Error). <name> at <path> id <id>", clean);
        Assert.Equal(500, SharingErrorStore.StatusOf("Response status code does not indicate success: 500 (Internal Server Error)."));
        Assert.Equal(0, SharingErrorStore.StatusOf("No such host is known."));
    }

    [Fact]
    public void The_same_error_counts_up_keeps_its_version_and_survives_a_restart_until_sent()
    {
        string folder = Path.Combine(Path.GetTempPath(), "eqo-sharingerrors-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new SharingErrorStore();
            store.SetStoragePath(folder);
            DateTime t = new(2026, 12, 17, 6, 0, 0, DateTimeKind.Utc);
            store.Add("Drops", "The server took too long.", Array.Empty<string>(), "1.25.4", "EQ Overwatch", t);
            store.Add("Drops", "The server took too long.", Array.Empty<string>(), "1.25.4", "EQ Overwatch", t.AddMinutes(15));
            store.Add("Drops", "The server took too long.", Array.Empty<string>(), "1.25.5", "EQ Overwatch", t.AddMinutes(30)); // after an update
            Assert.Equal(new[] { "1.25.4×2", "1.25.5×1" }, store.Pending().Select(e => e.Version + "×" + e.Count));

            var again = new SharingErrorStore();
            again.SetStoragePath(folder);
            Assert.Equal(store.Id, again.Id);
            Assert.Equal(2, again.Pending().Count);
            Assert.Equal(new DateTimeOffset(t).ToUnixTimeSeconds(), again.Pending()[0].Time);

            IReadOnlyList<SharingError> sending = again.Pending();
            again.Add("Drops", "The server took too long.", Array.Empty<string>(), "1.25.5", "EQ Overwatch", t.AddMinutes(45)); // while sending
            again.Sent(sending);
            Assert.Equal("1.25.5×1", Assert.Single(again.Pending()) is var left ? left.Version + "×" + left.Count : "");
            Assert.Equal(4, File.ReadAllLines(Path.Combine(folder, "sharing.log")).Length);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
