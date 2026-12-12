using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace EQOverwatch.App.Services;

/// <summary>
/// Lets a second copy started from the same folder (a pinned taskbar icon, a shortcut) ask the running copy to show itself. The running
/// copy's window is hidden while it sits in the tray, so the second copy can't find it to bring it forward.
/// </summary>
public sealed class ShowSignal : IDisposable
{
    private readonly EventWaitHandle _event;
    private readonly RegisteredWaitHandle _wait;

    public ShowSignal(string folder, Action show)
    {
        ArgumentNullException.ThrowIfNull(show);
        _event = new EventWaitHandle(false, EventResetMode.AutoReset, NameFor(folder));
        _wait = ThreadPool.RegisterWaitForSingleObject(_event, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>One name per program folder, so the two editions (and copies in other folders) never wake each other.</summary>
    public static string NameFor(string folder)
    {
        string key = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
        return @"Local\EQOverwatch-Show-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0, 16);
    }

    /// <summary>Asks the copy running from <paramref name="folder"/> to show itself; false when none is listening.</summary>
    public static bool TrySend(string folder)
    {
        try
        {
            using EventWaitHandle other = EventWaitHandle.OpenExisting(NameFor(folder));
            return other.Set();
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        // Wait until the thread pool lets go of the event: until then it stays open, and a copy started right after this one closed
        // would think it is still running.
        using var released = new ManualResetEvent(false);
        if (_wait.Unregister(released))
        {
            released.WaitOne(TimeSpan.FromSeconds(2));
        }

        _event.Dispose();
    }
}
