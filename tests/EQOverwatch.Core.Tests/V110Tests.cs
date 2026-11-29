using EQOverwatch.Core.Drops;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class V110Tests
{
    private static readonly (string, bool)[] Mobs =
    {
        ("Quillwick", false),          // a player a /who showed
        ("Gobaner", false),            // a pet
        ("Lord Seru", false),          // more than one word: a mob
        ("Grumble", true),             // dropped something: a mob
        ("Ventani", false),            // a known spawn seen doing damage: a charmed mob
        ("Unseen", false),             // nothing known about it
    };

    [Fact]
    public void Players_and_pets_are_found_among_killed_mobs_but_charmed_and_real_mobs_are_not()
    {
        IReadOnlyList<string> found = NotMobs.Find(Mobs,
            isPlayer: n => n == "Quillwick" || n == "Grumble",
            isPetOrAttacker: n => n is "Gobaner" or "Ventani" or "Lord Seru",
            isSpawn: n => n == "Ventani");

        Assert.Equal(new[] { "Quillwick", "Gobaner" }, found);
    }

    [Fact]
    public void Names_are_sent_as_lower_case_sha256()
    {
        Assert.Equal("1dd5c9fb5e8f7f6fd5e1b04b2fbb0f3d7a9e2d5f1c7b6d9c8b7f3e2a1d0c9b8a".Length, NotMobs.Hash("Gobaner").Length);
        Assert.Equal(NotMobs.Hash("gobaner"), NotMobs.Hash(" Gobaner "));
        Assert.Matches("^[0-9a-f]{64}$", NotMobs.Hash("Gobaner"));
    }
}
