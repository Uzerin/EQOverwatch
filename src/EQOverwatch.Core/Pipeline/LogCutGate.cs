using System.Collections.Concurrent;

namespace EQOverwatch.Core.Pipeline;

/// <summary>
/// Keeps a log's lines from moving to its Archive folder while something reads the log from a remembered place: any number of reads run
/// together, and a cut waits for them. A cut may read the log itself.
/// </summary>
public static class LogCutGate
{
    private static readonly ConcurrentDictionary<string, ReaderWriterLockSlim> Gates = new(StringComparer.OrdinalIgnoreCase);

    public static IDisposable Read(string path)
    {
        ReaderWriterLockSlim gate = For(path);
        gate.EnterReadLock();
        return new Leave(gate.ExitReadLock);
    }

    public static IDisposable Cut(string path)
    {
        ReaderWriterLockSlim gate = For(path);
        gate.EnterWriteLock();
        return new Leave(gate.ExitWriteLock);
    }

    private static ReaderWriterLockSlim For(string path) => Gates.GetOrAdd(path, _ => new ReaderWriterLockSlim(LockRecursionPolicy.SupportsRecursion));

    private sealed class Leave(Action leave) : IDisposable
    {
        public void Dispose() => leave();
    }
}

/// <summary>Something that remembers how far it read each log, and has to follow when lines move from a log's front to its archive.</summary>
public interface ILogPositions
{
    /// <summary>How many bytes of the log were read (0: none yet).</summary>
    long ReadUpTo(string path);

    /// <summary>The log lost its first <paramref name="bytes"/> bytes: what was read stays read.</summary>
    void CutFront(string path, long bytes);
}
