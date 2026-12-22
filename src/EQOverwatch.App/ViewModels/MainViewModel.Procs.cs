using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EQOverwatch.Core.Models;

namespace EQOverwatch.App.ViewModels;

/// <summary>One line of the Procs tab: a player (bold, with their totals) or one of that player's procs beneath.</summary>
public sealed record ProcDisplayRow(bool IsPlayer, string Name, string Kind, int Count, string PerMinute, string Total, string Biggest, bool IsHeal);

public sealed partial class MainViewModel
{
    private ValueList<ProcSnapshot>? _procsShown;
    private double _procsSeconds = -1;

    [ObservableProperty]
    private IReadOnlyList<ProcDisplayRow> _procRows = Array.Empty<ProcDisplayRow>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoProcs))]
    private bool _hasProcs;

    /// <summary>The Procs tab's "No procs were seen in this fight." line.</summary>
    public bool NoProcs => !HasProcs && !HasProcsNote;

    /// <summary>Melee shorter than this counts the whole fight instead, so a player's single swing doesn't make a huge rate.</summary>
    private const double MinMeleeSeconds = 6.0;

    /// <summary>Rebuilds the Procs tab for the selected fight when its procs changed.</summary>
    private void UpdateProcs(EncounterSnapshot? encounter)
    {
        ValueList<ProcSnapshot> procs = encounter?.Procs ?? EncounterSnapshot.NoProcs;
        double fightSeconds = Math.Max(1.0, encounter?.DurationSeconds ?? 1.0);
        if (_procsShown is not null && _procsShown.Equals(procs) && _procsSeconds == fightSeconds)
        {
            return;
        }

        _procsShown = procs;
        _procsSeconds = fightSeconds;
        ProcRows = BuildProcRows(procs, fightSeconds);
        HasProcs = ProcRows.Count > 0;
    }

    /// <summary>Each player (most procs first) with their procs beneath; per minute is per minute of that player's melee.</summary>
    public static IReadOnlyList<ProcDisplayRow> BuildProcRows(IReadOnlyList<ProcSnapshot> procs, double fightSeconds)
    {
        var rows = new List<ProcDisplayRow>();
        foreach (IGrouping<string, ProcSnapshot> player in procs.GroupBy(p => p.Player, StringComparer.Ordinal)
                     .OrderByDescending(g => g.Sum(p => p.Count)).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            double melee = player.First().MeleeSeconds;
            double minutes = (melee >= MinMeleeSeconds ? melee : Math.Max(1.0, fightSeconds)) / 60.0;
            int count = player.Sum(p => p.Count);
            rows.Add(new ProcDisplayRow(true, player.Key, string.Empty, count, Rate(count / minutes), string.Empty, string.Empty, false));
            foreach (ProcSnapshot proc in player.OrderByDescending(p => p.Count).ThenBy(p => p.Spell, StringComparer.Ordinal))
            {
                rows.Add(new ProcDisplayRow(false, "     " + proc.Spell, proc.IsHeal ? "Heal" : "Damage", proc.Count, Rate(proc.Count / minutes),
                    proc.Total.ToString("N0", CultureInfo.CurrentCulture), proc.Biggest.ToString("N0", CultureInfo.CurrentCulture), proc.IsHeal));
            }
        }

        return rows;
    }

    private static string Rate(double value) => value.ToString("0.0", CultureInfo.CurrentCulture);
}
