namespace EQOverwatch.Core.Settings;

/// <summary>Copies another edition's settings folder the first time this edition starts, so it opens with the same setup.</summary>
public static class SettingsFolderImport
{
    /// <summary>
    /// Copies every file under <paramref name="source"/> into <paramref name="target"/> when the target folder does not exist yet.
    /// Files that cannot be read are skipped. Returns true when a copy was made.
    /// </summary>
    public static bool CopyIfMissing(string source, string target) => CopyInto(source, target, replace: false);

    /// <summary>The marker left in a folder once <see cref="MoveOnce"/> has moved another folder into it.</summary>
    public const string MovedMarker = "moved-in.txt";

    /// <summary>
    /// Once: replaces <paramref name="target"/> with a copy of <paramref name="source"/> (a folder this edition used before). The old target
    /// is renamed to "&lt;target&gt;.backup-yyyy-MM-dd" and <paramref name="source"/> is left as it is. Returns true when it moved.
    /// </summary>
    public static bool MoveOnce(string source, string target, DateTime today)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        ArgumentException.ThrowIfNullOrEmpty(target);
        if (!Directory.Exists(source) || File.Exists(Path.Combine(target, MovedMarker)))
        {
            return false;
        }

        if (Directory.Exists(target))
        {
            string backup = target + ".backup-" + today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            for (int n = 2; Directory.Exists(backup); n++)
            {
                backup = target + ".backup-" + today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + "-" + n;
            }

            Directory.Move(target, backup);
        }

        CopyInto(source, target, replace: true);
        File.WriteAllText(Path.Combine(target, MovedMarker), "Moved in from " + source + " on " + today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        return true;
    }

    private static bool CopyInto(string source, string target, bool replace)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        ArgumentException.ThrowIfNullOrEmpty(target);
        if ((!replace && Directory.Exists(target)) || !Directory.Exists(source))
        {
            return false;
        }

        string staging = target + ".importing";
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, recursive: true);
        }

        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(staging, Path.GetRelativePath(source, file));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a file held open by the other edition is skipped
            }
        }

        Directory.CreateDirectory(staging);
        Directory.Move(staging, target); // all at once, so a copy cut short is redone next time
        return true;
    }
}
