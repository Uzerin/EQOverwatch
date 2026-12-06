using System.Globalization;
using System.Text;

namespace EQOverwatch.Core.Sync;

/// <summary>New lines of one log, sent from another PC so the main PC can read them as if the log were its own.</summary>
public sealed record SyncLogLines(string File, List<string> Lines);

/// <summary>
/// An additional PC's live log reader: what has been written to each log since the main PC last took it. A log seen for the first
/// time starts at its end. Lines the main PC missed while it could not be reached are sent later, but only the last 30 minutes.
/// </summary>
public sealed class LiveLogFeed
{
    public static readonly TimeSpan CatchUp = TimeSpan.FromMinutes(30);
    public const int MaxBytesPerLog = 4 * 1024 * 1024;

    private readonly Dictionary<string, long> _positions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _staged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The new lines of each log, by file name. Call <see cref="Commit"/> once the main PC has them.</summary>
    public List<SyncLogLines> Collect(IEnumerable<string> paths, DateTime nowLocal)
    {
        _staged.Clear();
        var chunks = new List<SyncLogLines>();
        foreach (string path in paths)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long length = stream.Length;
                if (!_positions.TryGetValue(path, out long position) || length < position)
                {
                    _positions[path] = length; // a new log, or one that was trimmed: from here on
                    continue;
                }

                if (length == position)
                {
                    continue;
                }

                bool skipFirst = false;
                if (length - position > MaxBytesPerLog)
                {
                    position = length - MaxBytesPerLog; // far behind: only the newest part, from the next whole line
                    skipFirst = true;
                }

                var buffer = new byte[length - position];
                stream.Position = position;
                stream.ReadExactly(buffer);
                int end = Array.LastIndexOf(buffer, (byte)'\n');
                if (end < 0)
                {
                    continue; // the line is still being written
                }

                _staged[path] = position + end + 1;
                var lines = new List<string>();
                DateTime oldest = nowLocal - CatchUp;
                foreach (string raw in Encoding.Latin1.GetString(buffer, 0, end).Split('\n'))
                {
                    if (skipFirst)
                    {
                        skipFirst = false;
                        continue;
                    }

                    string line = raw.TrimEnd('\r');
                    if (line.Length > 0 && !(LineTime(line) is { } time && time < oldest))
                    {
                        lines.Add(line);
                    }
                }

                if (lines.Count > 0)
                {
                    chunks.Add(new SyncLogLines(Path.GetFileName(path), lines));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the log is busy or gone: tried again next time
            }
        }

        return chunks;
    }

    /// <summary>The main PC took the last lines collected.</summary>
    public void Commit()
    {
        foreach ((string path, long position) in _staged)
        {
            _positions[path] = position;
        }

        _staged.Clear();
    }

    /// <summary>The time at the start of a log line, or null.</summary>
    public static DateTime? LineTime(string line) =>
        line.Length > 26 && line[0] == '[' && line[25] == ']'
        && DateTime.TryParseExact(line.AsSpan(1, 24), "ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime time)
            ? time
            : null;
}

/// <summary>The main PC's copy of another PC's log, which the app tails like any other log.</summary>
public static class RemoteLogMirror
{
    public const long MaxBytes = 100L * 1024 * 1024;
    private static readonly object Gate = new();

    /// <summary>Adds the lines to the copy. A copy over 100 MB is kept as <c>.old.txt</c> and started again.</summary>
    public static void Append(string path, IReadOnlyList<string> lines)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var info = new FileInfo(path);
            if (info.Exists && info.Length > MaxBytes)
            {
                File.Copy(path, Path.ChangeExtension(path, ".old.txt"), overwrite: true);
                using (new FileStream(path, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                }
            }

            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            var text = new StringBuilder();
            foreach (string line in lines)
            {
                text.Append(line).Append("\r\n");
            }

            stream.Write(Encoding.Latin1.GetBytes(text.ToString()));
        }
    }
}
