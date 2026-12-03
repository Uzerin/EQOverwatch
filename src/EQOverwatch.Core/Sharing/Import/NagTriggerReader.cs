using EQOverwatch.Core.Models;
using System.Text.Json;

namespace EQOverwatch.Core.Sharing.Import;

/// <summary>
/// Reads EQ NAG triggers: its trigger database (<c>trigger-database.json</c>) and its quick shares (the same triggers and folders,
/// in a list of versions). A NAG trigger whose actions answer different capture phrases becomes one trigger per set of phrases.
/// </summary>
public static class NagTriggerReader
{
    /// <summary>The folder EQ NAG keeps its data in for the current Windows user.</summary>
    public static string DataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "electron-angular-eq-parse");

    public static string DefaultDatabasePath => Path.Combine(DataFolder, "trigger-database.json");

    public static ForeignTriggerSet ReadFile(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using JsonDocument doc = JsonDocument.Parse(stream);
        return Read(doc.RootElement, Path.GetFileName(path), SoundFiles(Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, "files-database.json")));
    }

    /// <summary>A quick share as NAG's server sends it: its versions, of which the newest is read.</summary>
    public static ForeignTriggerSet ReadQuickShare(string json, string source)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
        {
            root = root.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Object)
                .OrderByDescending(v => Str(v, "timeStamp"), StringComparer.Ordinal).FirstOrDefault();
        }

        JsonElement model = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("model", out JsonElement m) ? m : root;
        return Read(model, source, new Dictionary<string, string>());
    }

    /// <summary>NAG's sound files: file id to the file on disk (from <c>files-database.json</c> next to the triggers).</summary>
    private static Dictionary<string, string> SoundFiles(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(path))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("files", out JsonElement files) && files.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement f in files.EnumerateArray())
                    {
                        map[Str(f, "fileId")] = Str(f, "physicalName");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return map;
    }

    internal static ForeignTriggerSet Read(JsonElement model, string source, IReadOnlyDictionary<string, string> sounds)
    {
        // Folder id to its path and whether it and every folder above it are active.
        var folders = new Dictionary<string, (List<string> Path, bool Active)>(StringComparer.Ordinal);
        if (model.TryGetProperty("folders", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement f in list.EnumerateArray())
            {
                AddFolder(f, new List<string>(), true);
            }
        }

        var triggers = new List<ForeignTrigger>();
        int skipped = 0;
        if (model.TryGetProperty("triggers", out JsonElement all) && all.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement t in all.EnumerateArray())
            {
                (List<string> path, bool active) = folders.TryGetValue(Str(t, "folderId"), out var folder) ? folder : (new List<string>(), true);
                foreach (ForeignTriggerData data in ReadTrigger(t, path, active && !(t.TryGetProperty("enabled", out JsonElement en) && en.ValueKind == JsonValueKind.False), sounds))
                {
                    if (ForeignTriggerConverter.Build(ForeignApp.Nag, data, out _) is { } built)
                    {
                        triggers.Add(built);
                    }
                    else
                    {
                        skipped++;
                    }
                }
            }
        }

        return new ForeignTriggerSet(ForeignApp.Nag, source, triggers, skipped);

        void AddFolder(JsonElement f, List<string> above, bool activeAbove)
        {
            var path = new List<string>(above) { Str(f, "name") };
            bool active = activeAbove && !(f.TryGetProperty("active", out JsonElement a) && a.ValueKind == JsonValueKind.False);
            folders[Str(f, "folderId")] = (path, active);
            if (f.TryGetProperty("children", out JsonElement children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement child in children.EnumerateArray())
                {
                    AddFolder(child, path, active);
                }
            }
        }
    }

    private static IEnumerable<ForeignTriggerData> ReadTrigger(JsonElement t, List<string> folder, bool on, IReadOnlyDictionary<string, string> sounds)
    {
        var phrases = new List<(string Id, string Text, bool Regex)>();
        bool sequence = false;
        if (t.TryGetProperty("capturePhrases", out JsonElement cp) && cp.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement p in cp.EnumerateArray())
            {
                // A phrase without "useRegEx" is a regex in NAG unless the trigger says otherwise.
                bool regex = p.TryGetProperty("useRegEx", out JsonElement r) ? r.ValueKind == JsonValueKind.True
                    : !(t.TryGetProperty("useRegEx", out JsonElement tr) && tr.ValueKind == JsonValueKind.False);
                phrases.Add((Str(p, "phraseId"), Str(p, "phrase"), regex));
                sequence |= p.TryGetProperty("requirePreviousPhrase", out JsonElement prev) && prev.ValueKind == JsonValueKind.True;
            }
        }

        var actions = t.TryGetProperty("actions", out JsonElement ac) && ac.ValueKind == JsonValueKind.Array
            ? ac.EnumerateArray().Where(a => Int(a, "actionType") >= 0).ToList()
            : new List<JsonElement>();

        // Actions that answer only some phrases get a trigger of their own, so each alert still fires only on its own phrases.
        var allIds = phrases.Select(p => p.Id).ToList();
        var sets = actions.GroupBy(a => string.Join("|", PhraseIds(a, allIds).Order(StringComparer.Ordinal)))
            .Select(g => (Key: g.Key, Actions: g.ToList())).ToList();
        if (sets.Count == 0)
        {
            sets.Add((string.Join("|", allIds), new List<JsonElement>()));
        }

        string name = Str(t, "name");
        int part = 0;
        foreach ((string key, List<JsonElement> setActions) in sets)
        {
            var ids = key.Split('|').ToHashSet(StringComparer.Ordinal);
            var data = new ForeignTriggerData
            {
                Name = sets.Count > 1 && part++ > 0 ? $"{name} ({part})" : name,
                Enabled = on,
                Folder = folder,
            };
            foreach ((string id, string text, bool regex) in phrases.Where(p => ids.Contains(p.Id)))
            {
                data.Patterns.Add((text, regex));
            }

            if (sequence)
            {
                data.Notes.Add("phrases that must follow an earlier one fire on their own");
            }

            if (t.TryGetProperty("conditions", out JsonElement cond) && cond.ValueKind == JsonValueKind.Array && cond.GetArrayLength() > 0)
            {
                data.Notes.Add("its conditions are not supported (it fires every time)");
            }

            foreach (JsonElement a in setActions)
            {
                ReadAction(a, data, sounds);
            }

            yield return data;
        }
    }

    private static List<string> PhraseIds(JsonElement action, List<string> all)
    {
        List<string> ids = action.TryGetProperty("phrases", out JsonElement p) && p.ValueKind == JsonValueKind.Array
            ? p.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(all.Contains).ToList()
            : new List<string>();
        return ids.Count > 0 ? ids : all;
    }

    private static void ReadAction(JsonElement a, ForeignTriggerData data, IReadOnlyDictionary<string, string> sounds)
    {
        int type = Int(a, "actionType");
        string text = Str(a, "displayText");
        switch (type)
        {
            case 0 when data.Display.Length == 0: // display text
                data.Display = text;
                break;
            case 1 when data.Sound.Length == 0: // sound file
                string id = Str(a, "audioFileId");
                data.Sound = sounds.TryGetValue(id, out string? file) ? file : string.Empty;
                if (data.Sound.Length == 0)
                {
                    data.Notes.Add("its sound file was not found");
                }

                break;
            case 2 when data.Speak.Length == 0: // speech
                data.Speak = text;
                break;
            case 3 or 4 or 6 or 10 when data.TimerSeconds <= 0: // timer, countdown, DoT timer, buff timer
                data.TimerSeconds = Num(a, "duration");
                data.TimerLabel = text;
                if (data.TimerSeconds <= 0)
                {
                    data.Notes.Add("a timer with no set length is not supported");
                }

                if (type is 6 or 10)
                {
                    data.Notes.Add("a per-target timer runs as one timer");
                }

                if (Flag(a, "repeatTimer"))
                {
                    data.RepeatCount = Math.Max(0, Int(a, "repeatCount"));
                }

                if (a.TryGetProperty("endEarlyPhrases", out JsonElement ee) && ee.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement p in ee.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object))
                    {
                        data.EndEarly.Add((Str(p, "phrase"), Flag(p, "useRegEx")));
                    }
                }

                if (Flag(a, "ifEndingSoon"))
                {
                    data.WarningSeconds = Num(a, "endingDuration");
                    data.WarningText = Flag(a, "endingSoonDisplayText") ? Str(a, "endingSoonText") : string.Empty;
                    data.WarningSpeak = Flag(a, "endingSoonSpeak") ? Str(a, "endingSoonSpeakPhrase") : string.Empty;
                    if (Flag(a, "endingPlayAudio"))
                    {
                        data.Notes.Add("the warning's sound file is not kept");
                    }
                }

                data.EndedText = Flag(a, "endedDisplayText") ? Str(a, "endedText") : string.Empty;
                data.EndedSpeak = Flag(a, "endedSpeak") ? Str(a, "endedSpeakPhrase") : string.Empty;
                if (Flag(a, "endedPlayAudio"))
                {
                    data.Notes.Add("the ended alert's sound file is not kept");
                }

                // NAG: 0 another timer, 1 restart the same text, 2 restart, 3 do nothing.
                data.RestartMode = !a.TryGetProperty("restartBehavior", out JsonElement rb) || rb.ValueKind != JsonValueKind.Number
                    ? TimerRestartMode.Restart
                    : Int(a, "restartBehavior") switch
                    {
                        0 => TimerRestartMode.StartAnother,
                        3 => TimerRestartMode.Ignore,
                        _ => TimerRestartMode.Restart,
                    };

                break;
            case 0 or 1 or 2 or 3 or 4 or 6 or 10:
                data.Notes.Add("only its first alert of each kind is kept");
                break;
            case 5 or 7 or 8:
                data.Notes.Add("variables and counters are not supported");
                break;
            case 9:
                data.Notes.Add("copy to clipboard is not supported");
                break;
            default:
                data.Notes.Add($"NAG action {type} is not supported");
                break;
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() ?? string.Empty : string.Empty;

    private static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;

    private static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : -1;

    private static double Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
}
