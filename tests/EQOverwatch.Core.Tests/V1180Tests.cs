using EQOverwatch.Core.Updates;
using Xunit;

namespace EQOverwatch.Core.Tests;

/// <summary>1.18.0: the What's New window's changelog sections.</summary>
public class V1180Tests
{
    private const string Readme = """
        # EQ Overwatch
        ### 9.9.9
        - not the changelog

        ## Changelog

        ### 1.18.0
        - What's New window

        ### 1.17.3
        - Class fix in the ranking

        ### 1.17.2
        - Hourly sync
        - Second line

        ### 1.16.x
        - Drop Table prices

        ### 1.15.x
        - Help window

        ## License
        - not a note
        """;

    private static string Labels(IEnumerable<ReleaseNote> notes) => string.Join(",", notes.Select(n => n.Label));

    private static Version V(string v) => Version.Parse(v);

    [Fact]
    public void The_changelog_is_read_into_sections()
    {
        IReadOnlyList<ReleaseNote> notes = ReleaseNotes.Parse(Readme);
        Assert.Equal("1.18.0,1.17.3,1.17.2,1.16.x,1.15.x", Labels(notes));
        Assert.Equal(new[] { "Hourly sync", "Second line" }, notes[2].Lines);
        Assert.True(notes[3].IsFolded);
    }

    [Theory]
    [InlineData("1.17.2", "1.18.0", "1.18.0,1.17.3")]
    [InlineData("1.17.3", "1.18.0", "1.18.0")]
    [InlineData("1.16.2", "1.18.0", "1.18.0,1.17.3,1.17.2,1.16.x")]
    [InlineData("1.14.9", "1.17.3", "1.17.3,1.17.2,1.16.x,1.15.x")]
    [InlineData("1.18.0", "1.18.0", "")]
    public void Every_section_between_your_old_version_and_the_new_one(string from, string to, string expected)
    {
        Assert.Equal(expected, Labels(ReleaseNotes.Between(ReleaseNotes.Parse(Readme), V(from), V(to))));
    }

    [Fact]
    public void An_unknown_old_version_shows_this_minor_version_and_the_one_before()
    {
        Assert.Equal("1.18.0,1.17.3,1.17.2", Labels(ReleaseNotes.Between(ReleaseNotes.Parse(Readme), null, V("1.18.0"))));
        Assert.True(ReleaseNotes.TryParseVersion("v1.18.0", out Version v));
        Assert.Equal(V("1.18.0"), v);
        Assert.False(ReleaseNotes.TryParseVersion("soon", out _));
    }
}
