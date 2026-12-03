using EQOverwatch.Core.Models;
using System.Text;
using System.Text.RegularExpressions;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Settings;

namespace EQOverwatch.Core.Sharing.Import;

/// <summary>The other trigger apps whose triggers can be imported.</summary>
public enum ForeignApp
{
    Gina,
    EqLogParser,
    Nag,
}

/// <summary>
/// One trigger read from another app, already turned into a <see cref="TriggerRule"/> (its <see cref="TriggerRule.Folder"/> holds the
/// app's group path, "GINA / Raids / Velious"), with what could not be carried over and the sound file it played, if any.
/// </summary>
public sealed record ForeignTrigger(TriggerRule Rule, IReadOnlyList<string> Notes, string SoundFile);

/// <summary>Everything read from one source: the triggers, and how many entries were skipped (no pattern, or a broken one).</summary>
public sealed record ForeignTriggerSet(ForeignApp App, string Source, IReadOnlyList<ForeignTrigger> Triggers, int Skipped)
{
    public static string AppName(ForeignApp app) => app switch
    {
        ForeignApp.Gina => "GINA",
        ForeignApp.EqLogParser => "EQLogParser",
        _ => "NAG",
    };

    public string Name => AppName(App);
}

/// <summary>A trigger as the other apps describe it, before it becomes a <see cref="TriggerRule"/>.</summary>
internal sealed class ForeignTriggerData
{
    public string Name { get; set; } = string.Empty;

    /// <summary>The patterns: one for GINA and EQLogParser, several capture phrases for NAG (any of them fires it).</summary>
    public List<(string Text, bool Regex)> Patterns { get; } = new();

    public bool IgnoreCase { get; set; }

    public bool Enabled { get; set; } = true;

    public List<string> Folder { get; set; } = new();

    public string Display { get; set; } = string.Empty;

    public string Speak { get; set; } = string.Empty;

    public string Sound { get; set; } = string.Empty;

    public double TimerSeconds { get; set; }

    public string TimerLabel { get; set; } = string.Empty;

    /// <summary>Seconds before the end for the warning (0: no warning).</summary>
    public double WarningSeconds { get; set; }

    public string WarningText { get; set; } = string.Empty;
    public string WarningSpeak { get; set; } = string.Empty;
    public string EndedText { get; set; } = string.Empty;
    public string EndedSpeak { get; set; } = string.Empty;

    /// <summary>Lines that end the timer early.</summary>
    public List<(string Text, bool Regex)> EndEarly { get; } = new();

    public TimerRestartMode RestartMode { get; set; } = TimerRestartMode.Restart;

    /// <summary>Null: no repeat. 0: until ended early. N: N more runs.</summary>
    public int? RepeatCount { get; set; }

    public List<string> Notes { get; } = new();

    /// <summary>A line that must come first, and within how many seconds (0: the default).</summary>
    public (string Text, bool Regex)? Previous { get; set; }

    public double PreviousSeconds { get; set; }

    /// <summary>The bar counts up (a stopwatch).</summary>
    public bool CountUp { get; set; }

    /// <summary>Sound files for the warning and the ended alert (paths or names as the other app gave them).</summary>
    public string WarningSound { get; set; } = string.Empty;

    public string EndedSound { get; set; } = string.Empty;

    /// <summary>Alert when the timer is ended early.</summary>
    public string EarlyText { get; set; } = string.Empty;

    public string EarlySpeak { get; set; } = string.Empty;

    public string Clipboard { get; set; } = string.Empty;

    /// <summary>A variable change; a Set value of <see cref="FirstGroupValue"/> stores the first captured group (or the line).</summary>
    public VariableChange? Variable { get; set; }

    public const string FirstGroupValue = "\u0001first";

    /// <summary>Variable conditions in our form ("name = value").</summary>
    public List<string> Conditions { get; } = new();

    /// <summary>A shallow copy with the same patterns, folder and gates, and no actions (for a second alert of the same kind).</summary>
    public ForeignTriggerData Sibling(string name)
    {
        var copy = new ForeignTriggerData
        {
            Name = name,
            IgnoreCase = IgnoreCase,
            Enabled = Enabled,
            Folder = Folder,
            Previous = Previous,
            PreviousSeconds = PreviousSeconds,
        };
        copy.Patterns.AddRange(Patterns);
        copy.Conditions.AddRange(Conditions);
        return copy;
    }
}

