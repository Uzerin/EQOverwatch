using EQOverwatch.App.Services;
using EQOverwatch.Core.Models;
using EQOverwatch.Core.Theming;
using Xunit;

namespace EQOverwatch.App.Tests;

public class OverlayKindAndThemeServiceTests
{
    [Fact]
    public void There_are_five_timer_overlays_a_dps_tells_and_mob_card_overlay_with_the_requested_titles()
    {
        Assert.Equal(11, OverlayKindExtensions.All.Count);
        Assert.Equal(
            new[] { "Buffs", "Debuffs", "Songs", "Raid Triggers", "CH Chain", "DPS", "Tells", "Mob Card", "Damage", "Heals", "Norrath Clock" },
            OverlayKindExtensions.All.Select(k => k.Title()));
        Assert.Null(OverlayKind.Dps.Category());
        Assert.Null(OverlayKind.Tells.Category());
        Assert.False(OverlayKind.Tells.Defaults().IsVisible); // off until switched on
        Assert.Null(OverlayKind.MobCard.Category());
        Assert.True(OverlayKind.MobCard.Defaults().IsVisible); // on: it only shows when you /con a mob
        Assert.False(OverlayKind.Clock.Defaults().IsVisible); // off until switched on
    }

    [Fact]
    public void Overlay_kinds_and_timer_categories_map_to_each_other()
    {
        foreach (TimerOverlayCategory category in TimerOverlayCategoryExtensions.All)
        {
            OverlayKind kind = OverlayKindExtensions.FromCategory(category);
            Assert.Equal(category, kind.Category());
            Assert.Equal(category.DisplayName(), kind.Title());
        }
    }

    [Fact]
    public void The_theme_manager_records_the_sanitized_palette_even_without_a_running_application()
    {
        var manager = new ThemeManagerService();
        Assert.Equal(ThemePresets.ObsidianSlate, manager.Current);

        manager.Apply(ThemePresets.VeliousFrost);
        Assert.Equal(ThemePresets.VeliousFrost, manager.Current);

        manager.Apply(ThemePresets.KunarkEmber with { Accent = "not-a-color", WindowBg = "#abcdef" });
        Assert.Equal(ThemePresets.ObsidianSlate.Accent, manager.Current.Accent); // invalid color replaced
        Assert.Equal("#ABCDEF", manager.Current.WindowBg);                        // valid color normalized
        Assert.Equal(new[] { "ObsidianSlate", "VeliousFrost", "KunarkEmber", "Custom" }, ThemeManagerService.PresetNames);
    }
}
