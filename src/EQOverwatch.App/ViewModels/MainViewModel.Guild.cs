using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.App.Presentation;
using EQOverwatch.Core.Attendance;

namespace EQOverwatch.App.ViewModels;

/// <summary>One guild member on the Guild tab.</summary>
public sealed record GuildRowView(string Name, int Level, string Class, string Rank, string Alt, string LastSeen, DateTime LastSeenSort);

// The Guild tab (under Raid): the guild roster of the server you're viewing, from the newest /outputfile guild dump.
public sealed partial class MainViewModel
{
    public const int GuildRaidTab = 3;

    [ObservableProperty]
    private string _guildTitle = "Guild";

    [ObservableProperty]
    private string _guildTabStatus = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<GuildRowView> _guildRows = Array.Empty<GuildRowView>();

    /// <summary>The guilds with a roster dump ("Guild · Server"), on the server picked at the top (or every server).</summary>
    public System.Collections.ObjectModel.ObservableCollection<string> GuildChoices { get; } = new();

    /// <summary>The guild shown on the Guild tab; remembered between runs.</summary>
    [ObservableProperty]
    private string? _selectedGuildChoice;

    private string _savedGuildChoice = string.Empty;
    private bool _rebuildingGuild;
    private readonly Dictionary<string, (string Guild, string Server)> _guildChoiceKeys = new(StringComparer.Ordinal);

    partial void OnSelectedGuildChoiceChanged(string? value)
    {
        if (_rebuildingGuild || value is null)
        {
            return;
        }

        _savedGuildChoice = value;
        SaveUnlessRestoring();
        RebuildGuildTab();
    }

    private static string GuildLabel(string guild, string server) => $"{guild} · {EQOverwatch.Core.Tlp.ServerNames.Display(server)}";

    private void RebuildGuildTab()
    {
        if (_rebuildingGuild)
        {
            return;
        }

        _rebuildingGuild = true;
        try
        {
            RebuildGuildTabNow();
        }
        finally
        {
            _rebuildingGuild = false;
        }
    }

    private void RebuildGuildTabNow()
    {
        string? serverFilter = ToolsServerFilter;
        string folder = EQOverwatch.Core.Discovery.EqDirectoryScanner.Normalize(EqFolderPath);
        List<(string Guild, string Server)> guilds = GuildRoster.Guilds(folder)
            .Where(g => serverFilter is null || g.Server.Equals(serverFilter, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _guildChoiceKeys.Clear();
        foreach ((string name, string server) in guilds)
        {
            _guildChoiceKeys[GuildLabel(name, server)] = (name, server);
        }

        List<string> labels = guilds.Select(g => GuildLabel(g.Guild, g.Server)).ToList();
        string? keep = SelectedGuildChoice ?? (_savedGuildChoice.Length > 0 ? _savedGuildChoice : null);
        bool changed = ObservableSync.SyncValues(GuildChoices, labels);
        string? pick = keep is not null && labels.Contains(keep) ? keep : null;
        if (pick is null && LastPlayedLog() is { } played && played.GuildText is { Length: > 0 } playedGuild && playedGuild != "—")
        {
            string mine = GuildLabel(playedGuild, played.ServerName);
            pick = labels.Contains(mine) ? mine : null;
        }

        pick ??= labels.FirstOrDefault();
        SelectedGuildChoice = pick;
        if (changed)
        {
            OnPropertyChanged(nameof(SelectedGuildChoice));
        }

        if (pick is null || !_guildChoiceKeys.TryGetValue(pick, out var chosen))
        {
            GuildTitle = "Guild";
            GuildRows = Array.Empty<GuildRowView>();
            GuildTabStatus = serverFilter is null
                ? "No guild roster yet: type /outputfile guild in game."
                : $"No guild roster for {EQOverwatch.Core.Tlp.ServerNames.Display(serverFilter)} yet: type /outputfile guild in game.";
            return;
        }

        if (GuildRoster.ReadNewest(folder, chosen.Server, chosen.Guild) is not { } guild)
        {
            GuildTitle = "Guild";
            GuildRows = Array.Empty<GuildRowView>();
            GuildTabStatus = "That guild's roster file couldn't be read.";
            return;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        DateTime now = _clock();
        GuildRows = guild.Members
            .OrderByDescending(m => m.LastOn ?? DateTime.MinValue).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => new GuildRowView(m.Name, m.Level, m.Class, m.Rank, m.IsAlt ? "Alt" : string.Empty,
                m.LastOn is { } on ? (on.Date == now.Date ? "Today" : on.ToString("MMM d, yyyy", culture)) : string.Empty,
                m.LastOn ?? DateTime.MinValue))
            .ToList();
        int week = guild.Members.Count(m => m.LastOn is { } on && (now - on).TotalDays <= 7);
        GuildTitle = GuildLabel(guild.Guild, chosen.Server);
        GuildTabStatus = $"{guild.Members.Count:N0} members, {week:N0} on in the last 7 days. Roster from {guild.Taken.ToString("MMM d HH:mm", culture)}; type /outputfile guild for a newer one.";
    }
}
