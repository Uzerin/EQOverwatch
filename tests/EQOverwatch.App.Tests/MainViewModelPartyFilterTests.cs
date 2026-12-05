using Xunit;

namespace EQOverwatch.App.Tests;

/// <summary>Encounter DPS › Auto-detect my group and raid: off to start, and switched off once for installs that had it on.</summary>
public partial class MainViewModelTests
{
    [Fact]
    public void Auto_detect_starts_off_and_the_old_default_is_switched_off_once()
    {
        using (var fresh = new Harness())
        {
            Assert.False(fresh.Vm.OnlyPartyInParse);
        }

        using (var old = new Harness((s, _) => { s.OnlyPartyInParse = true; s.PartyFilterReset = false; }))
        {
            Assert.False(old.Vm.OnlyPartyInParse);
        }

        using (var chosen = new Harness((s, _) => { s.OnlyPartyInParse = true; s.PartyFilterReset = true; }))
        {
            Assert.True(chosen.Vm.OnlyPartyInParse);
        }
    }
}
