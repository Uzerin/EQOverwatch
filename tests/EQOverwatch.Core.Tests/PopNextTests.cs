using EQOverwatch.Core.Progress;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.35.5: everything the seer lists about Planes of Power flags, and what to do next.</summary>
public class PopNextTests
{
    private static readonly DateTime T = new(2027, 2, 5, 20, 0, 0, DateTimeKind.Utc);

    private static PopProgress After(params string[] lines)
    {
        var store = new ProgressStore();
        foreach (string line in lines)
        {
            store.OnLine("Testwar", "testserver", line, T);
        }

        return store.Pop("Testwar", "testserver");
    }

    private static IEnumerable<string> Now(PopProgress p) => PopNext.Todo(p).Where(t => t.Needs.Count == 0).Select(t => t.Step.Id);

    [Theory]
    [InlineData("Now that Grummus has been destroyed, the entrance to the Crypt of Bertoxxulous should open before your might.", "disease-ward disease-grummus decay-ward")]
    [InlineData("As you recall your memory of your battle against the Plaguebringer, an image of the Fuirstel brothers flashes through your mind.", "decay-bertoxxulous")]
    [InlineData("Bertoxxulous has been slain, the curse from Milyk now lifted.", "disease-ward disease-grummus decay-ward decay-bertoxxulous")]
    [InlineData("Saved from certain doom, Milyk and Adler are forever in your debt.", "disease-ward disease-grummus decay-ward decay-bertoxxulous decay-elder")]
    [InlineData("Thelin being tormented by the imagery of Terris-Thule needs assistance escaping from the Plane of Nightmares.", "nightmare-adroha")]
    [InlineData("Tylis is being tortured by Saryrn.  The only way for him to get away from his misery is to escape from the Plane of Torment.", "torment-go")]
    [InlineData("Mithaniel has been bested.  An aura surrounds the mystical symbols that have appeared on your arm.", "honor-trydan honor-rhaliq honor-alekson honor-marr")]
    [InlineData("The information obtained from Karana is written in a language that you cannot comprehend.", "storms-askr bastion-karana")]
    [InlineData("Vallon Fell before you with great ease, you seem to remember some strange pouches", "tactics-vallon")]
    [InlineData("Besting the Burning Prince proves your might, but you still must prove your warrior's spirit.", "solusek-miak solusek-xuzl solusek-arlyxir solusek-jiva solusek-rizlona solusek-dresolik solusek-ro")]
    public void A_line_of_the_seer_proves_its_steps(string line, string steps)
    {
        Assert.True(ProgressStore.Wanted(line));
        PopProgress p = After(line);
        Assert.Equal(steps.Split(' ').Order(), p.Steps.Keys.Order());
        Assert.Equal(T, p.SeerAt);
    }

    [Fact]
    public void The_history_proves_karana_marr_and_maelin()
    {
        PopProgress p = After("The History translated for you reveals the fate of Zebuxoruk.  Trapped in the Plane of Time you must gain the power of the elements to gain entrance.");
        Assert.All(new[] { "storms-askr", "bastion-karana", "honor-marr", "honor-trydan", "knowledge-maelin" }, s => Assert.True(p.IsDone(s)));
        Assert.False(p.IsDone("torment-saryrn"));
    }

    [Fact]
    public void Nitrams_words_tick_the_factory_items_but_not_the_kill()
    {
        PopProgress p = After("You remember Nitram's words - 'three small turns to the right on the bottommost rivet should open the door'.");
        Assert.Empty(p.Steps);
        Assert.Equal(4, p.Lines.Count); // three items and the hand-in
    }

    [Fact]
    public void Lines_of_others_and_of_fights_prove_nothing()
    {
        Assert.Empty(After("Vallon Zek hits YOU for 500 points of damage.", "Testmonk says, 'Mithaniel has been bested.'", "You have entered The Plane of Knowledge.").Steps);
        Assert.Null(After("You have entered The Plane of Knowledge.").SeerAt);
    }

    [Fact]
    public void A_new_character_starts_with_what_needs_nothing()
    {
        PopProgress p = After();
        Assert.Equal(new[] { "disease-ward", "justice-info", "innovation-test", "nightmare-adroha", "solusek-miak" }, Now(p));
        Assert.Equal(new[] { "Adler's ward" }, PopNext.Todo(p).Single(t => t.Step.Id == "disease-grummus").Needs);
        Assert.Equal(new[] { 16, 20, 24, 33 }, PopNext.Access(p).Select(a => a.Missing.Count));
    }

    [Fact]
    public void Steps_open_as_others_are_done()
    {
        PopProgress p = After("Saved from certain doom, Milyk and Adler are forever in your debt.", "Saved from a world of eternal nightmares, Thelin is forever in your debt.");
        Assert.Contains("torment-go", Now(p));
        Assert.DoesNotContain(PopNext.Todo(p), t => t.Step.Id == "decay-carprin"); // what lies behind it is done
        Assert.Equal(new[] { "Keeper of Sorrows" }, PopNext.Todo(p).Single(t => t.Step.Id == "torment-saryrn").Needs);
    }

    [Fact]
    public void The_seer_says_when_a_place_is_open()
    {
        PopProgress p = After("Learning of Zebuxoruk's fate, the only way to save him is gather materials that will allow you to power up the machine");
        Assert.Equal(new[] { true, true, false, false }, PopNext.Access(p).Select(a => a.Missing.Count == 0));
        Assert.Contains("air-xegony", Now(p));
        Assert.DoesNotContain("fire-fennin", Now(p));
        Assert.Equal(new[] { true, true, true, false },
            PopNext.Access(After("Learning of Zebuxoruk's fate, the only way", "The true route to the Plane of Fire is now clear in your mind.")).Select(a => a.Missing.Count == 0));
    }

    [Fact]
    public void Every_step_says_who_it_takes()
    {
        Assert.Equal(PopFlags.Steps.Count, PopNext.Todo(After()).Count);
        Assert.All(PopFlags.Steps, s => Assert.NotEmpty(PopNext.ShortName(s.Id)));
    }
}
