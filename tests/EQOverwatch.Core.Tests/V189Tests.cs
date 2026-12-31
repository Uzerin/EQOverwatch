using EQOverwatch.Core.Chat;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Pipeline;
using EQOverwatch.Core.Phone;
using EQOverwatch.Core.Roster;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V189Tests
{
    private static readonly DateTime T0 = new(2026, 12, 4, 21, 0, 0, DateTimeKind.Utc);

    private static ChatLine Raid(string character, double seconds, string speaker, string text, bool you = false) =>
        new(T0.AddSeconds(seconds), character, ChatChannel.Raid, string.Empty, speaker, text, you);

    [Fact]
    public void The_same_message_seen_by_six_characters_is_one_row()
    {
        var all = new List<ChatLine>();
        foreach (string c in new[] { "Stackprime", "Plethora", "Myriad", "Ream", "Healbot", "Charmer" })
        {
            all.Add(Raid(c, 0.5, "Grumpie", "111 Complete Heal inc"));
        }

        all.Add(Raid("Stackprime", 1, "Stackprime", "ready", you: true));
        all.Add(Raid("Plethora", 1, "Stackprime", "ready"));
        all.Add(Raid("Plethora", 10, "Grumpie", "111 Complete Heal inc")); // said again later: its own row
        all.Add(new ChatLine(T0.AddSeconds(11), "Plethora", ChatChannel.Tell, "Grumpie", "Grumpie", "hi", false));
        all.Add(new ChatLine(T0.AddSeconds(11), "Myriad", ChatChannel.Tell, "Grumpie", "Grumpie", "hi", false));
        all.Add(new ChatLine(T0.AddSeconds(12), "Plethora", ChatChannel.Channel, "General:1", "Bob", "wts", false));
        all.Add(new ChatLine(T0.AddSeconds(12), "Myriad", ChatChannel.Channel, "General:3", "Bob", "wts", false));

        IReadOnlyList<MergedChatLine> rows = ChatMerge.NewestFirst(all);
        Assert.Equal(6, rows.Count);
        Assert.Equal("wts", rows[0].Line.Text);
        Assert.Equal(2, rows[0].SeenBy.Count);
        Assert.Equal(ChatChannel.Tell, rows[1].Line.Channel);
        Assert.Equal(ChatChannel.Tell, rows[2].Line.Channel);
        Assert.Single(rows[3].SeenBy);
        MergedChatLine ready = rows[4];
        Assert.True(ready.IsYou);
        Assert.Equal(2, ready.SeenBy.Count);
        MergedChatLine ch = rows[5];
        Assert.Equal(6, ch.SeenBy.Count);
        Assert.Equal("Charmer, Healbot +4", ch.SeenText);
    }

    [Fact]
    public void Levels_only_go_down_after_a_lost_level_line()
    {
        var roster = new PlayerRoster();
        ITriggerLineSink sink = roster;
        sink.OnLine("Plethora", "frostreaver", "[60 Warder (Ranger)] Plethora (Half Elf) <No Guks Given> ZONE: Vex Thal (vexthal)  ", T0);
        sink.OnLine("Plethora", "frostreaver", "You have gained a level! Welcome to level 15!", T0); // an old ding read again
        Assert.Equal(60, roster.GetLevel("Plethora", "frostreaver"));
        sink.OnLine("Jannder", "frostreaver", "[15 Ranger] Plethora (Half Elf) <No Guks Given>", T0); // another character's /who
        Assert.Equal(60, roster.GetLevel("Plethora", "frostreaver"));
        Assert.Equal("Ranger", roster.GetClass("Plethora", "frostreaver"));

        sink.OnLine("Plethora", "frostreaver", "You LOST a level! You are now level 59!", T0);
        Assert.Equal(59, roster.GetLevel("Plethora", "frostreaver"));
        sink.OnLine("Plethora", "frostreaver", "You have gained a level! Welcome to level 60!", T0);
        Assert.Equal(60, roster.GetLevel("Plethora", "frostreaver"));
        Assert.False(RosterLineParser.TryParseLevelLoss("You LOST a level!", out _));
        sink.OnLine("Plethora", "frostreaver", "[15 Ranger] Plethora (Half Elf) <No Guks Given>", T0); // its own live /who shows the level now
        Assert.Equal(15, roster.GetLevel("Plethora", "frostreaver"));
    }

    [Fact]
    public async Task A_phone_with_the_key_counts_as_connected()
    {
        int connected = 0;
        using var server = new PhoneViewServer((_, _) => Task.FromResult<object?>(new { }));
        server.Connected += () => connected++;
        server.Start(0, "key1");
        await server.RespondAsync("/?k=wrong");
        Assert.Equal(0, connected);
        await server.RespondAsync("/api/live?k=key1");
        Assert.Equal(1, connected);
    }
}
