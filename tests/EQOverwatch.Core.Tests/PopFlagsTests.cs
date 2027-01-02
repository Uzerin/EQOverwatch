using EQOverwatch.Core.Progress;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>The Planes of Power checklist, read from log lines.</summary>
public class PopFlagsTests
{
    private const string Flagged = "You've received a character flag!";
    private static readonly DateTime T0 = new(2027, 2, 5, 20, 0, 0, DateTimeKind.Utc);

    private sealed class Play
    {
        public ProgressStore Store { get; } = new();

        public DateTime Now { get; private set; } = T0;

        public PopProgress Pop => Store.Pop("Testwar", "testserver");

        public Play Wait(int seconds)
        {
            Now = Now.AddSeconds(seconds);
            return this;
        }

        public Play Log(params string[] lines)
        {
            foreach (string line in lines)
            {
                Now = Now.AddSeconds(1);
                Store.OnLine("Testwar", "testserver", line, Now);
            }

            return this;
        }

        /// <summary>Says something and the NPC answers.</summary>
        public Play Talk(string npc, params string[] phrases)
        {
            foreach (string phrase in phrases)
            {
                Log($"You say, '{phrase}'", $"{npc} says, 'Something about it.'");
            }

            return this;
        }
    }

    private static IEnumerable<string> Done(PopProgress p) => p.Steps.Keys.OrderBy(k => k, StringComparer.Ordinal);

    private static int LinesDone(PopProgress p, string step, bool talk = true) => PopFlags.Find(step)!.Lines.Count(l => (!talk || l.IsTalk) && p.IsDone(l.Key));

