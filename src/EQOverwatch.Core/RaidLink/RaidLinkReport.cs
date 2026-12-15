using System.IO.Compression;
using System.Text.Json;
using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Sync;

namespace EQOverwatch.Core.RaidLink;

/// <summary>
/// What one app sends after a raid boss kill: the raid boss fight and every other fight since its last report, as its own logs saw them.
/// <see cref="Characters"/> are the app's linked characters: their own rows in these fights come from their own logs, so other apps use
/// them as they are. Fight times are the sender's local times; <see cref="UtcOffsetMinutes"/> turns them into UTC.
/// </summary>
public sealed record RaidLinkReport(
    int Version,
    string App,
    List<string> Characters,
    int Connected,
    DateTime SentUtc,
    int UtcOffsetMinutes,
    List<EncounterSnapshot> Fights)
{
    public const int CurrentVersion = 1;

    /// <summary>The most fights one report carries (the newest).</summary>
    public const int MaxFights = 60;

    /// <summary>A fight with only what the merged parse uses: players, healers, damage taken and deaths.</summary>
    public static EncounterSnapshot Trim(EncounterSnapshot fight) => fight with
    {
        BossCasts = null,
        PlayerCasts = null,
        Timeline = null,
        LastSeconds = Array.Empty<LastSecondsSnapshot>(),
        TankSpans = Array.Empty<TankSpanSnapshot>(),
        LostControl = new ValueList<LostControlSnapshot>(Array.Empty<LostControlSnapshot>()),
        IsActive = false,
    };

    /// <summary>The report as JSON, gzipped and encrypted with the key.</summary>
    public byte[] Pack(string key)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            JsonSerializer.Serialize(gzip, this, FightCache.JsonOptions);
        }

        return SyncProtocol.Encrypt(key, buffer.ToArray());
    }

    /// <summary>The report, or null when it isn't for this key or can't be read.</summary>
    public static RaidLinkReport? Unpack(string key, byte[] message)
    {
        byte[]? plain = SyncProtocol.Decrypt(key, message);
        if (plain is null)
        {
            return null;
        }

        try
        {
            using var gzip = new GZipStream(new MemoryStream(plain), CompressionMode.Decompress);
            RaidLinkReport? report = JsonSerializer.Deserialize<RaidLinkReport>(gzip, FightCache.JsonOptions);
            if (report is null || report.Version != CurrentVersion || report.Fights is null || report.Characters is null)
            {
                return null;
            }

            return report with { Fights = report.Fights.Select(FightCache.WithValueLists).ToList() };
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A name sealed with the key, for the server's list of who is connected.</summary>
    public static string SealName(string key, string name) => Convert.ToBase64String(SyncProtocol.Encrypt(key, System.Text.Encoding.UTF8.GetBytes(name)));

    /// <summary>The name in <see cref="SealName"/>'s text, or null.</summary>
    public static string? OpenName(string key, string sealedName)
    {
        try
        {
            return SyncProtocol.Decrypt(key, Convert.FromBase64String(sealedName)) is { } plain ? System.Text.Encoding.UTF8.GetString(plain) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
