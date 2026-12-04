using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace EQOverwatch.Core.Characters;

/// <summary>One button EQ Overwatch puts on hotbar 6: a social with up to five commands.</summary>
public sealed record HotbarButton(string Name, IReadOnlyList<string> Lines);

/// <summary>
/// The social buttons on hotbar 6 that run every command EQ Overwatch reads: Data 1, Data 2 and Data 3 for everyone, and No Rods (blocks
/// the modulation rod buffs) for classes without mana. They live in a character's EQ settings files (<c>Name_server_CLS.ini</c>): the social
/// under <c>[Socials]</c> (page 10, or page 9 when the user's own buttons are there) and a link to it under <c>[HotButtons6]</c>. Lines are only
/// added; a social or hotbar slot holding anything is never changed. EQ rewrites these files when the character camps, so this is only done
/// while it is logged out.
/// </summary>
public static partial class HotbarButtons
{
    public static readonly HotbarButton Data1 = new("Data 1", new[]
    {
        "/outputfile inventory", "/outputfile spellbook", "/outputfile missingspells", "/outputfile achievements", "/outputfile faction",
    });

    public static readonly HotbarButton Data2 = new("Data 2", new[]
    {
        "/outputfile recipes all", "/outputfile guild", "/outputfile guildbank", "/outputfile raid", "/played",
    });

    public static readonly HotbarButton Data3 = new("Data 3", new[] { "/who", "/time", "/loc", "/pet leader" });

    public static readonly HotbarButton NoRods = new("No Rods", new[]
    {
        "/blockspell add me 1503 2538 3188 10700 10763 10764 14675 14676 14677 14731 14732",
        "/blockspell add me 14733 18742 18743 18744 18798 18799 18800 26772 26773 26774 26841",
        "/blockspell add me 26842 26843 29894 29895 29896 29969 29970 29971 35945 35946 35947",
        "/blockspell add me 36015 36016 36017 44737 44738 44739 44804 44805 44806 56954 56955",
        "/blockspell add me 56956 60224 60225 60226 63693 63694 63695 67636 72585",
    });

    private static readonly string[] NoManaClasses = { "WAR", "MNK", "ROG", "BER" };

    /// <summary>The buttons a file of class <paramref name="classCode"/> ("WAR", "CLR"; empty when not known) should have.</summary>
    public static IReadOnlyList<HotbarButton> For(string classCode) =>
        NoManaClasses.Contains(classCode, StringComparer.OrdinalIgnoreCase)
            ? new[] { Data1, Data2, NoRods, Data3 }
            : new[] { Data1, Data2, Data3 };

    /// <summary>The three-letter class code of a class name ("Warrior" → "WAR"), or empty.</summary>
    public static string ClassCode(string? className)
    {
        string c = (className ?? string.Empty).Trim().ToLowerInvariant();
        return c switch
        {
            "warrior" => "WAR", "monk" => "MNK", "rogue" => "ROG", "berserker" => "BER", "cleric" => "CLR", "druid" => "DRU",
            "shaman" => "SHM", "wizard" => "WIZ", "magician" => "MAG", "enchanter" => "ENC", "necromancer" => "NEC", "paladin" => "PAL",
            "shadow knight" => "SHD", "ranger" => "RNG", "bard" => "BRD", "beastlord" => "BST",
            _ => string.Empty,
        };
    }

    /// <summary>
    /// A character's class settings files (<c>Name_server_CLS.ini</c>) with their class codes; when it has none, its <c>Name_server.ini</c>
    /// with <paramref name="classCode"/>.
    /// </summary>
    public static IReadOnlyList<(string File, string ClassCode)> FilesFor(string eqFolder, string character, string server, string classCode)
    {
        IReadOnlyList<string> all = OverwatchSocials.FilesFor(eqFolder, character, server);
        string stem = character + "_" + server;
        var classed = all.Where(f => Path.GetFileNameWithoutExtension(f).Length == stem.Length + 4)
            .Select(f => (f, Path.GetFileNameWithoutExtension(f)[^3..].ToUpperInvariant())).ToList();
        if (classed.Count > 0)
        {
            return classed;
        }

        return all.Select(f => (f, classCode)).ToList();
    }

