using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EQOverwatch.Core.Models;

namespace EQOverwatch.Core.History;

/// <summary>
/// Full detail of older raid boss fights, one small gzip file each (fight-details in the app's data folder), so the fight list keeps
/// only their summaries in memory and a fight's detail is read when it is opened.
/// </summary>
public sealed class FightDetailStore
{
    public const string FolderName = "fight-details";

    private readonly string _folder;

    public FightDetailStore(string dataDirectory) => _folder = Path.Combine(dataDirectory, FolderName);

    /// <summary>The file of a fight: by month, then the fight's mob, server and start (the same fight read from two logs shares it).</summary>
    public string PathOf(EncounterSnapshot fight)
    {
        string key = string.Join("|", fight.TargetName.Trim().ToLowerInvariant(), fight.Server.ToLowerInvariant(),
            (fight.StartTime.Ticks / TimeSpan.TicksPerSecond).ToString(CultureInfo.InvariantCulture));
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
        return Path.Combine(_folder, fight.StartTime.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            fight.StartTime.ToString("ddHHmmss", CultureInfo.InvariantCulture) + "-" + hash + ".json.gz");
    }

    /// <summary>Writes the full fight (kept when one is already there) and gives its summary, marked as saved. Null when writing fails.</summary>
    public EncounterSnapshot? Offload(EncounterSnapshot full)
    {
        ArgumentNullException.ThrowIfNull(full);
        if (full.IsSummary)
        {
            return null;
        }

        string path = PathOf(full);
        try
        {
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                Write(path, full);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // kept in full in memory; tried again later
        }

        return FightCache.Summarize(full) with { DetailsSaved = true };
    }

    /// <summary>Writes a corrected full fight over its saved detail. Does nothing when no detail is kept for it.</summary>
    public void Rewrite(EncounterSnapshot full)
    {
        ArgumentNullException.ThrowIfNull(full);
        string path = PathOf(full);
        try
        {
            if (File.Exists(path))
            {
                Write(path, full);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the old detail stays
        }
    }

    private static void Write(string path, EncounterSnapshot full)
    {
        string temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var gzip = new GZipStream(file, CompressionLevel.Optimal))
        {
            JsonSerializer.Serialize(gzip, full, FightCache.JsonOptions);
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>The full fight saved for this summary, or null (no file, or it can't be read).</summary>
    public EncounterSnapshot? Load(EncounterSnapshot summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        string path = PathOf(summary);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            EncounterSnapshot? full = JsonSerializer.Deserialize<EncounterSnapshot>(gzip, FightCache.JsonOptions);
            if (full is null)
            {
                return null;
            }

            // Procs read from the logs after the file was written are only in the summary.
            bool newer = !full.ProcsRead && full.Procs.Count == 0;
            return FightCache.WithValueLists(full) with
            {
                Id = summary.Id,
                IsSummary = false,
                DetailsSaved = false,
                Procs = newer ? summary.Procs : full.Procs,
                ProcsRead = newer ? summary.ProcsRead : full.ProcsRead,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }
}
