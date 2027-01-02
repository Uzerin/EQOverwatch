using EQOverwatch.Core.Dkp;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class DkpTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("eqo-dkp").FullName;
    private static readonly DateTime Taken = new(2026, 12, 30, 20, 0, 5);
    private const string Name = "RaidRoster_vaniki-20261230-200005.txt";

    public void Dispose() => Directory.Delete(_dir, true);

    private (string Dump, string Log) Files(string body = "1\tTestraider\t60\tBard\t\n", DateTime? changed = null, string stamp = "Wed Dec 30 20:00:05 2026", string file = Name)
    {
        string dump = Path.Combine(_dir, Name), log = Path.Combine(_dir, "eqlog_Testraider_vaniki.txt");
        File.WriteAllText(dump, body);
        File.SetLastWriteTime(dump, changed ?? Taken.AddMilliseconds(700));
        File.WriteAllText(log, $"[Wed Dec 30 19:59:00 2026] You say, 'hi'\r\n[{stamp}] Outputfile Complete: {file}\r\n[Wed Dec 30 20:01:00 2026] You say, 'hi'\r\n");
        return (dump, log);
    }

    private static string? Check((string Dump, string Log) f) => DumpCheck.Problem(f.Dump, Taken, DumpCheck.LoggedAt(new[] { f.Log }, Name));

    [Fact]
    public void A_dump_as_the_game_wrote_it_is_used() => Assert.Null(Check(Files()));

    [Fact]
    public void An_edited_an_empty_and_an_unlogged_dump_are_refused()
    {
        Assert.Contains("changed after", Check(Files(changed: Taken.AddMinutes(4))));
        Assert.Contains("changed after", Check(Files(stamp: "Wed Dec 30 20:05:05 2026")));
        Assert.Contains("empty", Check(Files(body: string.Empty)));
        Assert.Contains("No log", Check(Files(file: Name + ".bak")));
        Assert.Contains("gone", DumpCheck.Problem(Path.Combine(_dir, "nothing.txt"), Taken, Taken));
    }

    [Fact]
    public void Someone_saying_the_line_in_chat_does_not_count()
    {
        (string dump, string log) = Files(file: "other.txt");
        File.AppendAllText(log, $"[Wed Dec 30 20:00:05 2026] Testraider says, '[Wed Dec 30 20:00:05 2026] Outputfile Complete: {Name}'\r\n");
        Assert.Null(DumpCheck.LoggedAt(new[] { log }, Name));
        Assert.NotNull(Check((dump, log)));
    }

    [Theory]
    [InlineData("Testone 12\nTesttwo 3.5", "Testone=12 Testtwo=3.5")]
    [InlineData("Name,Class,DKP,Earned\r\nTestone,Bard,12,900\r\nTesttwo,Monk,-4,10\r\n", "Testone=12 Testtwo=-4")]
    [InlineData("Testone\tBard\t1,250", "Testone=1250")]
    [InlineData("\"Testone\",\"1,250\"\nnothing here", "Testone=1250")]
    public void Balances_are_read_from_pasted_text_and_csv(string text, string expected) =>
        Assert.Equal(expected, string.Join(" ", DkpText.ParseBalances(text).Select(r => FormattableString.Invariant($"{r.Name}={r.Dkp}"))));

    [Fact]
    public void Ticks_start_at_one_and_go_up_by_one_per_expansion()
    {
        var values = DkpText.DefaultValues("frostreaver", new DateOnly(2027, 1, 1));
        Assert.Equal(1, values[0].Dkp);
        Assert.Equal(2, values[1].Dkp);
        Assert.True(values.Zip(values.Skip(1)).All(p => p.First.From <= p.Second.From));
    }

    [Fact]
    public void Each_guild_key_is_random_and_long_enough()
    {
        string a = HttpDkpClient.NewKey(), b = HttpDkpClient.NewKey();
        Assert.NotEqual(a, b);
        Assert.InRange(a.Length, 32, 64);
    }
}
