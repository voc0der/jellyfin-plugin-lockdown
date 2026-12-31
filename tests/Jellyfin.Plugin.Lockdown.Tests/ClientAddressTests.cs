using System.Net;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Rules;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Lockdown.Tests;

/// <summary>
/// Where a request comes from, after Jellyfin has read what its proxies wrote.
/// </summary>
public sealed class ClientAddressTests : IDisposable
{
    private const string Nginx = "172.18.0.3";

    private readonly World _world = new();

    public void Dispose() => _world.Dispose();

    [Theory]
    [InlineData("203.0.113.9", "203.0.113.9")]
    [InlineData("2001:db8::9", "2001:db8::9")]
    // A front proxy wrote down the caller, and so did the one behind it, which knows the front one.
    [InlineData("203.0.113.9, 203.0.113.9", "203.0.113.9")]
    [InlineData("203.0.113.9,203.0.113.9,203.0.113.9", "203.0.113.9")]
    [InlineData("203.0.113.9:4711, 203.0.113.9", "203.0.113.9")]
    [InlineData("::ffff:203.0.113.9, 203.0.113.9", "203.0.113.9")]
    [InlineData("2001:db8::9, 2001:db8::9", "2001:db8::9")]
    [InlineData("[2001:DB8:0::9]:4711, 2001:db8::9", "2001:db8::9")]
    // What the caller made up is further out than that.
    [InlineData("10.0.0.1, 203.0.113.9, 203.0.113.9", "203.0.113.9")]
    [InlineData("nonsense, 203.0.113.9, 203.0.113.9", "203.0.113.9")]
    public async Task AKnownProxyIsBelieved(string forwarded, string expected)
    {
        var http = await Arrive(forwarded, Nginx);

        Assert.Equal(IPAddress.Parse(expected), ClientAddress.Of(http));
        Assert.Equal(IPAddress.Parse(expected), _world.Get<ClientAddress>().Trusted(http));
        Assert.Empty(LockdownSettings.Problems(new PluginConfiguration { HidePlugins = true }, new ModuleRegistry(), http));
    }

    [Theory]
    // The address is that of a front proxy nobody listed.
    [InlineData("203.0.113.9, 198.51.100.1", "198.51.100.1", Nginx)]
    [InlineData("198.51.100.1, 203.0.113.9, 198.51.100.1", "198.51.100.1", Nginx)]
    [InlineData("nonsense, 198.51.100.1", "198.51.100.1", Nginx)]
    // Or of the only proxy.
    [InlineData("203.0.113.9", Nginx, "172.18.0.4")]
    [InlineData("203.0.113.9, 203.0.113.9", Nginx, "172.18.0.4")]
    [InlineData("203.0.113.9", Nginx)]
    // With no Known Proxies nothing a request says counts.
    [InlineData(Nginx, Nginx)]
    [InlineData($"{Nginx}, {Nginx}", Nginx)]
    [InlineData("", Nginx)]
    public async Task AnUnknownOneIsNot(string forwarded, string named, params string[] known)
    {
        var http = await Arrive(forwarded, known);

        Assert.Null(ClientAddress.Of(http));
        Assert.Null(_world.Get<ClientAddress>().Trusted(http));
        Assert.Equal(known.Length == 0, _world.Get<ClientAddress>().HasUnknownProxy);

        var problem = Assert.Single(LockdownSettings.Problems(new PluginConfiguration { HidePlugins = true }, new ModuleRegistry(), http));
        Assert.StartsWith($"Lockdown cannot tell your address. Jellyfin puts you at {named}, but", problem, StringComparison.Ordinal);
    }

    // Through nginx, and then through what Jellyfin does with the header, set up as Jellyfin does.
    private async Task<HttpContext> Arrive(string forwarded, params string[] known)
    {
        _world.Network.KnownProxies = known;
        var app = new ApplicationBuilder(new ServiceCollection()
            .AddLogging()
            .Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = known.Length == 0 ? ForwardedHeaders.None : ForwardedHeaders.XForwardedFor;
                options.ForwardLimit = null;
                options.KnownProxies.Clear();
                foreach (var proxy in known)
                {
                    options.KnownProxies.Add(IPAddress.Parse(proxy));
                }
            })
            .BuildServiceProvider());
        app.UseForwardedHeaders().Run(_ => Task.CompletedTask);

        var http = _world.Request();
        http.Connection.RemoteIpAddress = IPAddress.Parse(Nginx);
        http.Request.Headers["X-Forwarded-For"] = forwarded;
        await app.Build()(http);
        return http;
    }
}
