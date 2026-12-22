using System.Globalization;
using System.Text;
using EQOverwatch.Core.Parsing;

namespace EQOverwatch.Core.Pipeline;

/// <summary>
/// Keeps live logs small: moves the lines older than a day into the Archive folder, one file per month
/// (Archive\2026-10\eqlog_Ream_frostreaver.txt, so the name still says the character and server), and leaves the rest in the live log.
/// Only run while EverQuest is closed and before the app starts watching the logs.
/// </summary>
public static class LogHousekeeper
{
    /// <summary>How many bytes of the log are before <paramref name="keepFrom"/> (local log time).</summary>
    public static long BytesOlderThan(string logPath, DateTime keepFrom)
    {
        using var source = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ExactOffset(source, LogSeek.FindOffset(source, keepFrom), keepFrom);
    }

    /// <summary>
    /// The same as <see cref="MoveOlderThan(string, DateTime, string)"/> for logs that <paramref name="readers"/> follow: whoever has not
    /// read the older lines yet reads them first, and every reader's place moves with the log, so no line is missed or counted twice.
    /// </summary>
    public static long MoveOlderThan(string logPath, DateTime keepFrom, string archiveRoot, IReadOnlyList<(ILogPositions Positions, Action Read)> readers)
    {
        using IDisposable cutting = LogCutGate.Cut(logPath);
        long older = BytesOlderThan(logPath, keepFrom);
        if (older <= 0)
        {
            return 0;
        }

        foreach ((ILogPositions positions, Action read) in readers)
        {
            if (positions.ReadUpTo(logPath) < older)
            {
                read();
            }
        }

        long moved = MoveOlderThan(logPath, keepFrom, archiveRoot);
        if (moved > 0)
        {
            foreach ((ILogPositions positions, _) in readers)
            {
                positions.CutFront(logPath, moved);
            }
        }

        return moved;
    }

    /// <summary>Moves what <paramref name="logPath"/> has before <paramref name="keepFrom"/> (local log time). Returns the bytes moved.</summary>
    public static long MoveOlderThan(string logPath, DateTime keepFrom, string archiveRoot)
    {
        string name = Path.GetFileName(logPath);
        string temp = logPath + ".old";
        string keep = logPath + ".keep";
        long offset;
        using (var source = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            offset = ExactOffset(source, LogSeek.FindOffset(source, keepFrom), keepFrom);
            if (offset <= 0)
            {
                return 0; // nothing older
            }

            source.Position = 0;
            using (var old = new FileStream(temp, FileMode.Create, FileAccess.Write))
            {
                CopyBytes(source, old, offset);
            }

            source.Position = offset;
            using var rest = new FileStream(keep, FileMode.Create, FileAccess.Write);
            source.CopyTo(rest);
        }

        // the older part, month by month (a line without a time stays with the month before it)
        var writers = new Dictionary<string, StreamWriter>(StringComparer.Ordinal);
        try
        {
            using var reader = new StreamReader(temp, Encoding.Latin1, detectEncodingFromByteOrderMarks: false);
            string month = keepFrom.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            while (reader.ReadLine() is { } line)
            {
                if (LogLineFormat.TryParseTimestamp(line, out DateTime stamp))
                {
                    month = stamp.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                }

                if (!writers.TryGetValue(month, out StreamWriter? writer))
                {
                    string folder = Path.Combine(archiveRoot, month);
                    Directory.CreateDirectory(folder);
                    writer = new StreamWriter(new FileStream(Path.Combine(folder, name), FileMode.Append, FileAccess.Write), Encoding.Latin1);
                    writers[month] = writer;
                }

                writer.Write(line);
                writer.Write("\r\n");
            }
        }
        finally
        {
            foreach (StreamWriter writer in writers.Values)
            {
                writer.Dispose();
            }
        }

        File.Move(keep, logPath, overwrite: true);
        File.Delete(temp);
        return offset;
    }

    /// <summary>From a line start at or before it, the exact start of the first line timestamped <paramref name="time"/> or later.</summary>
    private static long ExactOffset(Stream stream, long from, DateTime time)
    {
        stream.Position = from;
        long lineStart = from;
        var line = new List<byte>(256);
        int b;
        while ((b = stream.ReadByte()) >= 0)
        {
            if (b != 10) // not the end of the line
            {
                line.Add((byte)b);
                continue;
            }

            string text = Encoding.Latin1.GetString(line.ToArray());
            if (LogLineFormat.TryParseTimestamp(text, out DateTime stamp) && stamp >= time)
            {
                return lineStart;
            }

            lineStart = stream.Position;
            line.Clear();
        }

        string last = Encoding.Latin1.GetString(line.ToArray());
        return line.Count > 0 && LogLineFormat.TryParseTimestamp(last, out DateTime lastStamp) && lastStamp >= time ? lineStart : stream.Length;
    }

    private static void CopyBytes(Stream from, Stream to, long count)
    {
        byte[] buffer = new byte[1 << 16];
        while (count > 0)
        {
            int read = from.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (read <= 0)
            {
                break;
            }

            to.Write(buffer, 0, read);
            count -= read;
        }
    }
}
