using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Discovery;

namespace EQOverwatch.Core.Backup;

/// <summary>What happened to a moved EverQuest folder at start-up. <paramref name="Error"/> is null when everything moved along.</summary>
public sealed record EqFolderMoveResult(string From, string To, string? Error);

/// <summary>
/// The EverQuest folder is somewhere else now. The app remembers its logs by their full path (settings, how far each log was read, the
/// fight list), so the saved files get the new path; otherwise every character would come up as a new one and every log be read again.
/// Asked for while the app runs, done at the next start before anything is loaded.
/// </summary>
public static class EqFolderMove
{
    public const string BackupFolder = "folder-move-backup";
    private const string PendingFile = "folder-move.pending";
    private const string SettingsFile = "settings.json";

    private sealed record Pending(string From, string To);

    /// <summary>
    /// How many of <paramref name="logs"/> are in <paramref name="from"/>'s Logs folder, and how many of those have a log of the same name
    /// in <paramref name="to"/>'s.
    /// </summary>
    public static (int Found, int Total) Compare(IEnumerable<string> logs, string from, string to)
    {
        string oldLogs = EqDirectoryScanner.GetLogsFolder(from);
        List<string> names = logs.Where(l => SameFolder(Path.GetDirectoryName(l), oldLogs))
            .Select(l => Path.GetFileName(l)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string newLogs = EqDirectoryScanner.GetLogsFolder(to);
        return (names.Count(n => File.Exists(Path.Combine(newLogs, n))), names.Count);
    }

    /// <summary>True when enough of the old folder's logs are in the new one to ask whether it was moved: at least half.</summary>
    public static bool LooksMoved((int Found, int Total) logs) => logs.Found > 0 && logs.Found * 2 >= logs.Total;

    /// <summary>Has the next start move the saved data from one EverQuest folder to the other.</summary>
    public static void Request(string dataDirectory, string from, string to)
    {
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(Path.Combine(dataDirectory, PendingFile), JsonSerializer.Serialize(new Pending(from, to)));
    }

    /// <summary>
    /// Moves the saved data when it was asked for, or when an older version was given the new folder and so lists every character twice.
    /// The files as they were stay in <see cref="BackupFolder"/>, and are put back when anything goes wrong. Null: nothing to do.
    /// </summary>
    public static EqFolderMoveResult? Apply(string dataDirectory)
    {
        string settings = Path.Combine(dataDirectory, SettingsFile);
        string request = Path.Combine(dataDirectory, PendingFile);
        Pending? move = null;
        try
        {
            if (File.Exists(request))
            {
                move = JsonSerializer.Deserialize<Pending>(File.ReadAllText(request));
                File.Delete(request); // tried once
            }

            move ??= File.Exists(settings) ? FindListedTwice(File.ReadAllText(settings)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null; // nothing was changed
        }

        if (move is null || string.IsNullOrWhiteSpace(move.From) || string.IsNullOrWhiteSpace(move.To) || SameFolder(move.From, move.To))
        {
            return null;
        }

        var rewritten = new List<(string File, string New)>();
        var replaced = new List<(string File, string Backup)>();
        string backup = Path.Combine(dataDirectory, BackupFolder);
        try
        {
            Func<string, string> rewrite = Rewriter(move.From, move.To);
            foreach (string file in Directory.EnumerateFiles(dataDirectory).Where(IsData).ToList())
            {
                string temp = file + ".moving";
                rewritten.Add((file, temp));
                if (Path.GetFileName(file).Equals(SettingsFile, StringComparison.OrdinalIgnoreCase))
                {
                    File.WriteAllText(temp, rewrite(MergeSettings(File.ReadAllText(file), move.From, move.To)));
                }
                else if (!RewriteFile(file, temp, rewrite))
                {
                    File.Delete(temp);
                    rewritten.RemoveAt(rewritten.Count - 1);
                }
            }

            if (Directory.Exists(backup))
            {
                Directory.Delete(backup, recursive: true); // the one of the move before
            }

            Directory.CreateDirectory(backup);
            foreach ((string file, string temp) in rewritten)
            {
                string kept = Path.Combine(backup, Path.GetFileName(file));
                File.Copy(file, kept);
                replaced.Add((file, kept));
                File.Move(temp, file, overwrite: true);
            }

            return new EqFolderMoveResult(move.From, move.To, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or InvalidDataException)
        {
            foreach ((string file, string kept) in replaced)
            {
                TryDo(() => File.Copy(kept, file, overwrite: true));
            }

            foreach ((_, string temp) in rewritten)
            {
                TryDo(() => File.Delete(temp));
            }

            return new EqFolderMoveResult(move.From, move.To, ex.Message);
        }
    }

    private static void TryDo(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the copy in the backup folder is still there
        }
    }

    private static bool IsData(string file) =>
        file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        || file.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase)
        || Path.GetFileName(file).Equals(SettingsFile + ".bak", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Versions before 1.29.7 added every character again for the new folder: finds the old one, when it is gone but its drive is not and
    /// at least half of its logs are listed for the current folder too.
    /// </summary>
    private static Pending? FindListedTwice(string settingsJson)
    {
        if (JsonNode.Parse(settingsJson) is not JsonObject settings
            || EqDirectoryScanner.Normalize(settings["EqFolderPath"]?.GetValue<string>()) is not { Length: > 0 } current || !Directory.Exists(current))
        {
            return null;
        }

        List<string> logs = LogPaths(settings).ToList();
        string currentLogs = EqDirectoryScanner.GetLogsFolder(current);
        var listed = logs.Where(l => SameFolder(Path.GetDirectoryName(l), currentLogs)).Select(l => Path.GetFileName(l)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, string> folder in logs.GroupBy(l => Path.GetDirectoryName(l) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(g => g.Count()))
        {
            string old = EqDirectoryScanner.Normalize(folder.Key);
            if (old.Length == 0 || old == folder.Key || SameFolder(folder.Key, currentLogs) || Directory.Exists(folder.Key)
                || !Directory.Exists(Path.GetPathRoot(folder.Key)))
            {
                continue;
            }

            int both = folder.Count(l => listed.Contains(Path.GetFileName(l)));
            if (LooksMoved((both, folder.Count())))
            {
                return new Pending(old, current);
            }
        }

        return null;
    }

    private static IEnumerable<string> LogPaths(JsonObject settings) =>
        (settings["WatchedLogs"] as JsonArray ?? new JsonArray()).Select(l => l?["FilePath"]?.GetValue<string>()).OfType<string>();

    /// <summary>The settings with the new folder, and one entry for a log listed in both folders: the old one, which holds its choices.</summary>
    private static string MergeSettings(string json, string from, string to)
    {
        if (JsonNode.Parse(json) is not JsonObject settings)
        {
            return json;
        }

        settings["EqFolderPath"] = to;
        if (settings["WatchedLogs"] is JsonArray logs)
        {
            string oldLogs = EqDirectoryScanner.GetLogsFolder(from), newLogs = EqDirectoryScanner.GetLogsFolder(to);
            HashSet<string> old = LogPaths(settings).Where(l => SameFolder(Path.GetDirectoryName(l), oldLogs))
                .Select(l => Path.GetFileName(l)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (JsonNode? again in logs.Where(l => l?["FilePath"]?.GetValue<string>() is { } path
                         && SameFolder(Path.GetDirectoryName(path), newLogs) && old.Contains(Path.GetFileName(path))).ToList())
            {
                logs.Remove(again);
            }
        }

        return settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// Changes the old folder to the new one wherever it starts a path in JSON text. Paths kept in capitals or small letters stay so, and
    /// paths already in the new folder get its spelling, so no two entries differ only by their letters' case.
    /// </summary>
    private static Func<string, string> Rewriter(string from, string to)
    {
        var spellings = new Dictionary<string, (bool Old, JavaScriptEncoder Encoder)>(StringComparer.OrdinalIgnoreCase);
        foreach (JavaScriptEncoder encoder in new[] { JavaScriptEncoder.Default, JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
        {
            foreach ((string folder, bool old) in new[] { (Bare(from), true), (Bare(to), false) })
            {
                spellings.TryAdd(encoder.Encode(folder), (old, encoder));
                spellings.TryAdd(encoder.Encode(folder.ToUpperInvariant()), (old, encoder)); // an escaped É is not é to a search that ignores case
                spellings.TryAdd(encoder.Encode(folder.ToLowerInvariant()), (old, encoder));
            }
        }

        string either = string.Join("|", spellings.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape));
        var paths = new Regex($@"(?:(?<=\\n)|(?<![\w\\/]))(?:{either})(?=[\\/""|])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return text => paths.Replace(text, m =>
        {
            (bool old, JavaScriptEncoder encoder) = spellings[m.Value];
            string source = Bare(old ? from : to), target = Bare(to);
            return encoder.Encode(m.Value == encoder.Encode(source) ? target
                : m.Value == encoder.Encode(source.ToUpperInvariant()) ? target.ToUpperInvariant()
                : m.Value == encoder.Encode(source.ToLowerInvariant()) ? target.ToLowerInvariant()
                : target);
        });
    }

    private static string Bare(string folder) => folder.TrimEnd('\\', '/');

    /// <summary>Rewrites a file a piece at a time (the fight list is hundreds of MB unzipped). False when nothing in it changed.</summary>
    private static bool RewriteFile(string file, string temp, Func<string, string> rewrite)
    {
        bool zipped = file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
        bool changed = false;
        using Stream input = zipped ? new GZipStream(File.OpenRead(file), CompressionMode.Decompress) : File.OpenRead(file);
        using var reader = new StreamReader(input, Encoding.UTF8);
        using Stream output = zipped ? new GZipStream(File.Create(temp), CompressionLevel.Fastest) : File.Create(temp);
        using var writer = new StreamWriter(output, new UTF8Encoding(false));
        var buffer = new char[1 << 20];
        string held = string.Empty;
        while (true)
        {
            int read = reader.ReadBlock(buffer, 0, buffer.Length);
            string text = held + new string(buffer, 0, read);
            if (read < buffer.Length)
            {
                string last = rewrite(text);
                changed |= last != text;
                writer.Write(last);
                return changed;
            }

            int cut = text.LastIndexOf('"') + 1; // no path runs across a quote
            string now = text[..cut];
            string done = rewrite(now);
            changed |= done != now;
            writer.Write(done);
            held = text[cut..];
        }
    }

    private static bool SameFolder(string? a, string? b) =>
        a is not null && b is not null && Bare(a).Equals(Bare(b), StringComparison.OrdinalIgnoreCase);
}
