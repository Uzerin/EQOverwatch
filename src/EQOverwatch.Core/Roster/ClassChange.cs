namespace EQOverwatch.Core.Roster;

/// <summary>A player's class from <paramref name="At"/> (UTC) on, until the next change. <paramref name="Manual"/> when you added it.</summary>
public sealed record ClassChange(DateTime At, string Class, bool Manual);
