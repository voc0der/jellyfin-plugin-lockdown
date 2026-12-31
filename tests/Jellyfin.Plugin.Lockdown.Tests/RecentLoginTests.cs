using System.Net;
using System.Security.Claims;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Filters;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using User = Jellyfin.Database.Implementations.Entities.User;

namespace Jellyfin.Plugin.Lockdown.Tests;

/// <summary>
/// Letting in requests that say nothing, on the word of someone signed in at the same address.
/// </summary>
public sealed class RecentLoginTests : IDisposable
{
    private readonly World _world = new();
    private readonly Guid _film;
    private readonly User _user;
    private readonly string _token;

    public RecentLoginTests()
    {
        _film = _world.AddItem("The film");
        (_user, _token) = _world.SignIn();
        Allow(true);
    }

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task APlayerIsLetInWhereSomeoneWasSignedIn()
    {
        Assert.Equal(401, await Watch());
        Visit();

        Assert.Null(await Watch());
        Assert.Equal(401, await Watch(from: "203.0.113.8"));
    }

    [Fact]
    public async Task ItIsOffUntilAnAdminTurnsItOn()
    {
        Allow(false);
        Visit();
        Assert.Equal(401, await Watch());

        // Nothing was noted meanwhile.
        Allow(true);
        Assert.Equal(401, await Watch());

        // And what was noted stops counting at once, even for a player that was let in a moment ago.
        Visit();
        Assert.Null(await Watch());
        Allow(false);
        Assert.Equal(401, await Watch());
    }

    [Fact]
    public async Task OnlyForSoLong()
    {
        Visit();
        _world.Clock.Now += TimeSpan.FromMinutes(240) - TimeSpan.FromSeconds(5);
        Assert.Null(await Watch());

        // Not even a decision just made outlasts it.
        _world.Clock.Now += TimeSpan.FromSeconds(5);
        Assert.Equal(401, await Watch());
    }

    [Fact]
    public async Task AndOnlyWhatThatUserMaySee()
    {
        var (other, otherToken) = _world.SignIn("other");
        var hidden = _world.AddItem("Hidden", viewer => viewer.Id == other.Id);
        Visit();
        Assert.Equal(401, await Watch(item: hidden));

        // Two people at one address: either will do.
        Visit(JellyfinClaims.For(other, otherToken));
        Assert.Null(await Watch(item: hidden));
        Assert.Null(await Watch());
    }

    [Fact]
    public async Task UntilTheySignOut()
    {
        Visit();
        Assert.Null(await Watch());

        _world.SignOut(_token);
        _world.Clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(401, await Watch());
    }

    [Theory]
    [InlineData("api_key=0123456789abcdef0123456789abcdef")]
    [InlineData("ApiKey=0123456789abcdef0123456789abcdef")]
    [InlineData("playSessionId=ended")]
    [InlineData("tag=wrong")]
    public async Task ACredentialThatDoesNotWorkIsNotOverlooked(string query)
    {
        Visit();

        Assert.Equal(401, await Watch(query));
    }

    [Fact]
    public async Task AnApiKeyVouchesForNobody()
    {
        Visit(JellyfinClaims.ForApiKey(_world.AddApiKey()));
        Visit(new ClaimsPrincipal());

        Assert.Equal(401, await Watch());
    }

    [Fact]
    public async Task AProxyJellyfinDoesNotKnowSpoilsItBothWays()
    {
        Visit(forwarded: "10.0.0.1");
        Assert.Equal(401, await Watch());

        Visit();
        Assert.Null(await Watch());
        Assert.Equal(401, await Watch(forwarded: "10.0.0.1"));
    }

    [Fact]
    public async Task NobodyIsLetInToATranscodeThatIsNotRunning()
    {
        Visit();

        Assert.Equal(401, await _world.Ask("HlsSegment", "GetHlsVideoSegmentLegacy", _world.Request(null, ("itemId", _film.ToString()), ("segmentId", new string('0', 33)))));
    }

