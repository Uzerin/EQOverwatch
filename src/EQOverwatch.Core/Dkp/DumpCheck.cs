using System.Globalization;
using System.Text;
using EQOverwatch.Core.Services;

namespace EQOverwatch.Core.Dkp;

/// <summary>
/// Tells whether a guild or raid dump is as the game wrote it: a log names the file, and the log's time, the time in the file's name and the
/// time it was last changed are within <see cref="Slack"/> of each other. Stops edited files, not someone who fakes the log too.
/// </summary>
public static class DumpCheck
{
    public static readonly TimeSpan Slack = TimeSpan.FromSeconds(2);
    private const int TailBytes = 24 * 1024 * 1024;

    /// <summary>What is wrong with the dump, or null when it can be used.</summary>
    public static string? Problem(string path, DateTime named, DateTime? logged)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            return "The file is gone.";
        }

        if (file.Length == 0)
        {
            return "The dump is empty. For a raid dump, be in a raid.";
        }

        if (logged is not { } log)
        {
            return "No log says the game wrote this file.";
        }

        // The log and the file's name only have whole seconds.
        if ((log - named).Duration() > Slack || (file.LastWriteTime - log).Duration() > Slack + TimeSpan.FromSeconds(1))
        {
            return "The file was changed after the game wrote it. Make a new dump.";
        }

        return null;
    }

    /// <summary>When a log says the file was written (the end of each log is read), or null.</summary>
    public static DateTime? LoggedAt(IEnumerable<string> logPaths, string fileName)
    {
        byte[] wanted = Encoding.Latin1.GetBytes("] " + OutputFileWatch.Prefix + fileName);
        foreach (string path in logPaths)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.Seek(-Math.Min(stream.Length, TailBytes), SeekOrigin.End);
                byte[] data = new byte[Math.Min(stream.Length, TailBytes)];
                int read = stream.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
                int at = data.AsSpan(0, read).LastIndexOf(wanted);
                int end = at + wanted.Length;
                if (at < 25 || (end < read && data[end] is not ((byte)'\r' or (byte)'\n')))
                {
                    continue;
                }

                string stamp = Encoding.Latin1.GetString(data, at - 24, 24);
                if (data[at - 25] == (byte)'[' && (at == 25 || data[at - 26] == (byte)'\n')
                    && DateTime.TryParseExact(stamp, "ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime time))
                {
                    return time;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return null;
    }
}
