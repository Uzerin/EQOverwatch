using EQOverwatch.Core.Models;
using System.IO.Compression;
using System.Text.Json;
using LiteDB;

namespace EQOverwatch.Core.Sharing.Import;

/// <summary>
/// Reads EQLogParser triggers: its trigger database (<c>triggers.db</c>, where a trigger is on when any character has it on), its
/// <c>.tgf.gz</c> exports and its quick shares (both a gzipped JSON list of folder and trigger nodes, imported turned on).
/// </summary>
public static class EqlpTriggerReader
{
    /// <summary>Where EQLogParser keeps its triggers for the current Windows user.</summary>
    public static string DefaultDatabasePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EQLogParser", "config", "triggers.db");

    /// <summary>Where EQLogParser keeps its own sounds.</summary>
    public static IEnumerable<string> SoundFolders()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "EQLogParser", "data", "sounds");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EQLogParser", "sounds");
    }

    public static ForeignTriggerSet ReadFile(string path)
    {
        if (path.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
        {
            return ReadDatabase(path);
        }

        return ReadExport(File.ReadAllBytes(path), Path.GetFileName(path));
    }

    /// <summary>A <c>.tgf.gz</c> export or a quick share: gzipped (or plain) JSON.</summary>
    public static ForeignTriggerSet ReadExport(byte[] bytes, string source)
    {
        string json;
        if (bytes.Length > 2 && bytes[0] == 0x1f && bytes[1] == 0x8b)
        {
            using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
            using var reader = new StreamReader(gzip);
            json = reader.ReadToEnd();
        }
        else
        {
            json = System.Text.Encoding.UTF8.GetString(bytes);
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        var triggers = new List<ForeignTrigger>();
        int skipped = 0;
        IEnumerable<JsonElement> roots = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray() : new[] { doc.RootElement };
        foreach (JsonElement root in roots)
        {
            Walk(root, new List<string>(), top: true);
        }

        return new ForeignTriggerSet(ForeignApp.EqLogParser, source, triggers, skipped);

        void Walk(JsonElement node, List<string> path, bool top)
        {
            string name = Str(node, "Name");
            if (node.TryGetProperty("TriggerData", out JsonElement data) && data.ValueKind == JsonValueKind.Object)
            {
                Add(Read(name, data, path, on: true), triggers, ref skipped);
                return;
            }

            // The tree's own root ("Triggers", or a nameless wrapper) is not a folder of its own.
            List<string> here = top && (name.Length == 0 || name.Equals("Triggers", StringComparison.OrdinalIgnoreCase)) ? path : new List<string>(path) { name };
            if (node.TryGetProperty("Nodes", out JsonElement children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement child in children.EnumerateArray())
                {
                    Walk(child, here, top: false);
                }
            }
        }
    }

    /// <summary>
    /// The trigger database. It is copied first, because EQLogParser may have it open; the copy is read and deleted.
    /// </summary>
    public static ForeignTriggerSet ReadDatabase(string path)
    {
        string copy = Path.Combine(Path.GetTempPath(), "eqo-eqlp-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            CopyShared(path, copy);

            // Changes EQLogParser has not folded into the file yet sit in its "-log" file.
            string log = LogFile(path);
            if (File.Exists(log))
            {
                CopyShared(log, LogFile(copy));
            }

            using var db = new LiteDatabase($"Filename={copy};Connection=direct");
            var nodes = db.GetCollection("Tree").FindAll().ToList();
            var on = new HashSet<string>(StringComparer.Ordinal);
            foreach (BsonDocument state in db.GetCollection("States").FindAll())
            {
                if (state["Enabled"] is { IsDocument: true } enabled)
                {
                    foreach (KeyValuePair<string, BsonValue> pair in enabled.AsDocument)
                    {
                        if (pair.Value.IsBoolean && pair.Value.AsBoolean)
                        {
                            on.Add(pair.Key);
                        }
                    }
                }
            }

            var byId = nodes.Where(n => n["_id"].IsString).ToDictionary(n => n["_id"].AsString, StringComparer.Ordinal);
            var triggers = new List<ForeignTrigger>();
            int skipped = 0;
            foreach (BsonDocument node in nodes.OrderBy(n => n["Index"].IsNumber ? n["Index"].AsInt32 : 0))
            {
                if (!node["TriggerData"].IsDocument)
                {
                    continue;
                }

                // The folder path, leaving out the tree's root ("Triggers"); nodes under the overlays root are not triggers.
                var folder = new List<string>();
                string? parent = node["Parent"].IsString ? node["Parent"].AsString : null;
                bool underOverlays = false;
                for (int guard = 0; parent is not null && byId.TryGetValue(parent, out BsonDocument? p) && guard < 64; guard++)
                {
                    string name = p["Name"].IsString ? p["Name"].AsString : string.Empty;
                    string? next = p["Parent"].IsString ? p["Parent"].AsString : null;
                    if (next is null)
                    {
                        underOverlays = name.Equals("Overlays", StringComparison.OrdinalIgnoreCase);
                        break;
                    }

                    folder.Insert(0, name);
                    parent = next;
                }

                if (underOverlays)
                {
                    continue;
                }

                using JsonDocument data = JsonDocument.Parse(LiteDB.JsonSerializer.Serialize(node["TriggerData"]));
                string id = node["_id"].IsString ? node["_id"].AsString : string.Empty;
                string title = node["Name"].IsString ? node["Name"].AsString : string.Empty;
                Add(Read(title, data.RootElement, folder, on.Contains(id)), triggers, ref skipped);
            }

            return new ForeignTriggerSet(ForeignApp.EqLogParser, Path.GetFileName(path), triggers, skipped);
        }
        finally
        {
            foreach (string file in new[] { copy, LogFile(copy) })
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private static string LogFile(string db) => Path.Combine(Path.GetDirectoryName(db) ?? string.Empty, Path.GetFileNameWithoutExtension(db) + "-log" + Path.GetExtension(db));

    private static void CopyShared(string from, string to)
    {
        using FileStream source = new(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using FileStream target = File.Create(to);
        source.CopyTo(target);
    }

    private static void Add(ForeignTriggerData data, List<ForeignTrigger> triggers, ref int skipped)
    {
        if (ForeignTriggerConverter.Build(ForeignApp.EqLogParser, data, out _) is { } built)
        {
            triggers.Add(built);
        }
        else
        {
            skipped++;
        }
    }

    private static ForeignTriggerData Read(string name, JsonElement t, List<string> folder, bool on)
    {
        var data = new ForeignTriggerData { Name = name, IgnoreCase = true, Enabled = on, Folder = folder };
        data.Patterns.Add((Str(t, "Pattern"), Bool(t, "UseRegex")));
        data.Display = Str(t, "TextToDisplay");
        data.Speak = Str(t, "TextToSpeak");
        data.Sound = Str(t, "SoundToPlay");
        if (Str(t, "PreviousPattern").Length > 0)
        {
            data.Previous = (Str(t, "PreviousPattern"), Bool(t, "PreviousUseRegex"));
        }

        // Variables: the first action is kept; "0 set / 1 clear" of a value or a counter.
        if (t.TryGetProperty("VariableActions", out JsonElement vars) && vars.ValueKind == JsonValueKind.Array)
        {
            List<JsonElement> list = vars.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Object && Str(v, "VariableName").Length > 0).ToList();
            if (list.Count > 0)
            {
                JsonElement v = list[0];
                data.Variable = new Models.VariableChange(
                    Str(v, "VariableName"),
                    Int(v, "ActionType") == 1 ? Models.VariableAction.Clear : Int(v, "DataType") == 1 ? Models.VariableAction.Add : Models.VariableAction.Set,
                    Str(v, "Value"));
                if (list.Count > 1)
                {
                    data.Notes.Add("only its first variable change is kept");
                }
            }
        }

        if (Str(t, "MatchVariableCondition") is { Length: > 0 } condition)
        {
            if (Models.VariableCondition.ParseAll(condition).Count > 0)
            {
                data.Conditions.Add(condition);
            }
            else
            {
                data.Notes.Add($"its variable condition \"{condition}\" could not be read");
            }
        }

        // TimerType: 0 none, 1 and 2 countdown, 3 progress, 4 repeating; old files only set EnableTimer.
        int type = Int(t, "TimerType");
        bool timer = type > 0 || Bool(t, "EnableTimer");
        if (timer)
        {
            data.TimerSeconds = Num(t, "DurationSeconds");
            data.TimerLabel = Str(t, "AltTimerName");
            if (type == 3)
            {
                data.CountUp = true; // a progress bar fills up
            }
            else if (type == 4)
            {
                data.RepeatCount = Math.Max(0, Int(t, "TimesToLoop") - 1); // EQLogParser counts every run, we count the runs after the first
            }

            data.WarningSeconds = Num(t, "WarningSeconds");
            data.WarningText = Str(t, "WarningTextToDisplay");
            data.WarningSpeak = Str(t, "WarningTextToSpeak");
            data.EndedText = Str(t, "EndTextToDisplay");
            data.EndedSpeak = Str(t, "EndTextToSpeak");
            data.EndEarly.Add((Str(t, "EndEarlyPattern"), Bool(t, "EndUseRegex")));
            data.EndEarly.Add((Str(t, "EndEarlyPattern2"), Bool(t, "EndUseRegex2")));
            data.EndEarly.Add((Str(t, "EndEarlyPattern3"), Bool(t, "EndUseRegex3")));
            data.EarlyText = Str(t, "EndEarlyTextToDisplay");
            data.EarlySpeak = Str(t, "EndEarlyTextToSpeak");
            data.WarningSound = Str(t, "WarningSoundToPlay");
            data.EndedSound = Str(t, "EndSoundToPlay");

            // 0 another timer, 1 and 2 restart, 3 and 4 do nothing while one runs.
            data.RestartMode = Int(t, "TriggerAgainOption") switch
            {
                0 => TimerRestartMode.StartAnother,
                3 or 4 => TimerRestartMode.Ignore,
                _ => TimerRestartMode.Restart,
            };
        }

        return data;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() ?? string.Empty : string.Empty;

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;

    private static double Num(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out JsonElement v))
        {
            return 0;
        }

        if (v.ValueKind == JsonValueKind.Number)
        {
            return v.GetDouble();
        }

        // LiteDB writes some numbers as {"$numberDouble": "12"} or {"$numberLong": "12"}.
        return v.ValueKind == JsonValueKind.Object && v.EnumerateObject().FirstOrDefault().Value is { ValueKind: JsonValueKind.String } s
            && double.TryParse(s.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : 0;
    }
}
