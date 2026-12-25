using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Tests;

/// <summary>
/// The endpoints clients need before anyone has signed in, which go by address.
/// </summary>
public sealed class PreLoginTests : IDisposable
{
    private static readonly string[] _preLogin = ["PasswordLogin", "QuickConnect", "PasswordReset", "ServerInfo", "Branding", "PluginAssets"];

    private readonly World _world = new();
    private readonly ModuleRegistry _registry = new();

    public void Dispose() => _world.Dispose();

    [Theory]
    [InlineData(null, null, "The pre-login allow list is empty")]
    [InlineData("10.0.0.0/8", null, "The address is not on the pre-login allow list")]
    [InlineData("203.0.113.0/24", "203.0.113.9", "It came through a proxy that Jellyfin does not know")]
    [InlineData("203.0.113.0/24", null, null)]
    public async Task EveryActionGoesByAddress(string? network, string? forwarded, string? reason)
    {
        _world.Settings.LoginNetworks = network is null ? [] : [network];
        foreach (var mode in new[] { ModuleMode.RestrictToNetworks, ModuleMode.LogOnly })
        {
            _world.Set(_preLogin.Select(id => (id, mode)).ToArray());
            foreach (var action in _registry.All.Where(module => module.Group == ModuleGroup.PreLogin).SelectMany(module => module.Actions))
            {
                Assert.Equal(
                    reason is null || mode == ModuleMode.LogOnly ? null : StatusCodes.Status403Forbidden,
                    await _world.Ask(action.Controller, action.Action, Request(forwarded)));
            }
        }

        var entries = _world.Get<ActivityLog>().Entries;
        Assert.Equal(reason is null ? 0 : _preLogin.Length * 2, entries.Count);
        Assert.All(entries, entry => Assert.StartsWith(reason!, entry.Activity.Reason));
    }

    [Theory]
    [InlineData("name=Lockdown", null)]
    [InlineData("NAME=lockdown", null)]
    [InlineData("name=Lockdown&name=Other", null)]
    [InlineData("name=Other&name=Lockdown", 403)]
    [InlineData("name=Lockdown2", 403)]
    [InlineData("", 403)]
    public async Task TheSettingsPageOfThisPluginAlwaysOpens(string query, int? status)
    {
        _world.Set(("PluginAssets", ModuleMode.RestrictToNetworks));

        Assert.Equal(status, await _world.Ask("Dashboard", "GetDashboardConfigurationPage", _world.Request(query)));
    }

    [Fact]
    public void AnEmptyListCannotBeSaved()
    {
        foreach (var id in _preLogin)
        {
            var problem = Assert.Single(Problems(Restrict([], id), Request()));
            Assert.StartsWith("The pre-login allow list is empty, so nobody could use:", problem);
            Assert.Contains(_registry.All.Single(module => module.Id == id).Name, problem);
        }

        Assert.Empty(Problems(Restrict([]), Request()));
    }

    [Theory]
    [InlineData("PasswordLogin", "Password sign-in")]
    [InlineData("ServerInfo", "Server information")]
    public void NorCanAListTheAdminIsNotOn(string id, string name)
    {
        Assert.Equal(
            $"Your own address, 203.0.113.7, is not on the pre-login allow list. You would lock yourself out of: {name}.",
            Assert.Single(Problems(Restrict(["10.0.0.0/8"], id), Request())));
        Assert.StartsWith("Lockdown cannot tell your address", Assert.Single(Problems(Restrict(["203.0.113.0/24"], id), Request(forwarded: "203.0.113.7"))));

        Assert.Empty(Problems(Restrict(["203.0.113.0/24"], id), Request()));
        Assert.Empty(Problems(Restrict(["10.0.0.0/8"], id), http: null));
    }

    [Fact]
    public void AnAdminCanDoWithoutTheOthers()
        => Assert.Empty(Problems(Restrict(["10.0.0.0/8"], "QuickConnect", "PasswordReset", "Branding", "PluginAssets"), Request()));

    private static PluginConfiguration Restrict(string[] networks, params string[] modules) => new()
    {
        Modules = modules.Select(id => new ModuleSetting { Id = id, Mode = "RestrictToNetworks" }).ToArray(),
        LoginNetworks = networks
    };

    private IReadOnlyList<string> Problems(PluginConfiguration settings, HttpContext? http) => LockdownSettings.Problems(settings, _registry, http);

    private DefaultHttpContext Request(string? forwarded = null)
    {
        var http = _world.Request();
        if (forwarded is not null)
        {
            http.Request.Headers["X-Forwarded-For"] = forwarded;
        }

        return http;
    }
}
