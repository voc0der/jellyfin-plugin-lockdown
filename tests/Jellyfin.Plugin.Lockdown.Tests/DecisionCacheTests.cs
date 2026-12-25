using System.Net;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Tests;

public class DecisionCacheTests
{
    private readonly Clock _clock = new();
    private readonly DecisionCache _cache;
    private readonly LockdownSettings _settings = Settings();

    public DecisionCacheTests()
    {
        _cache = new DecisionCache(_clock);
    }

    [Fact]
    public void ADecisionIsForgottenWellWithinThirtySeconds()
    {
        _cache.Add("key", _settings, null);
        _clock.Now += TimeSpan.FromSeconds(19);
        Assert.True(_cache.Has("key", _settings));
        _clock.Now += TimeSpan.FromSeconds(1);
        Assert.False(_cache.Has("key", _settings));
        Assert.False(_cache.Has("another", _settings));
    }

    [Fact]
    public void ADecisionNeverOutlivesItsCredential()
    {
        _cache.Add("key", _settings, _clock.Now + TimeSpan.FromSeconds(5));
        _clock.Now += TimeSpan.FromSeconds(5);
        Assert.False(_cache.Has("key", _settings));
    }

    [Fact]
    public void ADecisionEndsWithTheSettingsItWasMadeUnder()
    {
        _cache.Add("key", _settings, null);
        Assert.False(_cache.Has("key", Settings()));

        // A request that was being judged while the settings were saved.
        var later = Settings();
        _cache.Add("key", _settings, null);
        Assert.False(_cache.Has("key", later));
        _cache.Add("key", later, null);
        Assert.True(_cache.Has("key", later));
    }

    [Fact]
    public void ItForgetsEverythingWhenAsked()
    {
        _cache.Add("key", _settings, null);
        _cache.Clear();
        Assert.False(_cache.Has("key", _settings));
    }

    [Fact]
    public void ItStopsRememberingWhenFullAndStartsAgainWhenOldOnesEnd()
    {
        for (var i = 0; i < DecisionCache.Capacity; i++)
        {
            _cache.Add($"{i}", _settings, null);
        }

        _cache.Add("one too many", _settings, null);
        Assert.False(_cache.Has("one too many", _settings));

        _clock.Now += TimeSpan.FromSeconds(20);
        _cache.Add("later", _settings, null);
        Assert.True(_cache.Has("later", _settings));
    }

    [Fact]
    public void ARequestThatDiffersInAnythingIsAnotherRequest()
    {
        var registry = new ModuleRegistry();
        var video = registry.All[0];
        var item = new MediaRequest(Guid.NewGuid());
        var home = IPAddress.Parse("192.168.1.2");
        string Key(string query, ModuleDefinition? module = null, MediaRequest? wanted = null, IPAddress? address = null, string? header = null, bool trusted = true)
        {
            var request = new DefaultHttpContext().Request;
            request.HttpContext.Connection.RemoteIpAddress = address ?? home;
            request.QueryString = new QueryString("?" + query);
            request.Headers.Authorization = header;
            return DecisionCache.Key(request, module ?? video, wanted ?? item, trusted ? address ?? home : null);
        }

        string[] keys =
        [
            Key(string.Empty),
            Key("ApiKey=a"), Key("api_key=a"), Key("tag=a"), Key("playSessionId=a"), Key("lockdown=a"), Key("params=a"), Key("tag=a&lockdown=a"),
            Key(string.Empty, header: "a"),
            Key(string.Empty, module: registry.All[1]),
            Key(string.Empty, address: IPAddress.Loopback),
            // The same address, but only a proxy's: what is let through by address must not cover it.
            Key(string.Empty, trusted: false),
            Key(string.Empty, address: IPAddress.Loopback, trusted: false),
            Key(string.Empty, wanted: new MediaRequest(Guid.NewGuid())),
            Key(string.Empty, wanted: item with { MediaSourceId = "a" }),
            Key(string.Empty, wanted: item with { LiveStreamId = "a" }),
            Key(string.Empty, wanted: item with { PlaySessionId = "a" }),
            Key(string.Empty, wanted: item with { RunningSourceId = "a" }),
            Key(string.Empty, wanted: item with { Playlist = "a" })
        ];

        Assert.Distinct(keys);
        Assert.All(keys, key => Assert.Matches("^[0-9A-F]{64}$", key));
        Assert.Equal(Key("tag=a"), Key("tag=a&startTimeTicks=5"));
    }

    private static LockdownSettings Settings() => LockdownSettings.From(new PluginConfiguration(), new ModuleRegistry());
}
