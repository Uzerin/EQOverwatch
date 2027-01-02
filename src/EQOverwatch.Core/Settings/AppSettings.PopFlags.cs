namespace EQOverwatch.Core.Settings;

// The Planes of Power checklist (Progress, PoP Flags).
public sealed partial class AppSettings
{
    /// <summary>The server shown on the checklist.</summary>
    public string? PopServer { get; set; }

    public bool PopOnlyMissing { get; set; }

    /// <summary>What's Next is shown in place of the checklist.</summary>
    public bool PopNext { get; set; }

    /// <summary>Characters left out of the checklist ("Name|server").</summary>
    public List<string>? PopHidden { get; set; }
}
