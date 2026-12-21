using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Services;
using Xunit;

namespace EQOverwatch.App.Tests;

public class MainViewModelV1290Tests
{
    [Theory]
    [InlineData(true, 0, "you")]
    [InlineData(true, 3, "you + shared by 3")]
    [InlineData(false, 2, "shared by 2")]
    public void A_recommended_trigger_says_where_it_came_from(bool yours, int sharedBy, string expected)
    {
        var item = new RecommendedTriggerViewModel(new RaidTriggerSuggestion("Boss", "Wail", "begins casting Wail.", 25, 1200, 31, 1, yours, sharedBy));
        Assert.Equal(expected, item.Source);
        Assert.EndsWith("· " + expected, item.Description);
        Assert.Contains("1,200 casts", item.Description);
    }
}