/// <summary>Turns the other apps' triggers into ours: their <c>{S}</c>, <c>{N}</c>, <c>{C}</c> and <c>{L}</c> tokens become regex groups and <c>${…}</c> text.</summary>
public static partial class ForeignTriggerConverter
{
    /// <summary>The regex group a converted <c>{C}</c> becomes; the trigger engine only fires when it holds the log's own character.</summary>
    public const string CharacterGroup = "EqoMe";

    private const int MaxNameChars = 100;
    private const int MaxTextChars = 500;
    private const int MaxPatternChars = 4000;

    // {C}, {L}, {TS}, {COUNTER}, {S}, {S2}, {N}, {N3}, {N>5}, {n<=1000}, {N=3}
    [GeneratedRegex(@"\{(?<t>C|L|TS|COUNTER|[SN]\d*)(?<cmp>\s*(?:[<>]=?|=)\s*\d+\s*)?\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();

    // {target} or {1} not already written as ${target}
    [GeneratedRegex(@"(?<!\$)\{(?<name>[A-Za-z_][A-Za-z0-9_]*|\d+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex BareGroupRegex();

    /// <summary>Builds the rule, or null (with the reason) when the trigger has no usable pattern.</summary>
    internal static ForeignTrigger? Build(ForeignApp app, ForeignTriggerData data, out string? skipped)
    {
        skipped = null;
        var notes = new List<string>(data.Notes);
        var parts = new List<string>();
        var checks = new List<string>();
        bool anyRegex = false;
        foreach ((string text, bool regex) in data.Patterns.Where(p => !string.IsNullOrWhiteSpace(p.Text)))
        {
            (string converted, bool isRegex) = Pattern(text, regex, notes, checks);
            parts.Add(isRegex ? converted : Regex.Escape(converted));
            anyRegex |= isRegex;
        }

        if (parts.Count == 0)
        {
            skipped = "no pattern";
            return null;
        }

        bool useRegex = anyRegex || data.IgnoreCase || parts.Count > 1;
        string pattern;
        if (!useRegex)
        {
            pattern = data.Patterns.First(p => !string.IsNullOrWhiteSpace(p.Text)).Text;
        }
        else
        {
            pattern = parts.Count == 1 ? parts[0] : string.Join("|", parts.Select(p => "(?:" + p + ")"));
            if (data.IgnoreCase)
            {
                pattern = "(?i)" + pattern;
            }
        }

        if (pattern.Length > MaxPatternChars)
        {
            skipped = "pattern too long";
            return null;
        }

        Regex compiled;
        try
        {
            compiled = new Regex(useRegex ? pattern : Regex.Escape(pattern), RegexOptions.CultureInvariant, TriggerEngineService.MatchTimeout);
        }
        catch (ArgumentException)
        {
            skipped = "pattern is not a valid regular expression";
            return null;
        }

        string display = Text(data.Display, compiled, notes);
        string speak = Text(data.Speak, compiled, notes);
        string label = Text(data.TimerLabel, compiled, notes);
        string name = Clip(data.Name.Trim(), MaxNameChars);
        var rule = new TriggerRule
        {
            Id = Guid.NewGuid(),
            Name = name.Length > 0 ? name : "Imported trigger",
            Pattern = pattern,
            UseRegex = useRegex,
            IsEnabled = data.Enabled,
            TimerDurationSeconds = Math.Clamp(data.TimerSeconds, 0, 86400),
            TimerLabelTemplate = label.Length > 0 ? Clip(label, MaxTextChars) : "${Trigger}",
            AlertTextTemplate = Clip(display, MaxTextChars),
            AudioText = Clip(speak, MaxTextChars),
            AudioFilePath = string.Empty,
            Folder = string.Join(" / ", new[] { ForeignTriggerSet.AppName(app) }.Concat(data.Folder.Select(f => f.Trim()).Where(f => f.Length > 0))),
            NumberChecks = string.Join("; ", checks.Distinct(StringComparer.Ordinal)),
        };

        if (data.Previous is { } previous && !string.IsNullOrWhiteSpace(previous.Text))
        {
            (string text, bool isRegex) = Pattern(previous.Text.Trim(), previous.Regex, notes, null);
            if (data.IgnoreCase)
            {
                text = "(?i)" + (isRegex ? text : Regex.Escape(text));
                isRegex = true;
            }

            if (!isRegex || IsValidRegex(text))
            {
                rule.PreviousEnabled = true;
                rule.PreviousPattern = Clip(text, MaxTextChars);
                rule.PreviousRegex = isRegex;
                rule.PreviousWithinSeconds = data.PreviousSeconds > 0 ? (int)Math.Clamp(Math.Round(data.PreviousSeconds), 1, 3600) : TriggerRule.DefaultPreviousWithinSeconds;
            }
            else
            {
                notes.Add("its earlier line is not a valid regular expression");
            }
        }

        if (data.Clipboard.Length > 0)
        {
            rule.ClipboardEnabled = true;
            rule.ClipboardText = Clip(Text(data.Clipboard, compiled, notes), MaxTextChars);
        }

        if (data.Variable is { } variable && variable.Name.Trim().Length > 0)
        {
            string value = variable.Value == ForeignTriggerData.FirstGroupValue
                ? (compiled.GetGroupNumbers().Length > 1 ? "${" + compiled.GroupNameFromNumber(1) + "}" : "${Line}")
                : Text(variable.Value, compiled, notes);
            rule.VariableEnabled = true;
            rule.VariableName = Clip(variable.Name.Trim(), 100);
            rule.VariableAction = variable.Action;
            rule.VariableValue = Clip(value, MaxTextChars);
        }

        if (data.Conditions.Count > 0)
        {
            rule.ConditionEnabled = true;
            rule.ConditionText = Clip(string.Join("; ", data.Conditions), MaxTextChars);
        }

        if (rule.TimerDurationSeconds > 0)
        {
            rule.TimerCountUp = data.CountUp;
            rule.TimerFromLine = compiled.GroupNumberFromName("TS") >= 0;
            rule.WarningSound = Sound(data.WarningSound, "warning", notes);
            rule.EndedSound = Sound(data.EndedSound, "ended alert", notes);
            string warnText = Text(data.WarningText, compiled, notes);
            string warnSpeak = Text(data.WarningSpeak, compiled, notes);
            if (data.WarningSeconds > 0 && (warnText.Length > 0 || warnSpeak.Length > 0 || rule.WarningSound.Length > 0))
            {
                rule.WarningEnabled = true;
                rule.WarningSeconds = (int)Math.Clamp(Math.Round(data.WarningSeconds), 1, 600);
                rule.WarningText = Clip(warnText, MaxTextChars);
                rule.WarningSpeak = Clip(warnSpeak, MaxTextChars);
            }

            rule.EndedText = Clip(Text(data.EndedText, compiled, notes), MaxTextChars);
            rule.EndedSpeak = Clip(Text(data.EndedSpeak, compiled, notes), MaxTextChars);
            rule.EndedEnabled = rule.EndedText.Length > 0 || rule.EndedSpeak.Length > 0 || rule.EndedSound.Length > 0;
            EndEarly(rule, data, notes);
            if (rule.EndEarlyEnabled)
            {
                rule.EndEarlyText = Clip(Text(data.EarlyText, compiled, notes), MaxTextChars);
                rule.EndEarlySpeak = Clip(Text(data.EarlySpeak, compiled, notes), MaxTextChars);
            }
            rule.RestartMode = data.RestartMode;
            if (data.RepeatCount is { } repeat)
            {
                rule.RepeatEnabled = true;
                rule.RepeatCount = Math.Clamp(repeat, 0, 1000);
            }
        }

        List<string> kept = notes.Distinct(StringComparer.Ordinal).ToList();
        if (kept.Count > 0)
        {
            rule.Notes = $"Imported from {ForeignTriggerSet.AppName(app)}: " + string.Join("; ", kept) + ".";
        }

        return new ForeignTrigger(rule, kept, data.Sound.Trim());
    }

    /// <summary>A sound file kept as the other app named it; a file that is not on this PC is noted so you can point it to the right one.</summary>
    private static string Sound(string file, string what, List<string> notes)
    {
        file = file.Trim();
        if (file.Length == 0)
        {
            return string.Empty;
        }

        bool found;
        try
        {
            found = Path.IsPathRooted(file) && File.Exists(file);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            found = false;
        }

        if (!found)
        {
            notes.Add($"the {what}'s sound file \"{Path.GetFileName(file)}\" is not on this PC (pick it in the editor)");
        }

        return Clip(file, MaxTextChars);
    }

    private static bool IsValidRegex(string pattern)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.CultureInvariant, TriggerEngineService.MatchTimeout);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The early-end phrases: plain text stays plain unless any of them is a regex or the trigger ignores case.</summary>
    private static void EndEarly(TriggerRule rule, ForeignTriggerData data, List<string> notes)
    {
        var converted = data.EndEarly
            .Where(p => !string.IsNullOrWhiteSpace(p.Text))
            .Select(p => Pattern(p.Text.Trim(), p.Regex, notes, null))
            .ToList();
        if (converted.Count == 0)
        {
            return;
        }

        bool regex = data.IgnoreCase || converted.Any(p => p.Regex);
        var lines = new List<string>();
        foreach ((string text, bool isRegex) in converted)
        {
            string line = !regex ? text : (data.IgnoreCase ? "(?i)" : string.Empty) + (isRegex ? text : Regex.Escape(text));
            if (regex)
            {
                try
                {
                    _ = new Regex(line, RegexOptions.CultureInvariant, TriggerEngineService.MatchTimeout);
                }
                catch (ArgumentException)
                {
                    notes.Add("an early-end phrase is not a valid regular expression");
                    continue;
                }
            }

            if (!line.Contains('\n', StringComparison.Ordinal))
            {
                lines.Add(line);
            }
        }

        if (lines.Count > 0)
        {
            rule.EndEarlyEnabled = true;
            rule.EndEarlyRegex = regex;
            rule.EndEarlyPhrases = string.Join("\n", lines.Distinct(StringComparer.Ordinal));
        }
    }

    /// <summary>
    /// One pattern in our terms. Tokens turn a plain-text pattern into a regex (the text around them escaped). Returns the pattern and
    /// whether it is a regex; plain text without tokens stays plain.
    /// </summary>
    internal static (string Pattern, bool Regex) Pattern(string text, bool regex, List<string> notes, List<string>? checks = null)
    {
        MatchCollection tokens = TokenRegex().Matches(text);
        if (tokens.Count == 0)
        {
            return (text, regex);
        }

        var sb = new StringBuilder(text.Length + 32);
        int at = 0;
        foreach (Match m in tokens)
        {
            string before = text[at..m.Index];
            sb.Append(regex ? before : System.Text.RegularExpressions.Regex.Escape(before));
            string token = m.Groups["t"].Value.ToUpperInvariant();
            bool last = m.Index + m.Length >= text.Length || text[(m.Index + m.Length)..].TrimStart() is "$" or "";
            switch (token[0])
            {
                case 'C' when token == "C":
                    sb.Append("(?<").Append(CharacterGroup).Append(">\\w+)");
                    break;
                case 'C': // COUNTER: means nothing in a pattern
                case 'L':
                    sb.Append(System.Text.RegularExpressions.Regex.Escape(m.Value));
                    break;
                case 'T':
                    sb.Append("(?<TS>\\d+(?::\\d+){0,2})");
                    break;
                case 'N':
                    sb.Append("(?<").Append(token).Append(">\\d+)");
                    if (m.Groups["cmp"].Success)
                    {
                        if (checks is not null)
                        {
                            checks.Add(token + m.Groups["cmp"].Value.Replace(" ", string.Empty, StringComparison.Ordinal));
                        }
                        else
                        {
                            notes.Add($"the number check in {m.Value} is not kept (any number matches)");
                        }
                    }

                    break;
                default: // S, S1…
                    sb.Append("(?<").Append(token).Append(last ? ">.+)" : ">.+?)");
                    break;
            }

            at = m.Index + m.Length;
        }

        string rest = text[at..];
        sb.Append(regex ? rest : System.Text.RegularExpressions.Regex.Escape(rest));
        return (sb.ToString(), true);
    }

    /// <summary>Display, speech or timer text in our <c>${…}</c> form.</summary>
    internal static string Text(string text, Regex pattern, List<string> notes)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string result = TokenRegex().Replace(text, m =>
        {
            string token = m.Groups["t"].Value.ToUpperInvariant();
            switch (token)
            {
                case "C":
                    return "${Character}";
                case "L":
                    return "${Line}";
                case "COUNTER":
                    return "${Counter}";
                default:
                    return pattern.GroupNumberFromName(token) >= 0 ? "${" + token + "}" : m.Value;
            }
        });

        // NAG and EQLogParser name their groups: "{target}" is the "target" group, "{1}" the first one.
        return BareGroupRegex().Replace(result, m =>
        {
            string name = m.Groups["name"].Value;
            bool isGroup = char.IsDigit(name[0])
                ? int.TryParse(name, out int index) && index < pattern.GetGroupNumbers().Length
                : pattern.GroupNumberFromName(name) >= 0;
            return isGroup ? "${" + name + "}" : m.Value;
        });
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];
}
