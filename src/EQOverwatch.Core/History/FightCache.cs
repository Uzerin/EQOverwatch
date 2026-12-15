using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using EQOverwatch.Core.Models;

namespace EQOverwatch.Core.History;

/// <summary>How far one log (or archived log) had been read: its size then, and the time of the last line read (log clock).</summary>
public sealed record LogMark(long Size, DateTime Until);

/// <summary>What the fight list knew when it was saved: its fights, and how far each log had been read.</summary>
/// <param name="Fights">Every finished fight: recent ones and raid boss fights in full, older ones as summaries.</param>
/// <param name="Marks">Each log's (or archive's) mark, by full path.</param>
/// <param name="Pending">
/// Logs whose fights were read but whose loot, drops, experience and progress were not yet (the app closed during the read), with the
/// time to read them from (null: the whole log).
/// </param>
public sealed record FightCacheData(
    IReadOnlyList<EncounterSnapshot> Fights, IReadOnlyDictionary<string, LogMark> Marks, IReadOnlyDictionary<string, DateTime?>? Pending = null);

/// <summary>
/// The fight list on disk (fights.json.gz in the app's data folder), so the app does not read the logs again each time it opens: it
/// reads only what the logs gained since. Fights older than <see cref="FullDetailDays"/> days are kept as summaries (see
/// <see cref="Summarize"/>) except raid boss fights, which stay in full.
/// </summary>
public static class FightCache
{
    public const string FileName = "fights.json.gz";

    /// <summary>Fights younger than this keep every detail; older ones become summaries (raid bosses stay in full).</summary>
    public const int FullDetailDays = 30;

    private const int FormatVersion = 1;

    private sealed record Envelope(int Version, List<EncounterSnapshot> Fights, Dictionary<string, LogMark> Marks, Dictionary<string, DateTime?>? Pending);

    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { SkipComputed } },
        };
        options.Converters.Add(new ValueListConverterFactory());
        options.Converters.Add(new AttackSliceListConverter());
        return options;
    }

    /// <summary>Leaves out properties that are worked out from others (no setter and not a constructor parameter).</summary>
    private static void SkipComputed(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }

        var parameters = new HashSet<string>(
            info.Type.GetConstructors(BindingFlags.Public | BindingFlags.Instance).SelectMany(c => c.GetParameters()).Select(p => p.Name ?? string.Empty),
            StringComparer.OrdinalIgnoreCase);
        for (int i = info.Properties.Count - 1; i >= 0; i--)
        {
            JsonPropertyInfo property = info.Properties[i];
            if (property.Set is null && !parameters.Contains(property.Name))
            {
                info.Properties.RemoveAt(i);
            }
        }
    }

    /// <summary>The fight with the heavy parts left out: casts, recaps, graph, healing, damage taken and each player's attack types.</summary>
    public static EncounterSnapshot Summarize(EncounterSnapshot fight)
    {
        ArgumentNullException.ThrowIfNull(fight);
        if (fight.IsSummary)
        {
            return fight;
        }

        return fight with
        {
            Participants = Array.AsReadOnly(fight.Participants.Select(p => p with { Attacks = null, Pets = null }).ToArray()),
            DamageTaken = null,
            BossCasts = null,
            Healing = null,
            DeathLog = fight.DeathLog is { Count: > 0 } deaths ? Array.AsReadOnly(deaths.ToArray()) : null,
            PlayerCasts = null,
            Timeline = null,
            DamageShield = null,
            LastSeconds = Array.Empty<LastSecondsSnapshot>(),
            TankSpans = Array.Empty<TankSpanSnapshot>(),
            IsSummary = true,
        };
    }

    /// <summary>Writes the fights and how far each log was read (gzip, replaced in one step so a crash leaves the old file).</summary>
    public static void Save(string path, FightCacheData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        string temp = path + ".tmp";
        var envelope = new Envelope(FormatVersion, data.Fights.ToList(), new Dictionary<string, LogMark>(data.Marks, StringComparer.OrdinalIgnoreCase),
            data.Pending is { Count: > 0 } pending ? new Dictionary<string, DateTime?>(pending, StringComparer.OrdinalIgnoreCase) : null);
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        {
            JsonSerializer.Serialize(gzip, envelope, Options);
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>The saved fights, or null when there is no file, it is from another format, or it can't be read.</summary>
    public static FightCacheData? Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            Envelope? envelope = JsonSerializer.Deserialize<Envelope>(gzip, Options);
            if (envelope is null || envelope.Version != FormatVersion)
            {
                return null;
            }

            List<EncounterSnapshot> fights = (envelope.Fights ?? new List<EncounterSnapshot>()).Select(WithValueLists).ToList();
            return new FightCacheData(fights,
                new Dictionary<string, LogMark>(envelope.Marks ?? new Dictionary<string, LogMark>(), StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, DateTime?>(envelope.Pending ?? new Dictionary<string, DateTime?>(), StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The options fights are written with (worked-out properties left out), for other files that hold fights.</summary>
    public static JsonSerializerOptions JsonOptions => Options;

    /// <summary>Each player's attack list back as an <see cref="AttackSliceList"/>, so read fights compare by value like new ones.</summary>
    public static EncounterSnapshot WithValueLists(EncounterSnapshot fight) =>
        fight.Participants.Any(p => p.Attacks is not null and not AttackSliceList)
            ? fight with
            {
                Participants = Array.AsReadOnly(fight.Participants
                    .Select(p => p.Attacks is null or AttackSliceList ? p : p with { Attacks = new AttackSliceList(p.Attacks.ToList()) }).ToArray()),
            }
            : fight;

    private sealed class ValueListConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(ValueList<>);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(ValueListConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;
    }

    private sealed class ValueListConverter<T> : JsonConverter<ValueList<T>>
    {
        public override ValueList<T>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            JsonSerializer.Deserialize<List<T>>(ref reader, options) is { } items ? new ValueList<T>(items) : null;

        public override void Write(Utf8JsonWriter writer, ValueList<T> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.ToList(), options);
    }

    private sealed class AttackSliceListConverter : JsonConverter<AttackSliceList>
    {
        public override AttackSliceList? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            JsonSerializer.Deserialize<List<AttackSlice>>(ref reader, options) is { } items ? new AttackSliceList(items) : null;

        public override void Write(Utf8JsonWriter writer, AttackSliceList value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.ToList(), options);
    }
}
