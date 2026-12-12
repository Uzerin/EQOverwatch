namespace EQOverwatch.Core.Settings;

/// <summary>A player the app has seen for certain on one server (in a /who list, or as the owner of a pet), with their class when known.</summary>
public sealed class RosterPlayerEntry
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Full class name ("Shadow Knight"), or empty when only the name is known.</summary>
    public string Class { get; set; } = string.Empty;

    /// <summary>The player's level, or 0 when it has not been seen.</summary>
    public int Level { get; set; }

    /// <summary>The server the player was seen on (empty in settings saved before servers were kept).</summary>
    public string Server { get; set; } = string.Empty;

    /// <summary>Increases every time the player is seen, so the most recent sighting across servers is known.</summary>
    public long Seen { get; set; }

    /// <summary>The day the player was last seen (null in settings saved before it was kept).</summary>
    public DateTime? LastSeen { get; set; }

    /// <summary>Each class the player had from when (UTC), oldest first; null in settings saved before it was kept.</summary>
    public List<RosterClassMark>? ClassHistory { get; set; }

    /// <summary>Log classes you removed, so reading the logs again does not bring them back; null when none.</summary>
    public List<RosterClassBlock>? ClassBlocks { get; set; }
}

/// <summary>"A Ranger from this moment on" (until the next mark): a /who, roster dump or persona switch that said so.</summary>
public sealed class RosterClassMark
{
    public DateTime At { get; set; }
    public string Class { get; set; } = string.Empty;

    /// <summary>True when you added it in the Class History tab.</summary>
    public bool Manual { get; set; }
}

/// <summary>A log class you removed: the same class seen in the logs from <see cref="From"/> to before <see cref="To"/> (UTC) is ignored.</summary>
public sealed class RosterClassBlock
{
    public DateTime From { get; set; }

    /// <summary>Null for "from then on".</summary>
    public DateTime? To { get; set; }

    public string Class { get; set; } = string.Empty;
}

/// <summary>A pet and the player it belongs to.</summary>
public sealed class RosterPetEntry
{
    public string Pet { get; set; } = string.Empty;
    public string Owner { get; set; } = string.Empty;

    /// <summary>The server the pet and its owner are on (empty in settings saved before servers were kept).</summary>
    public string Server { get; set; } = string.Empty;

    /// <summary>Increases every time the pet is seen.</summary>
    public long Seen { get; set; }

    /// <summary>The day the pet was last seen (null in settings saved before it was kept).</summary>
    public DateTime? LastSeen { get; set; }
}

/// <summary>What is saved of the player roster.</summary>
public sealed class RosterSettings
{
    public List<RosterPlayerEntry> Players { get; set; } = new();
    public List<RosterPetEntry> Pets { get; set; } = new();

    /// <summary>Count a pet's damage under its owner (one row per player) instead of listing the pet separately.</summary>
    public bool MergePetDamage { get; set; } = true;
}
