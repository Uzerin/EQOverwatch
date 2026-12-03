using EQOverwatch.Core.Attendance;
using EQOverwatch.Core.Roster;
using Xunit;

namespace EQOverwatch.Core.Tests;

public sealed class GuildDumpRosterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "eqo-guilddump-" + Guid.NewGuid().ToString("N"));

    public GuildDumpRosterTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Every_guilds_newest_dump_teaches_class_and_level_not_only_the_servers_newest_file()
    {
        File.WriteAllLines(Path.Combine(_dir, "Frost Knights_frostreaver-20261202-204414.txt"), new[] { "Brakaeth\t60\tCleric\tOfficer\t\t12/02/26\t" });
        File.WriteAllLines(Path.Combine(_dir, "Ember Pact_frostreaver-20261202-204507.txt"), new[] { "Kolur\t58\tWarrior\tMember\t\t12/02/26\t" });
        var roster = new PlayerRoster();

        DumpRosterImport.Learn(roster, _dir, Array.Empty<RaidAttendance>());

        Assert.Equal(("Cleric", 60), (roster.GetClass("Brakaeth", "frostreaver"), roster.GetLevel("Brakaeth", "frostreaver"))); // the older file
        Assert.Equal(("Warrior", 58), (roster.GetClass("Kolur", "frostreaver"), roster.GetLevel("Kolur", "frostreaver")));
    }
}
