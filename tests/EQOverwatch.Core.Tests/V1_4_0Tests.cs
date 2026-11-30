using System.IO.Compression;
using EQOverwatch.Core.Backup;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class V1_4_0Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqv140-" + Guid.NewGuid().ToString("N"));

    public V1_4_0Tests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Files_in_the_private_folder_are_never_backed_up()
    {
        string data = Path.Combine(_dir, "data");
        Directory.CreateDirectory(Path.Combine(data, BackupService.PrivateFolder));
        File.WriteAllText(Path.Combine(data, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(data, "loot.json"), "[]");
        File.WriteAllText(Path.Combine(data, BackupService.PrivateFolder, "secret.json"), "x");
        string zip = Path.Combine(_dir, "backup.zip");

        BackupService.Export(data, zip, "1.4.0");

        using ZipArchive archive = ZipFile.OpenRead(zip);
        Assert.Contains(archive.Entries, e => e.FullName == "loot.json");
        Assert.DoesNotContain(archive.Entries, e => e.FullName.StartsWith(BackupService.PrivateFolder + "/", StringComparison.Ordinal));
    }
}
