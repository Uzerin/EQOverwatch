using EQOverwatch.Core.Models;
using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace EQOverwatch.Core.Sharing.Import;

/// <summary>
/// Reads GINA triggers: its own settings file (<c>GINAConfig.xml</c>, where a group is on when any character has it on) and the
/// <c>.gtp</c> packages it shares (a zip holding <c>ShareData.xml</c>, where a group is on when GINA would turn it on by default).
/// </summary>
public static class GinaTriggerReader
{
    /// <summary>Where GINA keeps its settings for the current Windows user.</summary>
    public static string DefaultConfigPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GimaSoft", "GINA", "GINAConfig.xml");

    public static ForeignTriggerSet ReadFile(string path)
    {
        if (path.EndsWith(".gtp", StringComparison.OrdinalIgnoreCase))
        {
            return ReadPackage(File.ReadAllBytes(path), Path.GetFileName(path));
        }

        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ReadXml(stream, Path.GetFileName(path));
    }

    /// <summary>A <c>.gtp</c> package: a zip whose XML entry holds the shared groups.</summary>
    public static ForeignTriggerSet ReadPackage(byte[] zip, string source)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        ZipArchiveEntry entry = archive.Entries.FirstOrDefault(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            ?? archive.Entries.FirstOrDefault() ?? throw new InvalidDataException("The GINA package is empty.");
        using Stream xml = entry.Open();
        return ReadXml(xml, source);
    }

    public static ForeignTriggerSet ReadXml(Stream xml, string source)
    {
        XDocument doc = XDocument.Load(XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }));
        XElement root = doc.Root ?? throw new InvalidDataException("The GINA file has no triggers.");

        // In GINAConfig.xml each character lists the groups it has on.
        HashSet<string>? onForSomeone = null;
        if (root.Element("Characters") is { } characters)
        {
            onForSomeone = characters.Elements("Character").SelectMany(c => c.Element("TriggerGroups")?.Elements("TriggerGroup") ?? Enumerable.Empty<XElement>())
                .Select(g => (string?)g.Attribute("GroupId") ?? string.Empty).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        }

        var triggers = new List<ForeignTrigger>();
        int skipped = 0;
        Walk(root, new List<string>());
        return new ForeignTriggerSet(ForeignApp.Gina, source, triggers, skipped);

        void Walk(XElement container, List<string> path)
        {
            foreach (XElement list in container.Elements("TriggerGroups"))
            {
                Walk(list, path);
            }

            foreach (XElement group in container.Elements("TriggerGroup").Where(g => g.Element("Name") is not null))
            {
                var here = new List<string>(path) { Text(group, "Name") };
                string id = Text(group, "GroupId");
                bool on = onForSomeone is not null && onForSomeone.Count > 0
                    ? onForSomeone.Contains(id)
                    : !bool.TryParse(Text(group, "EnableByDefault"), out bool byDefault) || byDefault;
                foreach (XElement t in group.Element("Triggers")?.Elements("Trigger") ?? Enumerable.Empty<XElement>())
                {
                    if (ForeignTriggerConverter.Build(ForeignApp.Gina, Read(t, here, on), out _) is { } built)
                    {
                        triggers.Add(built);
                    }
                    else
                    {
                        skipped++;
                    }
                }

                Walk(group, here);
            }
        }
    }

    private static ForeignTriggerData Read(XElement t, List<string> folder, bool on)
    {
        var data = new ForeignTriggerData { Name = Text(t, "Name"), IgnoreCase = true, Enabled = on, Folder = folder };
        data.Patterns.Add((Text(t, "TriggerText"), Flag(t, "EnableRegex")));
        if (Flag(t, "UseText"))
        {
            data.Display = Text(t, "DisplayText");
        }

        if (Flag(t, "UseTextToVoice"))
        {
            data.Speak = Text(t, "TextToVoiceText");
        }

        if (Flag(t, "PlayMediaFile"))
        {
            data.Sound = Text(t, "MediaFileName");
            if (data.Sound.Length == 0)
            {
                data.Notes.Add("its sound file is not part of the GINA file");
            }
        }

        string timer = Text(t, "TimerType");
        if (timer is "Timer" or "RepeatingTimer")
        {
            double seconds = int.TryParse(Text(t, "TimerMillisecondDuration"), NumberStyles.None, CultureInfo.InvariantCulture, out int ms) && ms > 0
                ? ms / 1000.0
                : int.TryParse(Text(t, "TimerDuration"), NumberStyles.None, CultureInfo.InvariantCulture, out int s) ? s : 0;
            data.TimerSeconds = seconds;
            data.TimerLabel = Text(t, "TimerName");
            if (timer == "RepeatingTimer")
            {
                data.RepeatCount = 0; // GINA repeats until an early-end phrase stops it
            }

            data.RestartMode = Text(t, "TimerStartBehavior") switch
            {
                "StartNewTimer" => TimerRestartMode.StartAnother,
                "IgnoreIfRunning" => TimerRestartMode.Ignore,
                _ => TimerRestartMode.Restart,
            };
        }
        else if (timer == "Stopwatch")
        {
            // A GINA stopwatch runs until an early-end phrase stops it; ours counts up to its length (an hour unless one is set).
            double seconds = int.TryParse(Text(t, "TimerDuration"), NumberStyles.None, CultureInfo.InvariantCulture, out int s) && s > 0 ? s : 3600;
            data.TimerSeconds = seconds;
            data.TimerLabel = Text(t, "TimerName");
            data.CountUp = true;
        }

        if (data.TimerSeconds > 0)
        {
            if (Flag(t, "UseTimerEnding") && t.Element("TimerEndingTrigger") is { } ending)
            {
                data.WarningSeconds = int.TryParse(Text(t, "TimerEndingTime"), NumberStyles.None, CultureInfo.InvariantCulture, out int lead) ? lead : 0;
                data.WarningText = Flag(ending, "UseText") ? Text(ending, "DisplayText") : string.Empty;
                data.WarningSpeak = Flag(ending, "UseTextToVoice") ? Text(ending, "TextToVoiceText") : string.Empty;
                if (Flag(ending, "PlayMediaFile"))
                {
                    data.WarningSound = Text(ending, "MediaFileName");
                }
            }

            if (Flag(t, "UseTimerEnded") && t.Element("TimerEndedTrigger") is { } ended)
            {
                data.EndedText = Flag(ended, "UseText") ? Text(ended, "DisplayText") : string.Empty;
                data.EndedSpeak = Flag(ended, "UseTextToVoice") ? Text(ended, "TextToVoiceText") : string.Empty;
                if (Flag(ended, "PlayMediaFile"))
                {
                    data.EndedSound = Text(ended, "MediaFileName");
                }
            }

            foreach (XElement ender in t.Element("TimerEarlyEnders")?.Elements("EarlyEnder") ?? Enumerable.Empty<XElement>())
            {
                data.EndEarly.Add((Text(ender, "EarlyEndText"), Flag(ender, "EnableRegex")));
            }
        }

        if (Flag(t, "CopyToClipboard") && Text(t, "ClipboardText").Length > 0)
        {
            data.Clipboard = Text(t, "ClipboardText");
        }

        return data;
    }

    private static string Text(XElement e, string name) => e.Element(name)?.Value.Trim() ?? string.Empty;

    private static bool Flag(XElement e, string name) => bool.TryParse(Text(e, name), out bool on) && on;
}
