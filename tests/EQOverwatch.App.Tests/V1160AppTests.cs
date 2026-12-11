using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Phone;
using Xunit;

namespace EQOverwatch.App.Tests;

public class V1160AppTests
{
    [Fact]
    public void New_pack_button_names_the_pack()
    {
        Assert.Equal("Update Overwatch Maps (2026-12-09b, new)", MapsViewModel.PackButtonNewFor("maps-2026-12-09b"));
        Assert.Equal(MapsViewModel.PackButtonNew, MapsViewModel.PackButtonNewFor(string.Empty));
    }

    [Fact]
    public void Phone_page_has_a_help_tab()
    {
        Assert.Contains("help:'Help'", PhoneViewPage.Html);
        Assert.Contains("get('help')", PhoneViewPage.Html);
    }
}
