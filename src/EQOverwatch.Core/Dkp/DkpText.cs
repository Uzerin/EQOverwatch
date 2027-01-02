using System.Globalization;
using EQOverwatch.Core.Attendance;
using EQOverwatch.Core.Maps;
using EQOverwatch.Core.Tlp;

namespace EQOverwatch.Core.Dkp;

/// <summary>Reading pasted balances, and what ticks start out worth.</summary>
public static class DkpText
{
    /// <summary>
    /// Name and DKP lines, pasted from a spreadsheet or a CSV file ("Name,Class,DKP"). With a header naming a DKP, balance or current column
    /// that one is used; otherwise the last number of each line. Lines without a name and a number are left out.
    /// </summary>
    public static List<(string Name, double Dkp)> ParseBalances(string text)
    {
        var rows = new List<(string, double)>();
        int nameColumn = -1, dkpColumn = -1;
        foreach (string line in text.Split('\n'))
        {
            List<string> cells = Cells(line.Trim('\r', ' ', '\uFEFF'));
            if (rows.Count == 0 && dkpColumn < 0 && !cells.Any(c => Number(c) is not null))
            {
                nameColumn = cells.FindIndex(c => c.ToLowerInvariant() is "name" or "player" or "character" or "character name" or "member");
                dkpColumn = cells.FindIndex(c => c.ToLowerInvariant() is "dkp" or "current dkp" or "balance" or "current" or "current balance" or "points");
                continue;
            }

            int n = nameColumn >= 0 && nameColumn < cells.Count ? nameColumn : cells.FindIndex(c => c.Length >= 3 && c.All(char.IsAsciiLetter));
            int d = dkpColumn >= 0 && dkpColumn < cells.Count ? dkpColumn : cells.FindLastIndex(c => Number(c) is not null);
            if (n >= 0 && d >= 0 && cells[n].Length > 0 && Number(cells[d]) is { } dkp)
            {
                rows.Add((cells[n], dkp));
            }
        }

        return rows;
    }

    private static double? Number(string cell) =>
        double.TryParse(cell, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out double v) ? v : null;

    private static List<string> Cells(string line)
    {
        if (!line.Contains('"'))
        {
            char separator = line.Contains('\t') ? '\t' : line.Contains(',') ? ',' : line.Contains(';') ? ';' : ' ';
            return line.Split(separator, StringSplitOptions.TrimEntries | (separator == ' ' ? StringSplitOptions.RemoveEmptyEntries : StringSplitOptions.None)).ToList();
        }

        var cells = new List<string>();
        var cell = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (char c in line)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted && c is ',' or '\t' && !quoted)
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        cells.Add(cell.ToString().Trim());
        return cells;
    }

    /// <summary>
    /// The server's expansions with their start and a value going up by 1 each (Classic 1, Kunark 2, ...). A server without a schedule has every
    /// expansion open: one value from the beginning.
    /// </summary>
    public static List<DkpValue> DefaultValues(string server, DateOnly today)
    {
        int newest = ZoneDirectory.ExpansionNames.Count;
        if (TlpServers.Find(server) is not { } tlp || tlp.Unlocks.Count == 0)
        {
            return new List<DkpValue> { new(newest, 0, 1) };
        }

        var open = tlp.Open(today).ToHashSet();
        var values = new List<DkpValue>();
        DateOnly last = tlp.Launch;
        foreach (TlpUnlock unlock in tlp.Unlocks)
        {
            DateOnly? date = unlock.Date ?? (open.Contains(unlock) ? last : null);
            if (date is not { } day)
            {
                continue; // not announced: the leader sets its date once it is
            }

            last = day;
            long from = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)).ToUnixTimeSeconds();
            foreach (int expansion in unlock.Expansions.Where(x => x >= 1 && values.All(v => v.Expansion != x)))
            {
                values.Add(new DkpValue(expansion, Math.Max(0, from), expansion));
            }
        }

        return values;
    }

    /// <summary>
    /// The guild's tick values with the expansions Overwatch learned about since, each worth one more than the one before it; null when there are none.
    /// On a server without a schedule a new expansion starts now.
    /// </summary>
    public static List<DkpValue>? WithNewExpansions(IReadOnlyList<DkpValue> values, string server, DateTime now)
    {
        int newest = values.Select(v => v.Expansion).DefaultIfEmpty(0).Max();
        List<DkpValue> more = DefaultValues(server, DateOnly.FromDateTime(now)).Where(v => v.Expansion > newest).OrderBy(v => v.Expansion).ToList();
        if (values.Count == 0 || more.Count == 0)
        {
            return null;
        }

        double worth = values.OrderBy(v => v.From).ThenBy(v => v.Expansion).LastOrDefault(v => v.Dkp is not null)?.Dkp ?? 0;
        return values.Concat(more.Select(v => new DkpValue(v.Expansion, v.From > 0 ? v.From : new DateTimeOffset(now.Date).ToUnixTimeSeconds(), ++worth))).ToList();
    }

    /// <summary>A guild dump's member as the service takes it.</summary>
    public static object ToSend(GuildDumpRow m) => new { n = m.Member.Name, l = m.Member.Level, c = m.Member.Class, r = m.Member.Rank, a = m.Member.IsAlt ? 1 : 0, o = m.Note, z = m.Online };

    /// <summary>A guild dump with the notes and who is online (the zone column is filled only for them).</summary>
    public static List<GuildDumpRow> ReadGuildDump(IEnumerable<string> lines)
    {
        var rows = new List<GuildDumpRow>();
        foreach (string line in lines)
        {
            if (GuildRoster.Parse(new[] { line }) is [GuildMember member])
            {
                string[] c = line.Split('\t');
                rows.Add(new GuildDumpRow(member, c.Length > 7 ? c[7].Trim() : string.Empty, c.Length > 6 && c[6].Trim().Length > 0));
            }
        }

        return rows;
    }
}

/// <summary>A line of a guild dump with its public note.</summary>
public sealed record GuildDumpRow(GuildMember Member, string Note, bool Online);
