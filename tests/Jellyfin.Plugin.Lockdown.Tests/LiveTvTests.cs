using System.Net;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Filters;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using User = Jellyfin.Database.Implementations.Entities.User;

namespace Jellyfin.Plugin.Lockdown.Tests;

/// <summary>
/// Old HLS segments and live TV files, which clients and Jellyfin itself ask for with no login.
/// </summary>
public sealed class LiveTvTests : IDisposable
{
    private const string Playlist = "0123456789abcdef0123456789abcdef";
    private const string Listed = "#EXTM3U\n#EXTINF:3.0,\nhls/" + Playlist + "/" + Playlist + "0.ts\n";

    private readonly World _world = new();
    private readonly Guid _channel;
    private readonly User _user;
    private readonly string _token;

    public LiveTvTests()
    {
        _channel = _world.AddItem("The channel");
        (_user, _token) = _world.SignIn();
        _world.Set(("LegacyHls", ModuleMode.Enforce), ("LiveTvFiles", ModuleMode.Enforce));
        _world.TranscodingTo(Playlist, "a tuner's own ID");
    }

    private IEnumerable<string> Reasons => _world.Get<ActivityLog>().Entries.Select(entry => entry.Activity.Reason);

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task WhoeverWasGivenAPlaylistGetsItsSegments()
    {
        Assert.Equal(401, await Segment());
        Assert.Equal("Nothing says who is asking, and this address was not given the playlist", Assert.Single(Reasons));

        await Give(Listed);

        Assert.Null(await Segment());
        Assert.Equal(401, await Segment(from: "203.0.113.8"));
        Assert.Equal(401, await Segment(item: _world.AddItem("Another")));
        Assert.Equal(401, await Segment(item: Guid.Empty));
    }

    [Fact]
    public async Task ThatHoldsForOnePlaylistOnly()
    {
        const string Another = "fedcba9876543210fedcba9876543210";
        _world.TranscodingTo(Another, "another");
        await Give(Listed);

        Assert.Equal(401, await Segment(Another + "0"));
    }

    [Fact]
    public async Task AProxyJellyfinDoesNotKnowGivesNobodyAnything()
    {
        await Give(Listed, forwarded: "10.0.0.1");
        Assert.Equal(401, await Segment());

        await Give(Listed);
        Assert.Null(await Segment());
        Assert.Equal(401, await Segment(forwarded: "10.0.0.1"));
    }

    [Theory]
    [InlineData("#EXTM3U\n")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("hls/not-a-name/0.ts")]
    public async Task APlaylistWithNoSegmentsGivesNothingYet(string? content)
    {
        await Give(content);

        Assert.Equal(401, await Segment());
    }

    [Fact]
    public async Task TheStartOfAnFmp4StreamCountsAsASegment()
    {
        await Give($"#EXTM3U\n#EXT-X-MAP:URI=\"hls/{Playlist}/{Playlist}-1.mp4\"\n");

        Assert.Null(await Segment(Playlist + "-1"));
    }

    [Fact]
    public async Task OnlyAPlaylistForSomeoneSignedInCounts()
    {
        await Give(Listed, signedIn: false);
        await Give(Listed, action: "GetMainHlsVideoPlaylist");
        await Give(Listed, item: "nonsense");
        await Run("DynamicHls", "GetLiveHlsStream", new NotFoundResult(), Request());

        Assert.Equal(401, await Segment());
    }

    [Fact]
    public async Task ItEndsWithTheLoginAndAfterAWhileUnused()
    {
        await Give(Listed);
        for (var minutes = 0; minutes < 60; minutes += 10)
        {
            Assert.Null(await Segment());
            _world.Clock.Now += TimeSpan.FromMinutes(10);
        }

        _world.Clock.Now += TimeSpan.FromMinutes(5);
        Assert.Equal(401, await Segment());

        await Give(Listed);
        Assert.Null(await Segment());
        _world.SignOut(_token);
        _world.Clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(401, await Segment());
    }

    [Fact]
    public async Task ASegmentIsJudgedByTheTranscodeAndNotByTheItemInItsAddress()
    {
        var hidden = _world.AddItem("Hidden", viewer => viewer.Id != _user.Id);
        Assert.Null(await Segment(query: $"api_key={_token}"));

        // Jellyfin would serve it whatever item is named.
        _world.TranscodingTo(Playlist, hidden.ToString("N"));
        Assert.Equal(404, await Segment(query: $"api_key={_token}"));
        await Give(Listed);
        Assert.Equal(404, await Segment());

        _world.StopTranscoding(Playlist);
        Assert.Equal(404, await Segment(query: $"api_key={_world.AddApiKey()}"));
        Assert.Equal(["This user may not see the item", "No transcode with this name is running"], Reasons.Distinct().OrderDescending(StringComparer.Ordinal));
    }

