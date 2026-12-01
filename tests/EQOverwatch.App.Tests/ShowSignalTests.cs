using System.IO;
using EQOverwatch.App.Services;
using Xunit;

namespace EQOverwatch.App.Tests;

public class ShowSignalTests
{
    [Fact]
    public void A_second_copy_from_the_same_folder_tells_the_running_copy_to_show_itself()
    {
        string folder = Path.Combine(Path.GetTempPath(), "eqo-show-" + Guid.NewGuid().ToString("N"));
        string other = folder + "-other";
        using var shown = new ManualResetEventSlim();

        Assert.False(ShowSignal.TrySend(folder)); // nothing running yet
        using (new ShowSignal(folder, shown.Set))
        {
            Assert.False(ShowSignal.TrySend(other)); // another edition's folder is not woken
            Assert.True(ShowSignal.TrySend(folder + Path.DirectorySeparatorChar));
            Assert.True(shown.Wait(TimeSpan.FromSeconds(5)));
        }

        Assert.False(ShowSignal.TrySend(folder));
        Assert.Equal(ShowSignal.NameFor(folder), ShowSignal.NameFor(folder.ToUpperInvariant()));
    }
}