    [Fact]
    public async Task PicturesCountTooWhateverTheirTag()
    {
        var tag = World.AddPicture((BaseItem)_world.Library.GetItemById(_film)!, ImageType.Primary);
        Task<int?> Picture(string? query) => _world.Ask("Image", "GetItemImage", _world.Request(query, ("itemId", _film.ToString()), ("imageType", "Primary")));

        Assert.Equal(401, await Picture($"tag={tag}"));
        Visit();
        Assert.Null(await Picture($"tag={tag}"));
        Assert.Null(await Picture("tag=old"));
        Assert.Null(await Picture(null));
    }

    [Fact]
    public async Task APlayerLetInIsRecordedWithWhoseSignInItWas()
    {
        Visit();
        await Watch();

        Assert.Equal(
            new Activity("Video streams", string.Empty, "203.0.113.7", "The film", $"Nothing says who is asking, but {_user.Username} was signed in at this address", Outcome.LetIn),
            Assert.Single(_world.Get<ActivityLog>().Entries).Activity);
    }

    [Fact]
    public async Task APictureLetInIsNot()
    {
        Visit();
        Assert.Null(await _world.Ask("Image", "GetItemImage", _world.Request(null, ("itemId", _film.ToString()), ("imageType", "Primary"))));

        Assert.Empty(_world.Get<ActivityLog>().Entries);
    }

    [Fact]
    public async Task NorIsAPlayerThatLogOnlyWouldLetInAnyway()
    {
        Visit();
        _world.Set(("VideoStreams", ModuleMode.LogOnly));
        await Watch();

        Assert.Empty(_world.Get<ActivityLog>().Entries);
    }

    [Fact]
    public void AFailureStopsNoRequest()
    {
        _world.Settings = null!;
        Visit();

        Assert.StartsWith("Error: Could not note where a user is signed in", Assert.Single(_world.Log.Lines));
    }

    [Fact]
    public void OnlySoManyAreKeptAndTheOldestGoFirst()
    {
        var recent = new RecentLogins(_world.Clock);
        var home = IPAddress.Parse("10.0.0.1");
        IPAddress At(int number) => new([10, 1, (byte)(number >> 8), (byte)number]);
        Caller caller = new(_user.Id, 1);
        recent.Note(home, caller);
        for (var i = 1; i < RecentLogins.Capacity; i++)
        {
            _world.Clock.Now += TimeSpan.FromMilliseconds(1);
            recent.Note(At(i), caller);
        }

        bool Knows(IPAddress address) => recent.Find(address, TimeSpan.FromHours(1)).Count == 1;

        // Seen again, so no longer the oldest.
        _world.Clock.Now += TimeSpan.FromMilliseconds(1);
        recent.Note(home, caller);
        Assert.True(Knows(At(1)));
        recent.Note(At(0), caller);

        Assert.True(Knows(home));
        Assert.True(Knows(At(0)));
        Assert.False(Knows(At(1)));
        Assert.True(Knows(At(2)));
    }

    private void Allow(bool recent)
    {
        _world.Settings.AllowRecentLogins = recent;
        _world.Set(("VideoStreams", ModuleMode.Enforce), ("LegacyHls", ModuleMode.Enforce), ("ItemImages", ModuleMode.RequireLogin));
    }

    // Any request at all, by someone signed in.
    private void Visit(ClaimsPrincipal? who = null, string? forwarded = null)
    {
        var http = _world.Request();
        http.User = who ?? JellyfinClaims.For(_user, _token);
        if (forwarded is not null)
        {
            http.Request.Headers["X-Forwarded-For"] = forwarded;
        }

        var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var filter = _world.Get<RecentLoginFilter>();
        filter.OnResourceExecuting(new ResourceExecutingContext(action, [], []));
        filter.OnResourceExecuted(new ResourceExecutedContext(action, []));
    }

    private Task<int?> Watch(string? query = null, Guid? item = null, string? from = null, string? forwarded = null)
    {
        var http = _world.Request(query, ("itemId", (item ?? _film).ToString("N")));
        http.Connection.RemoteIpAddress = from is null ? http.Connection.RemoteIpAddress : IPAddress.Parse(from);
        if (forwarded is not null)
        {
            http.Request.Headers["X-Forwarded-For"] = forwarded;
        }

        return _world.Ask("Videos", "GetVideoStream", http);
    }
}
