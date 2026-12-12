using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Updates;

/// <summary>
/// One section of the changelog: "1.17.3" (one version) or "1.16.x" (a whole minor version folded into one section, <see cref="Patch"/>
/// -1), with its lines.
/// </summary>
public sealed record ReleaseNote(string Label, int Major, int Minor, int Patch, IReadOnlyList<string> Lines)
{
    public bool IsFolded => Patch < 0;

    /// <summary>The first version the section covers.</summary>
    public Version First => new(Major, Minor, IsFolded ? 0 : Patch);

    /// <summary>The first version after the section ("1.16.x" ends before 1.17.0).</summary>
    public Version End => IsFolded ? new Version(Major, Minor + 1, 0) : new Version(Major, Minor, Patch + 1);
}

/// <summary>The README changelog read into sections, and the sections between two versions for the What's New window.</summary>
public static partial class ReleaseNotes
{
    [GeneratedRegex(@"^###\s+v?(\d+)\.(\d+)\.(\d+|x)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Heading();

    /// <summary>Every "### X.Y.Z" or "### X.Y.x" section under "## Changelog", in the order written (newest first).</summary>
    public static IReadOnlyList<ReleaseNote> Parse(string? markdown)
    {
        var notes = new List<ReleaseNote>();
        if (string.IsNullOrEmpty(markdown))
        {
            return notes;
        }

        bool inChangelog = false;
        (string Label, int Major, int Minor, int Patch)? current = null;
        var lines = new List<string>();
        void Close()
        {
            if (current is { } c && lines.Count > 0)
            {
                notes.Add(new ReleaseNote(c.Label, c.Major, c.Minor, c.Patch, lines.ToArray()));
            }

            current = null;
            lines.Clear();
        }

        foreach (string raw in markdown.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Close();
                inChangelog = line.Equals("## Changelog", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inChangelog)
            {
                continue;
            }

            Match m = Heading().Match(line);
            if (m.Success)
            {
                Close();
                int major = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                int minor = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                int patch = m.Groups[3].Value == "x" ? -1 : int.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
                current = ($"{major}.{minor}.{m.Groups[3].Value}", major, minor, patch);
                continue;
            }

            if (current is not null && line.StartsWith("- ", StringComparison.Ordinal) && line.Length > 2)
            {
                lines.Add(line[2..].Trim());
            }
        }

        Close();
        return notes;
    }

    /// <summary>
    /// The sections after <paramref name="from"/> up to and including <paramref name="to"/>, newest first. A folded section counts when
    /// any of its versions is new to you. Without <paramref name="from"/> (the version before is not known), the sections of this minor
    /// version and the one before.
    /// </summary>
    public static IReadOnlyList<ReleaseNote> Between(IReadOnlyList<ReleaseNote> notes, Version? from, Version to)
    {
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(to);
        to = Normalize(to);
        if (from is null)
        {
            var low = new Version(to.Major, Math.Max(0, to.Minor - 1), 0); // this minor version and the one before
            return notes.Where(n => n.First <= to && n.End > low).OrderByDescending(n => n.First).ToList();
        }

        Version after = Normalize(from);
        return notes
            .Where(n => n.First <= to && n.End > Next(after) && (n.IsFolded || n.First > after))
            .OrderByDescending(n => n.First)
            .ToList();
    }

    /// <summary>"v1.17.3" or "1.17.3" as a version (major.minor.build).</summary>
    public static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        string t = text?.Trim().TrimStart('v', 'V') ?? string.Empty;
        if (!Version.TryParse(t, out Version? parsed))
        {
            return false;
        }

        version = Normalize(parsed);
        return true;
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    private static Version Next(Version v) => new(v.Major, v.Minor, v.Build + 1);
}