    [Fact]
    public void Every_step_and_line_has_its_own_key()
    {
        Assert.Equal(48, PopFlags.Steps.Count);
        Assert.Equal(48, PopFlags.Steps.Select(s => s.Id).Distinct().Count());
        List<string> keys = PopFlags.Steps.SelectMany(s => s.Lines).Select(l => l.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.All(PopFlags.Steps.SelectMany(s => s.Lines), l => Assert.NotEqual(string.Empty, l.Text));
    }

    [Fact]
    public void A_flag_goes_to_what_was_just_said()
    {
        Play p = new Play().Log("You have entered The Plane of Tranquility.", "You say, 'what ward'", "Adler Fuirstel tells you, 'The ward is carried by the one.'", Flagged,
            "You say, 'tortured by nightmares'", Flagged, "Adroha Jezith tells you, 'It is our belief.'",
            "You have entered The Plane of Justice.", "You say, 'information'", Flagged);
        Assert.Equal(new[] { "disease-ward", "justice-info", "nightmare-adroha" }, Done(p.Pop));
        Assert.Contains("what ward", p.Store.Flags("Testwar", "testserver")[0].Text);
    }

    [Fact]
    public void A_typo_still_counts_when_the_npc_answers()
    {
        Play p = new Play().Log("You have entered The Plane of Justice.", "You say, 'mavuin sent '", Flagged, "The Tribunal tells you, 'You have completed a trial - impressive for mortals.'");
        Assert.Equal(new[] { "justice-mark", "justice-tribunal" }, Done(p.Pop));
    }

    [Theory]
    [InlineData("The Plane of Disease", "disease-grummus")]
    [InlineData("Ruins of Lxanvom", "decay-bertoxxulous")]
    [InlineData("The Lair of Terris-Thule", "nightmare-terris")]
    [InlineData("The Plane of Valor", "valor-aerindar")]
    [InlineData("The Temple of Marr", "honor-marr")]
    [InlineData("Solusek Ro's Tower", "solusek-ro")]
    [InlineData("Doomfire, the Burning Lands", "fire-fennin")]
    [InlineData("The Reef of Coirnav", "water-coirnav")]
    [InlineData("Eryslai, the Kingdom of Wind", "air-xegony")]
    [InlineData("Ragrax, Stronghold of the Twelve", "earth-rathe")]
    public void The_zone_tells_which_planar_projection_it_is(string zone, string step) =>
        Assert.Contains(step, Done(new Play().Log($"You have entered {zone}.", "You say, 'Hail, a planar projection'", Flagged).Pop));

    [Theory]
    [InlineData("Vallon Zek", "tactics-vallon")]
    [InlineData("Tallon Zek", "tactics-tallon")]
    [InlineData("Rallos Zek the Warlord", "tactics-rallos")]
    public void In_Drunder_the_boss_killed_last_tells(string boss, string step) =>
        Assert.Equal(new[] { step }, Done(new Play().Log("You have entered Drunder, Fortress of Zek.", $"{boss} has been slain by Testmonk!", "You say, 'Hail, a planar projection'", Flagged).Pop));

    [Fact]
    public void A_stone_after_a_kill_and_a_flag_before_zoning_count()
    {
        Play p = new Play().Log("You have entered Solusek Ro's Tower.", "Xuzl has been slain by Testmonk!").Wait(120).Log(Flagged)
            .Log("You have entered The Plane of Storms.").Wait(30).Log(Flagged).Wait(12).Log("You have entered Torden, the Bastion of Thunder.");
        Assert.Equal(new[] { "solusek-xuzl", "storms-bastion" }, Done(p.Pop));
    }

    [Fact]
    public void Flags_that_are_no_step_tick_nothing()
    {
        Play p = new Play().Log("You have entered The Plane of Knowledge.", "You say, 'Unlock my memories.'", Flagged,
            "You have entered The Plane of Innovation.", "You say, 'Hail, Nitram Anizok'", "Nitram Anizok tells you, 'Whew that was a close one!'", Flagged, "Testmonk says, 'what ward'").Wait(60).Log(Flagged);
        Assert.Empty(p.Pop.Steps);
        Assert.Equal(3, p.Store.Flags("Testwar", "testserver").Count);
    }

    [Fact]
    public void Elder_Fuirstel_has_two_steps_and_the_seer_lists_older_ones()
    {
        Play p = new Play().Log("You have entered The Plane of Tranquility.", "You say, 'Hail, Elder Fuirstel'", "Elder Fuirstel slowly turns towards you.", Flagged,
            "You say, 'Hail, Elder Fuirstel'", "Elder Fuirstel slowly turns towards you.", Flagged);
        Assert.Equal(new[] { "decay-ward" }, Done(p.Pop));
        p.Log("You say, 'Hail, Elder Fuirstel'", "Elder Fuirstel tells you, 'Welcome back friend.  I must tell you something.'", Flagged, "You have completed all of Honor's Trials.");
        Assert.Equal(new[] { "decay-bertoxxulous", "decay-elder", "decay-ward", "honor-alekson", "honor-rhaliq", "honor-trydan" }, Done(p.Pop));
    }

    [Fact]
    public void Askrs_quest_ticks_line_by_line()
    {
        Play p = new Play().Log("You have entered The Plane of Storms.", "--You have looted a Storm Giant Head from a storm giant's corpse.--", "You offered 1 Storm Giant Head to Askr the Lost.",
            "The drunken stupor that Askr had been in earlier appears to vanish. 'This is the head of a giant.'").Talk("Askr the Lost", "continue", "continue");
        Assert.Equal(3, LinesDone(p.Pop, "storms-askr"));
        p.Log("You have fashioned the items together to create something new: Askr's Sealed Bag of Verity.", "You offered 1 Askr's Sealed Bag of Verity to Askr the Lost.", Flagged);
        Assert.Empty(p.Pop.Steps); // halfway
        p.Talk("Askr the Lost", "bastion fo thunder").Log("You have fashioned the items together to create something new: Esoteric Meld.", "You offered 1 Esoteric Meld to Askr the Lost.", Flagged);
        Assert.Equal(new[] { "storms-askr" }, Done(p.Pop));
    }

    [Fact]
    public void The_Crystalline_Globe_talk_is_followed_in_order()
    {
        const string step = "valor-aerindar";
        PopLine At(int talk) => PopFlags.Find(step)!.Lines.Where(l => l.IsTalk).ElementAt(talk);
        Play p = new Play().Log("You have entered The Plane of Valor.").Talk("Sergeant Johson Popoah", "Hail, Sergeant Johson Popoah", "Hail, Sergeant Johson Popoah", "compound");
        Assert.Equal(3, LinesDone(p.Pop, step));

        p.Talk("Paralin Notion", "Hail, Paralin Notion").Log("You say, 'brave'"); // he may stay silent
        Assert.Equal(5, LinesDone(p.Pop, step));

        p.Log("You say, 'I will help your company'");
        Assert.False(p.Pop.IsDone(At(5).Key));
        Assert.True(p.Pop.Waiting.ContainsKey(At(5).Key));
        p.Log("Testmonk says, 'hi there'").Talk("Paralin Notion", "I will help your company", "squad", "razorfiend", "assistance", "trials", "things");
        Assert.Equal(11, LinesDone(p.Pop, step));
        Assert.Empty(p.Pop.Waiting);

        // The same words belong to the next part only when this one is finished.
        p.Talk("Master Sergeant Aaramis Daryln", "I am here to aid the cause");
        p.Talk("Paralin Notion", "Hail, Paralin Notion", "prove");
        Assert.False(p.Pop.IsDone(At(12).Key));
        p.Talk("Master Sergeant Aaramis Daryln", "Aerin`Dar");
        Assert.True(p.Pop.IsDone(At(12).Key));
        Assert.Equal(15, LinesDone(p.Pop, step));

        p.Log("You offered 1 Planarian Larvae's Heart to Paralin Notion.", "You offered 1 Razorfiend's Heart to Paralin Notion.");
        Assert.False(p.Pop.IsDone(At(15).Key));
        p.Log("You offered 1 Crystalline Spider's Heart to Paralin Notion.");
        Assert.True(p.Pop.IsDone(At(15).Key));

        p.Talk("Master Sergeant Aaramis Daryln", "Hail, Master Sergeant Aaramis Daryln", "glass lair", "Aerin'dar", "company", "mission")
            .Talk("Captain Ryglot Cupperhide", "Hail, Captain Ryglot Cupperhide", "busy", "help", "mission", "war", "willing")
            .Log("You offered 3 Piece of the Crystalline Globe to Captain Ryglot Cupperhide.");
        Assert.Equal(PopFlags.Find(step)!.Lines.Count(l => l.IsTalk) - 1, LinesDone(p.Pop, step)); // only the hail after Aerin`Dar is left
    }

    [Fact]
    public void Each_piece_of_the_globe_is_told_by_its_mob()
    {
        Play p = new Play().Log("You have entered The Plane of Valor.", "--You have looted a Piece of the Crystalline Globe from an undead vassal's corpse.--");
        PopLine only = Assert.Single(PopFlags.Find("valor-aerindar")!.Lines, l => p.Pop.IsDone(l.Key));
        Assert.Equal("undead vassal", only.From);
    }

    [Fact]
    public void Hand_ticks_are_kept_and_the_log_goes_on_from_them()
    {
        string file = Path.Combine(Path.GetTempPath(), "eqc-pop-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var p = new Play();
            p.Store.SetStoragePath(file);
            p.Log("You have entered The Plane of Tranquility.", "You say, 'what ward'", Flagged);
            p.Store.SetPopHand("Testwar", "testserver", "disease-ward", false);
            p.Store.SetPopHand("Testwar", "testserver", "honor-marr", true);
            p.Store.SetPopHand("Testwar", "testserver", "solusek-miak:1", true);
            p.Talk("Miak the Searedsoul", "Plane of Fire.");
            p.Store.Flush();

            var again = new ProgressStore();
            again.SetStoragePath(file);
            PopProgress pop = again.Pop("Testwar", "testserver");
            Assert.False(pop.IsDone("disease-ward"));
            Assert.True(pop.Steps.ContainsKey("disease-ward"));
            Assert.True(pop.IsDone("honor-marr"));
            Assert.Equal(2, LinesDone(pop, "solusek-miak"));
            Assert.Equal("The Plane of Tranquility", pop.Zone);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("Miak the Searedsoul is ahead and to the left.", false)]
    [InlineData("The Tribunal crushes Testwar for 101 points of damage. (Wild Rampage)", false)]
    [InlineData("Testmonk says, 'what ward'", false)]
    [InlineData("Askr the Lost says 'To the south of Grenidor lay Srerendi.'", true)]
    [InlineData("You say, 'what ward'", true)]
    public void Only_the_lines_it_needs_are_read(string line, bool wanted) => Assert.Equal(wanted, PopFlags.Wanted(line));

    [Theory]
    [InlineData("2026-12-21", "12/21/26")]
    [InlineData("2027-01-04", "1/4/27")]
    public void A_weeks_first_day_is_short(string day, string shown) => Assert.Equal(shown, Drops.CommunityWeek.ShortDay(day));
}
