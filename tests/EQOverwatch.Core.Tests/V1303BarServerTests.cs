using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Services;
using EQOverwatch.Core.Spells;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>Buff, song and debuff bars of characters who share a name on two servers.</summary>
public sealed class V1303BarServerTests : IDisposable
{
    private const string Wolf = "You feel quick as a wolf.";
    private const string Camp = "It will take you about 30 seconds to prepare your camp.";
    private static readonly DateTime T0 = new(2026, 12, 23, 18, 0, 0, DateTimeKind.Utc);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqc-" + Guid.NewGuid().ToString("N"));
    private readonly TriggerEngineService _engine = new();
    private readonly TimerPauseService _pause;
    private readonly SpellDatabaseService _spells = new();
    private readonly BuffTrackerService _buffs;

    public V1303BarServerTests()
    {
        Directory.CreateDirectory(_dir);
        _pause = new TimerPauseService(_engine);
        _spells.Load(BuffTrackerServiceTests.WriteSpellFile(Path.Combine(_dir, "spells_us.txt")));
        _buffs = new BuffTrackerService(_spells, _engine);
        _buffs.SetTrackedSpells(new[] { 100 });
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void Line(string server, string text, DateTime at)
    {
        _pause.OnLine("Alba", server, text, at);
        _buffs.OnLine("Alba", server, text, at);
    }

    private ActiveTimerSnapshot On(string server) => Assert.Single(_engine.Snapshot.Timers, t => t.Server == server);

    [Fact]
    public void A_buff_on_one_server_stays_stopped_while_the_same_name_plays_on_another()
    {
        Line("north", Wolf, T0);
        Line("north", Camp, T0.AddSeconds(10));
        _pause.Tick(T0.AddSeconds(50));
        Line("south", "Welcome to EverQuest!", T0.AddSeconds(100));

        Assert.True(On("north").Hidden);
        Assert.Equal(TimerClockState.LoggedOut, _pause.StateOf("Alba", "north"));
        Assert.Equal(TimerClockState.Running, _pause.StateOf("Alba", "south"));

        Line("south", Wolf, T0.AddSeconds(110));
        Assert.Equal("south", Assert.Single(_engine.Snapshot.GetActive(T0.AddSeconds(111))).Server);

        Line("south", "Your speed returns to normal.", T0.AddSeconds(120)); // fades there only
        Assert.True(On("north").Hidden);
        Assert.Single(_engine.Snapshot.Timers);

        Line("south", "You have been slain by a frost giant!", T0.AddSeconds(130));
        Line("north", "Welcome to EverQuest!", T0.AddSeconds(200));
        Assert.Equal("north", Assert.Single(_engine.Snapshot.GetActive(T0.AddSeconds(201))).Server);
    }

    [Fact]
    public void The_server_is_saved_with_the_bars_and_the_characters()
    {
        string file = Path.Combine(_dir, "bufftimers.json");
        _pause.SetStoragePath(file);
        Line("north", Wolf, T0);
        Line("north", Camp, T0.AddSeconds(10));
        _pause.Tick(T0.AddSeconds(50));
        Line("south", Wolf, T0.AddSeconds(60));
        _pause.Save(T0.AddSeconds(70));

        var engine = new TriggerEngineService();
        var pause = new TimerPauseService(engine);
        pause.SetStoragePath(file, T0.AddSeconds(80));
        pause.OnLine("Alba", "south", "Hello", T0.AddSeconds(81));

        Assert.Equal(TimerClockState.LoggedOut, pause.StateOf("Alba", "north"));
        Assert.Equal("south", Assert.Single(engine.Snapshot.GetActive(T0.AddSeconds(82))).Server);
        Assert.True(Assert.Single(engine.Snapshot.Timers, t => t.Server == "north").Hidden);
    }

    [Fact]
    public void Bars_saved_without_a_server_go_to_the_first_one_the_character_is_seen_on()
    {
        string file = Path.Combine(_dir, "bufftimers.json");
        File.WriteAllText(file, """
            {"SavedUtc":"2026-12-23T18:00:00Z","Characters":[{"Name":"Alba","LoggedOut":true,"InSafeZone":false}],
             "Bars":[{"Subject":"Alba","Label":"Alba: Spirit of Wolf","SourceName":"Buffs","DurationSeconds":600,"StartedUtc":"2026-12-23T17:59:00Z","ExpiresUtc":"2026-12-23T18:09:00Z","PausedUtc":"2026-12-23T18:00:00Z","Hidden":true,"Category":0,"Note":""},
                     {"Subject":"Brim","Label":"Brim: Spirit of Wolf","SourceName":"Buffs","DurationSeconds":600,"StartedUtc":"2026-12-23T17:59:00Z","ExpiresUtc":"2026-12-23T18:09:00Z","PausedUtc":null,"Hidden":false,"Category":0,"Note":""}]}
            """);
        _pause.SetStoragePath(file, T0);

        Line("south", "Hello", T0.AddSeconds(5));
        Assert.False(On("south").Hidden);
        Assert.Equal("Brim", On(string.Empty).CharacterName);

        Line("south", Wolf, T0.AddSeconds(10)); // the same bar, not a second one
        _buffs.SetAllowedTargets(new[] { "Brim" });
        Line("south", "Brim looks faster.", T0.AddSeconds(10));
        Assert.Equal(2, _engine.Snapshot.Timers.Count);
        Assert.All(_engine.Snapshot.Timers, t => Assert.Equal("south", t.Server));
    }

    [Fact]
    public async Task An_overlay_shows_a_bar_only_while_someone_plays_on_its_server()
    {
        await using var pipeline = new CompanionPipeline();
        foreach (string server in new[] { "north", "south" })
        {
            string path = Path.Combine(_dir, $"eqlog_Alba_{server}.txt");
            File.WriteAllText(path, string.Empty);
            pipeline.Logs.AddFile(path);
        }

        pipeline.Activity.OnLogLine("Alba", "south", T0);

        Assert.True(pipeline.IsBarShown("Alba", "south", T0.AddSeconds(5)));
        Assert.False(pipeline.IsBarShown("Alba", "north", T0.AddSeconds(5)));
        Assert.True(pipeline.IsBarShown("Brim", "south", T0.AddSeconds(5)));  // someone else, seen there
        Assert.False(pipeline.IsBarShown("Brim", "north", T0.AddSeconds(5)));
        Assert.True(pipeline.IsBarShown("Alba", string.Empty, T0.AddSeconds(5))); // no server known: as before
    }

    [Fact]
    public void Songs_are_kept_apart_too()
    {
        var songs = new SongTrackerService(_spells, _engine) { ShowAllBards = true };
        songs.OnLine("Alba", "north", "You begin singing Selo's Accelerando.", T0);
        songs.OnLine("Alba", "south", "You begin singing Selo's Accelerando.", T0.AddSeconds(5));
        songs.OnLine("Alba", "north", "Trick begins singing Selo's Accelerando.", T0);
        songs.OnLine("Alba", "south", "Trick begins singing Selo's Accelerando.", T0);

        Assert.Equal(2, _engine.Snapshot.Timers.Count(t => t.Server == "north"));
        Assert.Equal(2, _engine.Snapshot.Timers.Count(t => t.Server == "south"));
    }
}
