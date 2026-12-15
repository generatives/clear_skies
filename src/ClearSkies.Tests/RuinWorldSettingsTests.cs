using ClearSkies.Game.Ruins;
using Xunit;

namespace ClearSkies.Tests;

public class RuinWorldSettingsTests
{
    [Fact]
    public void DefaultsToRuinsOn() => Assert.True(RuinWorldSettings.Parse(null).Enabled);

    [Fact]
    public void ParsesOffAndPopulation()
    {
        Assert.False(RuinWorldSettings.Parse("off").Enabled);
        Assert.Equal(60000, RuinWorldSettings.Parse("population=60000").Ruin.Population);
    }

    [Fact]
    public void RejectsUnknownSettings() => Assert.Throws<ArgumentException>(() => RuinWorldSettings.Parse("towers=9"));
}