    [Fact]
    public async Task APlaybackSessionOpensTheSegmentsOfItsOwnTranscode()
    {
        _world.Get<GrantStore>().Add("session", Grant.For(Login, _channel, [new() { Id = "a tuner's own ID" }], _world.Clock.Now + TimeSpan.FromHours(1)));

        Assert.Null(await Segment(query: "playSessionId=session"));
        _world.TranscodingTo(Playlist, "another");
        Assert.Equal(401, await Segment(query: "playSessionId=session"));
    }

    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("::1", "::1")]
    [InlineData("192.168.1.2", "192.168.1.2")]
    [InlineData("::ffff:192.168.1.2", "::ffff:192.168.1.2")]
    [InlineData("127.0.0.1", null)]
    public async Task JellyfinReachesItsOwnLiveStreams(string from, string? to)
    {
        Assert.Null(await LiveFile(from, to));
        Assert.Empty(Reasons);

        // But not those of other modules, which it has no need for.
        var http = At(_world.Request(null, ("itemId", _channel.ToString("N"))), from, to);
        _world.Set(("VideoStreams", ModuleMode.Enforce));
        Assert.Equal(401, await _world.Ask("Videos", "GetVideoStream", http));
    }

    [Theory]
    [InlineData("X-Forwarded-For")]
    [InlineData("X-Original-For")]
    [InlineData("x-forwarded-proto")]
    [InlineData("X-Real-IP")]
    [InlineData("Forwarded")]
    [InlineData("Via")]
    public async Task AProxyOnTheServerIsNotJellyfin(string header) => Assert.Equal(401, await LiveFile("127.0.0.1", "127.0.0.1", header));

    [Fact]
    public async Task NorIsAnyoneElseOrAnyoneOnAUnixSocket()
    {
        Assert.Equal(401, await LiveFile("192.168.1.3", "192.168.1.2"));
        Assert.Equal(401, await LiveFile(null, null));
    }

    [Fact]
    public async Task ALiveStreamTakesALoginThatMayWatchLiveTv()
    {
        Task<int?> Fetch(string token) => _world.Ask("LiveTv", "GetLiveStreamFile", _world.Request($"api_key={token}"));
        Assert.Null(await Fetch(_token));
        Assert.Null(await Fetch(_world.AddApiKey()));

        _user.SetPermission(PermissionKind.EnableLiveTvAccess, false);
        _world.Clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(404, await Fetch(_token));
        Assert.Equal("This user has no access to this in Jellyfin", Assert.Single(Reasons));
    }

    private Caller Login => new(_user.Id, Caller.Hash(_token));

    private static DefaultHttpContext At(DefaultHttpContext http, string? from, string? to = null)
    {
        http.Connection.RemoteIpAddress = from is null ? null : IPAddress.Parse(from);
        http.Connection.LocalIpAddress = to is null ? null : IPAddress.Parse(to);
        return http;
    }

    private DefaultHttpContext Request(string? item = null, bool signedIn = true)
    {
        var http = _world.Request(null, ("itemId", item ?? _channel.ToString()));
        if (signedIn)
        {
            http.User = JellyfinClaims.For(_user, _token);
        }

        return http;
    }

    private async Task Give(string? content, string action = "GetLiveHlsStream", string? item = null, bool signedIn = true, string? forwarded = null)
    {
        var http = Request(item, signedIn);
        if (forwarded is not null)
        {
            http.Request.Headers["X-Forwarded-For"] = forwarded;
        }

        await Run("DynamicHls", action, new ContentResult { Content = content }, http);
    }

    private async Task Run(string controller, string action, IActionResult result, HttpContext http)
    {
        var request = new ActionContext(http, new RouteData(), new ControllerActionDescriptor { ControllerName = controller, ActionName = action });
        await _world.Get<LivePlaylistFilter>().OnActionExecutionAsync(
            new ActionExecutingContext(request, [], new Dictionary<string, object?>(), new object()),
            () => Task.FromResult(new ActionExecutedContext(request, [], new object()) { Result = result }));
    }

    private Task<int?> Segment(string segment = Playlist + "0", string? query = null, Guid? item = null, string from = "203.0.113.7", string? forwarded = null)
    {
        var http = At(_world.Request(query, ("itemId", (item ?? _channel).ToString("N")), ("playlistId", Playlist), ("segmentId", segment), ("segmentContainer", "ts")), from);
        if (forwarded is not null)
        {
            http.Request.Headers["X-Forwarded-For"] = forwarded;
        }

        return _world.Ask("HlsSegment", "GetHlsVideoSegmentLegacy", http);
    }

    private Task<int?> LiveFile(string? from, string? to, string? header = null)
    {
        var http = At(_world.Request(null, ("streamId", "stream")), from, to);
        if (header is not null)
        {
            http.Request.Headers[header] = "anything";
        }

        return _world.Ask("LiveTv", "GetLiveStreamFile", http);
    }
}
