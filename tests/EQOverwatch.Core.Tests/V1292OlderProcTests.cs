using EQOverwatch.Core.History;
using EQOverwatch.Core.Models;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.29.2: procs added to fights saved before the app looked for them.</summary>
public class V1292OlderProcTests
{
    private static EncounterSnapshot Fight() =>
        new(1, "Warlord Pebbletoe", new DateTime(2026, 6, 19, 22, 1, 0), new DateTime(2026, 6, 19, 22, 3, 0), 120, 1000, false,
            Array.Empty<ParticipantSnapshot>())
        { Server = "frostreaver" };

    [Fact]
    public void Procs_added_to_a_summary_come_back_with_its_saved_detail()
    {
        string dir = Path.Combine(Path.GetTempPath(), "eqo-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FightDetailStore(dir);
            EncounterSnapshot summary = store.Offload(Fight())!;
            Assert.False(store.Load(summary)!.ProcsRead);

            var procs = new ValueList<ProcSnapshot>(new[] { new ProcSnapshot("Kaelith", "Injection of Poison", false, 3, 300, 100, 60) });
            EncounterSnapshot full = store.Load(summary with { Procs = procs, ProcsRead = true })!;
            Assert.True(full.ProcsRead);
            Assert.False(full.IsSummary);
            Assert.Equal(procs, full.Procs);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public void Looked_for_procs_is_kept_by_the_saved_fight_list()
    {
        string path = Path.Combine(Path.GetTempPath(), "eqo-" + Guid.NewGuid().ToString("N") + ".gz");
        try
        {
            FightCache.Save(path, new FightCacheData(new[] { Fight(), Fight() with { ProcsRead = true } }, new Dictionary<string, LogMark>(), null));
            FightCacheData data = FightCache.Load(path)!;
            Assert.Equal(new[] { false, true }, data.Fights.Select(f => f.ProcsRead));
            Assert.True(FightCache.Summarize(data.Fights[1]).ProcsRead);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
