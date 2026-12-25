using System.Net;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Modules;

namespace Jellyfin.Plugin.Lockdown.Tests;

public class SettingsTests
{
    private readonly ModuleRegistry _registry = new();

    [Theory]
    [InlineData("192.168.1.0/24", "192.168.1.20", true)]
    [InlineData("192.168.1.20/24", "192.168.1.99", true)]
    [InlineData(" 192.168.1.20 ", "192.168.1.20", true)]
    [InlineData("192.168.1.20", "192.168.1.21", false)]
    [InlineData("0.0.0.0/0", "203.0.113.7", true)]
    [InlineData("0.0.0.0/0", "::1", false)]
    [InlineData("fd00::/8", "fd12::1", true)]
    [InlineData("fd12:3456::1/9", "fd00::1", true)]
    [InlineData("fd00::/8", "fe80::1", false)]
    public void ANetworkHoldsItsAddresses(string network, string address, bool held)
        => Assert.Equal(held, new NetworkList([network]).Contains(IPAddress.Parse(address)));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("everywhere")]
    [InlineData("10")]
    [InlineData("10.1/16")]
    [InlineData("10.0.0.0/33")]
    [InlineData("10.0.0.0/-1")]
    [InlineData("10.0.0.0/8/8")]
    [InlineData("10.0.0.0/")]
    [InlineData("fd00::/129")]
    public void AMistakeLetsNobodyThrough(string? network)
    {
        Assert.False(NetworkList.TryParse(network, out _));
        Assert.True(new NetworkList([network!]).IsEmpty);
    }

    [Fact]
    public void AnAddressThatCannotBeTrustedIsOnNoList()
    {
        Assert.False(new NetworkList(["0.0.0.0/0"]).Contains(null));
        Assert.True(new NetworkList(null).IsEmpty);
    }

    [Fact]
    public void WithoutSettingsEveryModuleHasItsDefault()
    {
        var settings = LockdownSettings.From(new PluginConfiguration(), _registry);

        Assert.All(_registry.All, module => Assert.Equal(module.Default, settings.ModeOf(module)));
        Assert.Equal(TimeSpan.FromHours(6), settings.GrantLifetime);
        Assert.Empty(settings.ModulesWithUnusableMode);
        Assert.True(settings.MediaExemptNetworks.IsEmpty);
        Assert.Null(settings.RecentLoginWindow);
        Assert.Empty(LockdownSettings.Problems(new PluginConfiguration(), _registry, http: null));
    }

    [Theory]
    [InlineData("Jellyfin for Android TV", true)]
    [InlineData("jellyfin for android tv (debug)", true)]
    [InlineData("Jellyfin for Android", false)]
    [InlineData("Swiftfin", false)]
    [InlineData(null, false)]
    public void OnlyListedClientsGetASignedTag(string? client, bool gets)
        => Assert.Equal(gets, LockdownSettings.From(new PluginConfiguration { SignedTagClients = ["Jellyfin for Android TV ", " "] }, _registry).GetsSignedTag(client));

    [Fact]
    public void AModeThisVersionDoesNotHaveOnlyLogsAndIsReported()
    {
        var settings = LockdownSettings.From(
            new PluginConfiguration
            {
                Modules =
                [
                    new ModuleSetting { Id = "PasswordLogin", Mode = "Enforce" },
                    new ModuleSetting { Id = "VideoStreams", Mode = "nonsense" },
                    new ModuleSetting { Id = "AudioStreams", Mode = "enforce" },
                    new ModuleSetting { Id = "FromTheFuture", Mode = "Off" }
                ],
                GrantHours = 100_000
            },
            _registry);

        Assert.Equal(["PasswordLogin", "VideoStreams"], settings.ModulesWithUnusableMode);
        Assert.Equal(ModuleMode.LogOnly, settings.ModeOf(Module("PasswordLogin")));
        Assert.Equal(ModuleMode.LogOnly, settings.ModeOf(Module("VideoStreams")));
        Assert.Equal(ModuleMode.Enforce, settings.ModeOf(Module("AudioStreams")));
        Assert.Equal(TimeSpan.FromHours(168), settings.GrantLifetime);
    }

    [Fact]
    public void ListsMissingFromTheFileAreEmpty()
    {
        var empty = new PluginConfiguration
        {
            Modules = null!,
            SignedTagClients = null!,
            MediaExemptNetworks = null!,
            ImageExemptNetworks = null!,
            LoginNetworks = null!
        };

        Assert.False(LockdownSettings.From(empty, _registry).GetsSignedTag("Jellyfin for Android TV"));
        Assert.Empty(LockdownSettings.Problems(empty, _registry, http: null));
    }

    [Fact]
    public void EveryProblemIsNamed()
    {
        var problems = LockdownSettings.Problems(
            new PluginConfiguration
            {
                Modules = [new ModuleSetting { Id = "PublicUsers", Mode = "Enforce" }, new ModuleSetting { Id = "Nonsense", Mode = "Off" }],
                GrantHours = 169,
                RecentLoginMinutes = 1441,
                SignedTagClients = [string.Empty],
                MediaExemptNetworks = ["a"],
                ImageExemptNetworks = ["b"],
                LoginNetworks = ["c", "10.0.0.0/8"]
            },
            _registry,
            http: null);

        Assert.Collection(
            problems,
            problem => Assert.Equal("Public user list cannot be set to \"Enforce\" in this version. It can be: Off, LogOnly, Trim, Hide.", problem),
            problem => Assert.Contains("\"Nonsense\"", problem),
            problem => Assert.Contains("between 1 and 168 hours", problem),
            problem => Assert.Contains("between 1 and 1440 minutes", problem),
            problem => Assert.Contains("blank", problem),
            problem => Assert.StartsWith("\"a\" is not a network", problem),
            problem => Assert.StartsWith("\"b\" is not a network", problem),
            problem => Assert.StartsWith("\"c\" is not a network", problem));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(240, 240)]
    [InlineData(100_000, 1440)]
    public void RecentSignInsCountForAsLongAsTheAdminSays(int minutes, int used)
        => Assert.Equal(TimeSpan.FromMinutes(used), LockdownSettings.From(new PluginConfiguration { AllowRecentLogins = true, RecentLoginMinutes = minutes }, _registry).RecentLoginWindow);

    private ModuleDefinition Module(string id) => _registry.All.Single(module => module.Id == id);
}
