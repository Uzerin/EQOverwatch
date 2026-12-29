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
        using (var writer = new Utf8JsonWriter(gzip))
        {
            // A fight at a time, flushed as it goes: serializing the whole list at once held all of it (hundreds of MB) in one buffer.
            writer.WriteStartObject();
            writer.WriteNumber(nameof(Envelope.Version), envelope.Version);
            writer.WriteStartArray(nameof(Envelope.Fights));
            foreach (EncounterSnapshot fight in envelope.Fights)
            {
                JsonSerializer.Serialize(writer, fight, Options);
                if (writer.BytesPending > 256 * 1024)
                {
                    writer.Flush();
                }
            }

            writer.WriteEndArray();
            writer.WritePropertyName(nameof(Envelope.Marks));
            JsonSerializer.Serialize(writer, envelope.Marks, Options);
            if (envelope.Pending is { } pendingMarks)
            {
                writer.WritePropertyName(nameof(Envelope.Pending));
                JsonSerializer.Serialize(writer, pendingMarks, Options);
            }

            writer.WriteEndObject();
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
            // One copy of each repeated name (players, mobs, zones, spells), not one per fight: about half the fight list's memory.
            var options = new JsonSerializerOptions(Options);
            options.Converters.Insert(0, new SharedStringConverter());
            Envelope? envelope = JsonSerializer.Deserialize<Envelope>(gzip, options);
            if (envelope is null || envelope.Version != FormatVersion)
            {
                return null;
            }

            List<EncounterSnapshot> fights = (envelope.Fights ?? new List<EncounterSnapshot>()).Select(f => WithSharedEmpties(WithValueLists(WithUsualZone(f)))).ToList();
            return new FightCacheData(fights,
                new Dictionary<string, LogMark>(envelope.Marks ?? new Dictionary<string, LogMark>(), StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, DateTime?>(envelope.Pending ?? new Dictionary<string, DateTime?>(), StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The fight with its zone's usual name (saved as the log wrote it before 1.34.1).</summary>
    private static EncounterSnapshot WithUsualZone(EncounterSnapshot fight) =>
        fight.Zone is { Length: > 0 } zone && Maps.ZoneNames.Clean(zone) is var usual && usual != zone ? fight with { Zone = usual } : fight;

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

    /// <summary>The fight with its empty lists replaced by shared empty ones (a read fight otherwise holds a new empty list for each).</summary>
    public static EncounterSnapshot WithSharedEmpties(EncounterSnapshot fight) =>
        fight.LastSeconds is { Count: 0 } and not LastSecondsSnapshot[] || fight.TankSpans is { Count: 0 } and not TankSpanSnapshot[]
        || fight.LostControl.Count == 0 || fight.Slows.Count == 0 || fight.Procs.Count == 0
            ? fight with
            {
                LastSeconds = fight.LastSeconds.Count == 0 ? Array.Empty<LastSecondsSnapshot>() : fight.LastSeconds,
                TankSpans = fight.TankSpans.Count == 0 ? Array.Empty<TankSpanSnapshot>() : fight.TankSpans,
                LostControl = fight.LostControl.Count == 0 ? NoLostControl : fight.LostControl,
                Slows = fight.Slows.Count == 0 ? NoSlows : fight.Slows,
                Procs = fight.Procs.Count == 0 ? EncounterSnapshot.NoProcs : fight.Procs,
            }
            : fight;

    private static readonly ValueList<LostControlSnapshot> NoLostControl = new(Array.Empty<LostControlSnapshot>());
    private static readonly ValueList<CasterSlow> NoSlows = new(Array.Empty<CasterSlow>());

    /// <summary>Reads each string once per file: a repeated name comes back as the same string object.</summary>
    private sealed class SharedStringConverter : JsonConverter<string>
    {
        private readonly Dictionary<string, string> _seen = new(StringComparer.Ordinal);

        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            string? value = reader.GetString();
            if (value is null || value.Length == 0)
            {
                return value is null ? null : string.Empty;
            }

            if (value.Length > 64)
            {
                return value; // long text (recaps) is rarely repeated
            }

            if (_seen.TryGetValue(value, out string? shared))
            {
                return shared;
            }

            _seen[value] = value;
            return value;
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }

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
