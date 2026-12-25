namespace Jellyfin.Plugin.Lockdown.Tests;

public sealed class KillSwitchTests : IDisposable
{
    private readonly World _world = new();

    private KillSwitch Switch => _world.Get<KillSwitch>();

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(KillSwitch.Variable, null);
        _world.Dispose();
    }

    [Fact]
    public void AFileSwitchesThePluginOffAndOnWithinTenSeconds()
    {
        Directory.CreateDirectory(_world.Paths.Folder);
        Assert.False(Switch.IsOn);

        File.WriteAllText(_world.Paths.KillSwitch, string.Empty);
        _world.Clock.Now += TimeSpan.FromSeconds(9);
        Assert.False(Switch.IsOn);
        _world.Clock.Now += TimeSpan.FromSeconds(1);
        Assert.True(Switch.IsOn);
        Assert.Equal($"the file {_world.Paths.KillSwitch}", Switch.Reason);

        File.Delete(_world.Paths.KillSwitch);
        Assert.True(Switch.IsOn);
        _world.Clock.Now += TimeSpan.FromSeconds(10);
        Assert.False(Switch.IsOn);

        // Said once each time, not on every check.
        Assert.Collection(
            _world.Log.Lines,
            line => Assert.StartsWith("Warning: Lockdown is SWITCHED OFF by the file", line),
            line => Assert.StartsWith("Warning: Lockdown is back on", line));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData(" TRUE ", true)]
    [InlineData("false", false)]
    [InlineData("1", false)]
    public void SoDoesAVariable(string value, bool off)
    {
        Environment.SetEnvironmentVariable(KillSwitch.Variable, value);

        Assert.Equal(off, Switch.IsOn);
        Assert.Equal(off ? "the environment variable JELLYFIN_LOCKDOWN_DISABLED" : null, Switch.Reason);
    }
}
