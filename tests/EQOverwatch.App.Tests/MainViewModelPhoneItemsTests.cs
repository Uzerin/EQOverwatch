using System.IO;
using EQOverwatch.Core.Characters;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>Settings › Sharing › Phone item search.</summary>
public partial class MainViewModelTests
{
    private sealed class FakePhoneItems : IPhoneItemsService
    {
        public List<(string Id, string PhoneKey, byte[] Gzip)> Uploads { get; } = new();

        public int Deletes { get; private set; }

        public Task<bool> UploadAsync(string id, string key, string phoneKey, byte[] gzip, CancellationToken cancellation = default)
        {
            Uploads.Add((id, phoneKey, gzip));
            return Task.FromResult(true);
        }

        public Task DeleteAsync(string id, string key, CancellationToken cancellation = default)
        {
            Deletes++;
            return Task.CompletedTask;
        }
    }

    private static void ImportInventory(Harness h, string character, params string[] rows)
    {
        string path = Path.Combine(h.Dir, character + "_frostreaver-Inventory.txt");
        File.WriteAllLines(path, new[] { "Location\tName\tID\tCount\tSlots" }.Concat(rows));
        Assert.True(h.CharacterStore.Import(path, string.Empty));
    }

    [Fact]
    public async Task Phone_item_search_asks_first_uploads_changed_items_and_deletes_them_when_switched_off()
    {
        using var h = new Harness();
        var service = new FakePhoneItems();
        h.Vm.ConfigurePhoneItems(service);
        ImportInventory(h, "Gearbox", "General1\tRusty Dagger\t1\t1\t0", "General2\tCloak of Flames\t2\t1\t0");
        Assert.Equal("https://eqo-drops.eqoverwatch.workers.dev/items", h.Vm.PhoneLink);

        h.Vm.PhoneItemSearch = true; // answered No
        Assert.False(h.Vm.PhoneItemSearch);
        Assert.Equal("Search your items from your phone?", h.Dialogs.Questions.Single());

        h.Dialogs.ConfirmAnswer = true;
        h.Vm.PhoneItemSearch = true;
        Assert.Matches("^https://eqo-drops\\.eqoverwatch\\.workers\\.dev/items#k=[A-Za-z0-9_-]{32}$", h.Vm.PhoneLink);

        DateTime now = new(2026, 11, 28, 20, 0, 0, DateTimeKind.Utc);
        h.Vm.RefreshPhoneItems(now);
        await h.Vm.PhoneItemsTask;
        (string id, string phoneKey, byte[] gzip) = Assert.Single(service.Uploads);
        Assert.EndsWith("k=" + phoneKey, h.Vm.PhoneLink, StringComparison.Ordinal);
        Assert.NotEmpty(id);
        using (var reader = new StreamReader(new System.IO.Compression.GZipStream(new MemoryStream(gzip), System.IO.Compression.CompressionMode.Decompress)))
        {
            string json = reader.ReadToEnd();
            Assert.Contains("\"format\":\"EQOverwatchItems\"", json, StringComparison.Ordinal);
            Assert.Contains("[\"frostreaver\",\"Gearbox\",\"General 2", json, StringComparison.Ordinal);
            Assert.Contains("\"Cloak of Flames\",1]", json, StringComparison.Ordinal);
        }

        Assert.StartsWith("Uploaded 2 items from 1 characters", h.Vm.PhoneItemsStatus, StringComparison.Ordinal);

        // Nothing changed: not uploaded again, even after the check interval.
        h.Vm.RefreshPhoneItems(now.AddMinutes(11));
        await h.Vm.PhoneItemsTask;
        Assert.Single(service.Uploads);

        // A new inventory file: uploaded at the next check, not before.
        ImportInventory(h, "Gearbox", "General1\tRusty Dagger\t1\t1\t0");
        h.Vm.RefreshPhoneItems(now.AddMinutes(12));
        Assert.Single(service.Uploads);
        h.Vm.RefreshPhoneItems(now.AddMinutes(22));
        await h.Vm.PhoneItemsTask;
        Assert.Equal(2, service.Uploads.Count);

        // A new link: a new key, uploaded again under it.
        h.Vm.NewPhoneLinkCommand.Execute(null);
        Assert.DoesNotContain(phoneKey, h.Vm.PhoneLink, StringComparison.Ordinal);
        h.Vm.RefreshPhoneItems(now.AddMinutes(23));
        await h.Vm.PhoneItemsTask;
        Assert.Equal(3, service.Uploads.Count);
        Assert.NotEqual(phoneKey, service.Uploads[^1].PhoneKey);

        // Saved and restored.
        Core.Settings.AppSettings saved = h.Vm.BuildSettings();
        Assert.True(saved.PhoneItemSearch);
        Assert.Equal(service.Uploads[^1].PhoneKey, saved.PhoneKey);

        h.Vm.CopyPhoneLinkCommand.Execute(null);
        Assert.Equal(h.Vm.PhoneLink, h.Clipboard.Texts.Single());

        h.Vm.PhoneItemSearch = false;
        await h.Vm.PhoneItemsTask;
        Assert.Equal(1, service.Deletes);
        Assert.Equal("Off. Your items were deleted from the service.", h.Vm.PhoneItemsStatus);
        Assert.Equal("https://eqo-drops.eqoverwatch.workers.dev/items", h.Vm.PhoneLink);
        h.Vm.RefreshPhoneItems(now.AddHours(1));
        Assert.Equal(3, service.Uploads.Count);
    }
}
