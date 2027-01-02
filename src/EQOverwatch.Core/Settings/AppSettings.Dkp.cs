using EQOverwatch.Core.Dkp;

namespace EQOverwatch.Core.Settings;

// Guild DKP.
public sealed partial class AppSettings
{
    /// <summary>The guilds whose DKP this PC joined, each with its own random key (never the sharing ids).</summary>
    public List<DkpGuildSetting>? DkpGuilds { get; set; }

    /// <summary>The guild shown on the DKP tab.</summary>
    public string? DkpGuild { get; set; }

    /// <summary>Raid dumps already awarded or skipped.</summary>
    public List<string>? DkpDoneDumps { get; set; }

    /// <summary>Show the bid window over the game when bidding opens.</summary>
    public bool DkpBidWindow { get; set; } = true;

    /// <summary>Say "Bidding is open".</summary>
    public bool DkpBidVoice { get; set; } = true;

    public double? DkpBidLeft { get; set; }

    public double? DkpBidTop { get; set; }
}
