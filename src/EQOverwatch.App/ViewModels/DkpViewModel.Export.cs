using System.Globalization;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using EQOverwatch.Core.Dkp;

namespace EQOverwatch.App.ViewModels;

// Everything a member can see, as an Excel file.
public sealed partial class DkpViewModel
{
    /// <summary>"Test Guild_vaniki DKP 2027-01-01.xlsx".</summary>
    public string ExportName
    {
        get
        {
            string guild = SelectedGuild?.Guild is { } g ? $"{g.Name}_{g.Server}" : "Guild";
            return string.Concat($"{guild} DKP {_host.Now().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx".Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        }
    }

    /// <summary>The members with a balance of their own, as "Name, DKP" lines for a spreadsheet.</summary>
    [RelayCommand]
    private void CopyBalances()
    {
        if (_state is { Members: { } members, Settings: { } settings })
        {
            List<DkpMember> rows = members.Where(m => m.State != "left" && (!settings.Share || m.Main.Length == 0)).OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
            _host.Copy("Name\tDKP\r\n" + string.Concat(rows.Select(m => $"{m.Name}\t{m.Dkp.ToString("0.##", CultureInfo.CurrentCulture)}\r\n")));
            Tell($"Copied the DKP of {rows.Count} members.", false);
        }
    }

    /// <summary>Saves the members, the whole history, ticks, items won and (for the guild leader) the settings.</summary>
    public Task ExportAsync(string path) => Work = Try(async client =>
    {
        if (SelectedGuild?.Guild is not { } guild || !IsActive)
        {
            return;
        }

        Tell("Reading the guild's history…", false);
        await ReadStateAsync(client, guild);
        if (_state is not { Members: not null } state || SelectedGuild?.Guild != guild)
        {
            return;
        }

        var log = new List<DkpLogLine>();
        for (bool more = true; more;)
        {
            JsonElement page = await client.GetAsync(guild.Id + "/log" + (log.Count > 0 ? "?before=" + log[^1].Id.ToString(CultureInfo.InvariantCulture) : string.Empty), Caller(guild));
            List<DkpLogLine> rows = page.GetProperty("rows").Deserialize<List<DkpLogLine>>()!;
            log.AddRange(rows);
            more = rows.Count > 0 && page.GetProperty("more").GetBoolean();
        }

        var changes = new List<DkpChange>();
        for (bool more = true; more;)
        {
            JsonElement page = await client.GetAsync(guild.Id + "/changes" + (changes.Count > 0 ? $"?name={Uri.EscapeDataString(changes[^1].Name)}&after={changes[^1].Id.ToString(CultureInfo.InvariantCulture)}" : string.Empty), Caller(guild));
            List<DkpChange> rows = page.GetProperty("rows").Deserialize<List<DkpChange>>()!;
            changes.AddRange(rows);
            more = rows.Count > 0 && page.GetProperty("more").GetBoolean();
        }

        List<WorkbookSheet> sheets = ExportSheets(state, log, changes, IsLeader);
        try
        {
            await Task.Run(() =>
            {
                using var made = new MemoryStream();
                Workbook.Write(made, sheets);
                File.WriteAllBytes(path, made.ToArray());
            });
            Tell($"Saved {Path.GetFileName(path)}.", false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Tell($"The file could not be saved. If it is open in Excel, close it first. ({ex.Message})", true);
        }
    });

    private static List<WorkbookSheet> ExportSheets(DkpState state, List<DkpLogLine> log, List<DkpChange> changes, bool withSettings)
    {
        DkpSettings settings = state.Settings!;
        static DateTime At(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime;
        static object? Some(double change) => change == 0 ? null : change;
        static string YesNo(bool yes) => yes ? "Yes" : "No";
        static IReadOnlyList<object?> Row(params object?[] cells) => cells;
        HashSet<long> deleted = log.Where(l => l.Kind == "delete").Select(l => l.At).ToHashSet();
        var sheets = new List<WorkbookSheet>
        {
            new("Members", new[] { "Name", "DKP", "Main", "Class", "Level", "Rank", "Public Note", "Earns DKP", "30 Days %", "90 Days %", "Joined", "In Last Dump" },
                state.Members!.Where(m => m.State != "left").OrderBy(m => m.Main.Length > 0 ? m.Main : m.Name, StringComparer.Ordinal).ThenBy(m => m.Main.Length > 0).ThenBy(m => m.Name, StringComparer.Ordinal)
                    .Select(m => Row(m.Name, settings.Share && m.Main.Length > 0 ? null : m.Dkp, m.Main, m.Class, m.Level, m.Rank, m.Note, YesNo(m.Earns), m.Percent30, m.Percent90, YesNo(m.Joined), YesNo(m.State == "here"))).ToList()),
            new("History", new[] { "When", "Who", "DKP", "What", "By", "Characters" },
                log.Select(l => Row(At(l.Time), l.Name, Some(l.Change), LogRow(l).What, l.By, l.Kind == "bids" ? string.Join(", ", l.Names) : TickNames(l.Names, l.Idle))).ToList()),
            new("Player History", new[] { "Name", "When", "DKP", "Reason", "By" },
                changes.Select(c => Row(c.Name, At(c.Time), c.Change, c.Reason + (c.Undone ? " (undone)" : string.Empty), c.By)).ToList()),
            new("Ticks", new[] { "When", "DKP", "In Raid", "By", "Deleted", "Characters" },
                log.Where(l => l.Kind == "award").Select(l => Row(At(l.At), l.Change, l.Names.Count, l.By, deleted.Contains(l.At) ? "Yes" : string.Empty, TickNames(l.Names, l.Idle))).ToList()),
            new("Items Won", new[] { "When", "Item", "Winner", "DKP", "By", "Undone" },
                changes.Where(c => c.Kind == "item").OrderByDescending(c => c.Time).Select(c => Row(At(c.Time), c.Item, c.Name, -c.Change, c.By, c.Undone ? "Yes" : string.Empty)).ToList()),
        };
        if (withSettings)
        {
            var rows = new List<IReadOnlyList<object?>>
            {
                Row("Alts share their main's DKP", YesNo(settings.Share)),
                Row("Minutes until the next tick reminder", settings.Interval),
                Row("Usual bid time", TimeText(settings.BidSeconds > 0 ? settings.BidSeconds : 120)),
            };
            rows.AddRange(settings.Values.Select(v => Row(Core.Maps.ZoneDirectory.ExpansionName(v.Expansion), v.Dkp, v.Minimum, v.From > 0 ? At(v.From) : null)));
            rows.AddRange(settings.Ranks.OrderBy(r => RoleOrder(r.Value)).ThenBy(r => r.Key, StringComparer.Ordinal).Select(r => Row("Rank: " + r.Key, r.Key == settings.LeaderRank ? "Guild leader's rank" : RoleLabel(r.Value))));
            sheets.Add(new("Settings", new[] { "Setting", "Value (DKP per tick)", "Minimum Bid", "Starts" }, rows));
        }

        return sheets;
    }
}
