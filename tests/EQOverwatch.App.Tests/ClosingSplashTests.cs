using System.Windows;
using EQOverwatch.App.Services;
using Xunit;

namespace EQOverwatch.App.Tests;

public class ClosingSplashTests
{
    [Fact]
    public void The_closing_window_opens_in_the_middle_of_the_app_even_on_a_second_screen()
    {
        Assert.Equal(new Point(2790, 400), ClosingSplash.CenterOn(new Rect(2500, 100, 1000, 800), 420, 200));
        Assert.Equal(new Point(-1170, 410), ClosingSplash.CenterOn(new Rect(-1920, 0, 1920, 1020), 420, 200));
    }
}
