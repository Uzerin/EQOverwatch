using System.Text.RegularExpressions;
using EQOverwatch.Core.Phone;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class PhoneViewScriptTests
{
    [Fact]
    public void Each_page_of_the_phone_view_is_separated_by_a_comma()
    {
        // The pages are methods of one object: a missing comma before the next one stops the whole script, and the phone shows nothing.
        string[] lines = PhoneViewPage.Html.Split('\n');
        for (int i = 1; i < lines.Length; i++)
        {
            if (Regex.IsMatch(lines[i], @"^async [a-z]+\(\)\{") )
            {
                string before = lines[i - 1].TrimEnd();
                Assert.True(before.EndsWith(",", StringComparison.Ordinal) || before.EndsWith("{", StringComparison.Ordinal),
                    $"No comma before line {i + 1}: {lines[i][..Math.Min(30, lines[i].Length)]}");
            }
        }
    }
}