    [GeneratedRegex(@"^Page(?<p>\d+)Button(?<b>\d+)(?<k>Name|Color|Line[1-5])$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SocialKey();

    [GeneratedRegex(@"^Page1Button(?<n>\d+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex HotKey();

    private sealed class Ini
    {
        public readonly List<string> Head = new();
        public readonly List<(string Name, List<string> Lines)> Sections = new();

        public List<string>? Section(string name) =>
            Sections.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Lines;

        public static Ini Parse(string text)
        {
            var ini = new Ini();
            List<string> current = ini.Head;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                string trimmed = line.Trim();
                if (trimmed.Length > 2 && trimmed[0] == '[' && trimmed[^1] == ']')
                {
                    current = new List<string>();
                    ini.Sections.Add((trimmed[1..^1], current));
                }
                else
                {
                    current.Add(line);
                }
            }

            return ini;
        }

        public static IEnumerable<(string Key, string Value)> Pairs(List<string>? lines) =>
            (lines ?? new List<string>()).Select(l => l.Split('=', 2)).Where(p => p.Length == 2).Select(p => (p[0].Trim(), p[1]));
    }

    /// <summary>The names of the buttons <paramref name="text"/> is missing (no social of that name, or not on hotbar 6).</summary>
    public static IReadOnlyList<string> Missing(string text, IReadOnlyList<HotbarButton> buttons)
    {
        Ini ini = Ini.Parse(text);
        var socials = Socials(ini);
        var onBar = OnHotbar(ini);
        return buttons.Where(b => !socials.TryGetValue(b.Name, out (int P, int B) slot) || !onBar.Contains(Index(slot)))
            .Select(b => b.Name).ToList();
    }

    // Social name -> its first slot.
    private static Dictionary<string, (int P, int B)> Socials(Ini ini)
    {
        var byName = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string value) in Ini.Pairs(ini.Section("Socials")))
        {
            if (SocialKey().Match(key) is { Success: true } k && k.Groups["k"].Value.Equals("Name", StringComparison.OrdinalIgnoreCase))
            {
                byName.TryAdd(value.Trim(), (int.Parse(k.Groups["p"].Value, CultureInfo.InvariantCulture), int.Parse(k.Groups["b"].Value, CultureInfo.InvariantCulture)));
            }
        }

        return byName;
    }

    private static HashSet<int> OnHotbar(Ini ini)
    {
        var used = new HashSet<int>();
        foreach ((string key, string value) in Ini.Pairs(ini.Section("HotButtons6")))
        {
            if (HotKey().IsMatch(key) && value.StartsWith('E') && int.TryParse(value[1..].Split(',')[0], NumberStyles.None, CultureInfo.InvariantCulture, out int e))
            {
                used.Add(e);
            }
        }

        return used;
    }

    private static int Index((int P, int B) slot) => (slot.P - 1) * 12 + (slot.B - 1);

    /// <summary>The text with the missing buttons added, or null when nothing is missing or there is no room.</summary>
    public static string? Add(string text, IReadOnlyList<HotbarButton> buttons)
    {
        Ini ini = Ini.Parse(text);
        var socials = Socials(ini);
        var used = new HashSet<(int, int)>();
        foreach ((string key, _) in Ini.Pairs(ini.Section("Socials")))
        {
            if (SocialKey().Match(key) is { Success: true } k)
            {
                used.Add((int.Parse(k.Groups["p"].Value, CultureInfo.InvariantCulture), int.Parse(k.Groups["b"].Value, CultureInfo.InvariantCulture)));
            }
        }

        var hotKeys = new HashSet<int>(Ini.Pairs(ini.Section("HotButtons6")).Select(p => HotKey().Match(p.Key)).Where(m => m.Success)
            .Select(m => int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture)));
        var onBar = OnHotbar(ini);
        var newSocials = new List<string>();
        var newHot = new List<string>();
        for (int i = 0; i < buttons.Count; i++)
        {
            HotbarButton button = buttons[i];
            if (!socials.TryGetValue(button.Name, out (int P, int B) slot))
            {
                int place = button == NoRods ? 3 : button == Data3 ? 4 : i + 1;
                (int, int)? free = new[] { (10, place), (9, place) }.Concat(Enumerable.Range(1, 12).Select(b => (9, b)))
                    .Cast<(int, int)?>().FirstOrDefault(s => !used.Contains(s!.Value));
                if (free is null)
                {
                    return null;
                }

                slot = free.Value;
                used.Add(slot);
                socials[button.Name] = slot;
                string prefix = $"Page{slot.P.ToString(CultureInfo.InvariantCulture)}Button{slot.B.ToString(CultureInfo.InvariantCulture)}";
                newSocials.Add(prefix + "Name=" + button.Name);
                newSocials.Add(prefix + "Color=0");
                for (int l = 0; l < button.Lines.Count; l++)
                {
                    newSocials.Add(prefix + "Line" + (l + 1).ToString(CultureInfo.InvariantCulture) + "=" + button.Lines[l]);
                }
            }

            if (onBar.Contains(Index(slot)))
            {
                continue;
            }

            int n = Enumerable.Range(1, 12).FirstOrDefault(x => !hotKeys.Contains(x));
            if (n == 0)
            {
                return null;
            }

            hotKeys.Add(n);
            onBar.Add(Index(slot));
            newHot.Add($"Page1Button{n.ToString(CultureInfo.InvariantCulture)}=E{Index(slot).ToString(CultureInfo.InvariantCulture)},@-1,0000000000000000,0,{button.Name},");
        }

        if (newSocials.Count == 0 && newHot.Count == 0)
        {
            return null;
        }

        Append(ini, "Socials", newSocials);
        Append(ini, "HotButtons6", newHot);
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = new List<string>(ini.Head);
        foreach ((string name, List<string> body) in ini.Sections)
        {
            lines.Add("[" + name + "]");
            lines.AddRange(body);
        }

        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return string.Join(newline, lines) + newline;
    }

