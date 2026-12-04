using EQOverwatch.Core.Models;

namespace EQOverwatch.Core.Settings;

/// <summary>
/// One spell on the Buff &amp; Song Tracker list: which spell, whether it is switched on, and which overlay its timer bar appears in.
/// The overlay is the user's choice; it is never derived from the spell file's class columns.
/// </summary>
public sealed class TrackedSpellSetting
{
    public const int MaxNameLength = 120;

    public int SpellId { get; set; }

    /// <summary>Kept so the row can still be shown before (or without) the spell file being loaded.</summary>
    public string SpellName { get; set; } = string.Empty;

    public TimerOverlayCategory Overlay { get; set; } = TimerOverlayCategory.Buffs;

    public bool IsEnabled { get; set; } = true;

    /// <summary>Whose bars the spell gets: your characters, your group, your raid and the characters marked OOG.</summary>
    public TrackTargets TrackOn { get; set; } = TrackTargets.MyCharacters;
}

/// <summary>Who a tracked spell's bars are for.</summary>
[Flags]
public enum TrackTargets
{
    None = 0,

    /// <summary>Your characters and the extra characters marked My Characters.</summary>
    MyCharacters = 1,

    /// <summary>Players seen in your characters' groups.</summary>
    Group = 2,

    /// <summary>Players seen in your characters' raids.</summary>
    Raid = 4,

    /// <summary>The extra characters marked OOG (out of group).</summary>
    Oog = 8,
}
