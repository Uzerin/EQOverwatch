using System.IO;
using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Characters;
using EQOverwatch.Core.Events;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.33.0: Game Updates' Events tab.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Events_list_what_is_on_first_and_remind_once()
    {
        string folder = string.Empty;
        // Reminders start off: the app's own first refresh uses the real date and would use up a reminder due today.
        using var h = new Harness((s, dir) => { s.EqFolderPath = folder = dir; s.EventReminders = false; });
        var notices = new List<NoticeInfo>();
        h.Vm.LiveNoticeRequested += (n, _) => { if (n.Title.StartsWith("Event", StringComparison.Ordinal)) { notices.Add(n); } };
        h.Vm.EventReminders = true;
        var day = new DateOnly(2026, 12, 25);
        h.Vm.EventsOn(day);
        Assert.Equal(("Frostfell Celebration", MainViewModel.EventsNow), (h.Vm.EventRows[0].Title, h.Vm.EventRows[0].Section));
        Assert.EndsWith("13 days left", h.Vm.EventRows[0].When);
        Assert.Equal(("New Year", MainViewModel.EventsNext), (h.Vm.EventRows[1].Title, h.Vm.EventRows[1].Section));
        Assert.EndsWith("tomorrow", h.Vm.EventRows[1].When);
        Assert.Equal(h.Vm.EventRows[0], h.Vm.SelectedEvent);
        Assert.Contains("/calendar", h.Vm.EventText);
        Assert.EndsWith("2028 · in 343 days", h.Vm.EventRows.Last(r => r.Title == "Frostfell Celebration").When);
        Assert.Empty(notices); // it started weeks ago and ends in two

        h.Vm.EventsOn(day.AddDays(1));
        Assert.Contains("New Year", Assert.Single(notices).Text);
        h.Vm.EventsOn(day.AddDays(2));
        Assert.Single(notices);
        h.Vm.EventsOn(new DateOnly(2027, 1, 4));
        Assert.Equal(("Event ending soon", 2), (notices[^1].Title, notices.Count));
        Assert.Contains("Frostfell", notices[^1].Text);
        h.Vm.EventsOn(new DateOnly(2027, 1, 9)); // raid tier 1: listed, no reminder
        Assert.EndsWith("today", h.Vm.EventRows.Single(r => r.Title == "FOF: Raid Tier 1 Unlock").When);
        Assert.Equal(2, notices.Count);

        h.Vm.EventReminders = false;
        h.Vm.EventsOn(new DateOnly(2027, 2, 7));
        Assert.Equal(2, notices.Count);
    }

    [Fact]
    public void An_events_achievements_name_who_to_see_and_put_finished_ones_last()
    {
        var steps = new List<AchievementStep> { new("Do all of:", false), new("Zoog in The Great Divide - One", true), new("Zoog in The Great Divide - Frostfell - Two", false), new("Swan Pond", false) };
        var a = new AchievementEntry("Events: Holiday", "Frostfell: Lost Toymakers", "I", 1, 4) { StepList = steps };
        EventAchievementView v = MainViewModel.EventAchievement(a, "Frostfell Celebration", false);
        Assert.Equal(("○", "Lost Toymakers"), (v.Mark, v.Name));
        Assert.Equal(new[] { "Do all of:", "Zoog in The Great Divide", "✓ One", "• Two", "• Swan Pond" }, v.Steps.Select(s => s.Text));
        Assert.Empty(MainViewModel.EventAchievement(a, "Frostfell Celebration", true).Steps);
    }
}
