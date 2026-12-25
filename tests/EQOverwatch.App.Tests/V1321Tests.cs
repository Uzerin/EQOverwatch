using EQOverwatch.App.ViewModels;
using EQOverwatch.Core.Spells;
using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>1.32.1: alternate abilities without a cooldown in the AAs and Discs search.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void An_ability_without_a_cooldown_leaves_the_cooldown_blank()
    {
        using var h = new Harness();
        var lesson = new AbilitySuggestion(new AbilityInfo(6880, "Lesson of the Devoted", 0, 1800));
        Assert.Equal("ID 6880 · lasts 30:00", lesson.Detail);

        h.Vm.SelectedAbilitySuggestion = lesson;
        Assert.Equal("30:00", h.Vm.AbilityActiveText);
        Assert.Equal(string.Empty, h.Vm.AbilityCooldownText);

        h.Vm.AddAbilityCommand.Execute(null);
        AbilityRowViewModel row = Assert.Single(h.Vm.TrackedAbilities);
        Assert.Equal((1800, 0), (row.ActiveSeconds, row.CooldownSeconds));
    }
}
