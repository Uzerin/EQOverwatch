using System.Text;
using EQOverwatch.Core.Parsing;
using EQOverwatch.Core.Pipeline;

namespace EQOverwatch.Core.Characters;

/// <summary>A log whose lines are nearly all in another log of the same server (a copy of it under another name).</summary>
public sealed record DuplicateLog(string Path, string Character, string Server, string OfPath, string OfCharacter, long Lines, double Share);

/// <summary>
/// Finds logs that copy another log: at least <see cref="MinShare"/> of the lines (with their times), and of the character's own "You"
/// lines, are also in one other log of the same server. A box sitting in the same raid shares the raid's lines but not its own, so it
/// is not taken for a copy.
/// <para>Lines are compared by a 64-bit hash, and only the lines whose hash falls in a fixed 1-in-<see cref="SampleEvery"/> sample
/// (the same lines in every log), which keeps a few GB of logs to a few MB in memory. Logs with fewer than <see cref="MinSamples"/>
/// sampled lines are too small to judge and are never called copies.</para>
/// </summary>
public static class DuplicateLogFinder
{
    public const double MinShare = 0.95;
    public const int SampleEvery = 8;
    public const int MinSamples = 64;

    private sealed class Sampled
    {
        public required string Path { get; init; }
        public required string Character { get; init; }
        public required string Server { get; init; }
        public ulong[] All { get; set; } = Array.Empty<ulong>();
        public ulong[] Own { get; set; } = Array.Empty<ulong>();
        public long Lines { get; set; }
        public DateTime First { get; set; } = DateTime.MaxValue;
        public DateTime Last { get; set; } = DateTime.MinValue;
    }

    /// <param name="progress">Called before each log is read: how many are done, how many in all, and the file.</param>
    public static IReadOnlyList<DuplicateLog> Find(
        IReadOnlyList<(string Path, string Character, string Server)> logs,
        Action<int, int, string>? progress = null,
        CancellationToken cancellation = default)
    {
        var found = new List<DuplicateLog>();
        int done = 0;
        foreach (IGrouping<string, (string Path, string Character, string Server)> server in
                 logs.GroupBy(l => l.Server, StringComparer.OrdinalIgnoreCase))
        {
            var sampled = new List<Sampled>();
            foreach ((string path, string character, string serverName) in server)
            {
                progress?.Invoke(done++, logs.Count, path);
                if (Read(path, character, serverName, cancellation) is { } s)
                {
                    sampled.Add(s);
                }
            }

            found.AddRange(Compare(sampled));
        }

        progress?.Invoke(done, logs.Count, string.Empty);
        return found;
    }

    private static IEnumerable<DuplicateLog> Compare(List<Sampled> logs)
    {
        var copyOf = new Dictionary<Sampled, (Sampled Of, double Share)>();
        foreach (Sampled log in logs.Where(l => l.All.Length >= MinSamples))
        {
            (Sampled Of, double Share)? best = null;
            foreach (Sampled other in logs)
            {
                if (ReferenceEquals(other, log) || other.Last < log.First || other.First > log.Last)
                {
                    continue;
                }

                double share = Share(log.All, other.All);
                if (share < MinShare || (log.Own.Length >= 10 && Share(log.Own, other.Own) < MinShare))
                {
                    continue;
                }

                if (best is null || share > best.Value.Share)
                {
                    best = (other, share);
                }
            }

            if (best is { } b)
            {
                copyOf[log] = b;
            }
        }

        foreach ((Sampled log, (Sampled of, double share)) in copyOf)
        {
            // Two copies of each other: the one not linked to another character with Same As, then the larger one, then the first by
            // name, is the original.
            if (copyOf.TryGetValue(of, out var back) && ReferenceEquals(back.Of, log) && IsOriginal(log, of))
            {
                continue;
            }

            yield return new DuplicateLog(log.Path, log.Character, log.Server, of.Path, of.Character, log.Lines, share);
        }
    }

    private static bool IsLinked(Sampled log) =>
        !CharacterAliases.Resolve(log.Character, log.Server).Equals(log.Character, StringComparison.OrdinalIgnoreCase);

    private static bool IsOriginal(Sampled log, Sampled other)
    {
        if (IsLinked(log) != IsLinked(other))
        {
            return !IsLinked(log);
        }

        return log.Lines != other.Lines ? log.Lines > other.Lines : string.CompareOrdinal(log.Path, other.Path) < 0;
    }

    private static double Share(ulong[] lines, ulong[] other)
    {
        if (lines.Length == 0)
        {
            return 0;
        }

        int hits = 0;
        foreach (ulong h in lines)
        {
            if (Array.BinarySearch(other, h) >= 0)
            {
                hits++;
            }
        }

        return (double)hits / lines.Length;
    }

    private static Sampled? Read(string path, string character, string server, CancellationToken cancellation)
    {
        var all = new List<ulong>();
        var own = new List<ulong>();
        var s = new Sampled { Path = path, Character = character, Server = server };
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16,
                FileOptions.SequentialScan);
            using var reader = new StreamReader(stream, Encoding.Latin1, detectEncodingFromByteOrderMarks: false, bufferSize: 1 << 16);
            long lines = 0;
            while (reader.ReadLine() is { } line)
            {
                if ((++lines & 0xFFF) == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    HistoryThrottle.Wait(cancellation); // a live fight comes first
                }

                ulong h = Hash(line);
                if (h % SampleEvery != 0)
                {
                    continue;
                }

                all.Add(h);
                if (line.Contains("You", StringComparison.OrdinalIgnoreCase))
                {
                    own.Add(h);
                }

                if (LogLineFormat.TryParseTimestamp(line, out DateTime time))
                {
                    if (time < s.First)
                    {
                        s.First = time;
                    }

                    if (time > s.Last)
                    {
                        s.Last = time;
                    }
                }
            }

            s.Lines = lines;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        s.All = all.Distinct().Order().ToArray();
        s.Own = own.Distinct().Order().ToArray();
        return s;
    }

    /// <summary>FNV-1a over the line's characters, mixed so its low bits pick the sample evenly.</summary>
    internal static ulong Hash(string line)
    {
        ulong h = 14695981039346656037UL;
        foreach (char c in line)
        {
            h = (h ^ c) * 1099511628211UL;
        }

        h ^= h >> 33;
        h *= 0xff51afd7ed558ccdUL;
        h ^= h >> 33;
        return h;
    }
}