    private static void Append(Ini ini, string section, List<string> added)
    {
        if (added.Count == 0)
        {
            return;
        }

        List<string>? body = ini.Section(section);
        if (body is null)
        {
            if (ini.Sections.Count > 0 && ini.Sections[^1].Lines is { Count: > 0 } last && last[^1].Length != 0)
            {
                last.Add(string.Empty);
            }

            ini.Sections.Add((section, new List<string>(added)));
            return;
        }

        // After the section's last non-blank line, so a blank line before the next section stays where it was.
        int at = body.Count;
        while (at > 0 && body[at - 1].Trim().Length == 0)
        {
            at--;
        }

        body.InsertRange(at, added);
    }

    /// <summary>What one character's files are missing (button names, each once), or null when it has no settings file.</summary>
    public static IReadOnlyList<string>? MissingFor(IReadOnlyList<(string File, string ClassCode)> files)
    {
        if (files.Count == 0)
        {
            return null;
        }

        var missing = new List<string>();
        foreach ((string file, string code) in files)
        {
            try
            {
                foreach (string name in Missing(File.ReadAllText(file, Encoding.Latin1), For(code)))
                {
                    if (!missing.Contains(name))
                    {
                        missing.Add(name);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // unreadable now: checked again later
            }
        }

        return missing;
    }

    /// <summary>Adds the missing buttons to each file (a copy of each changed file is kept as <c>.ini.bak</c>). Returns how many files changed.</summary>
    public static int AddTo(IReadOnlyList<(string File, string ClassCode)> files)
    {
        int changed = 0;
        foreach ((string file, string code) in files)
        {
            string text = File.ReadAllText(file, Encoding.Latin1);
            if (Add(text, For(code)) is { } updated)
            {
                File.Copy(file, file + ".bak", overwrite: true);
                File.WriteAllText(file, updated, Encoding.Latin1);
                changed++;
            }
        }

        return changed;
    }
}
