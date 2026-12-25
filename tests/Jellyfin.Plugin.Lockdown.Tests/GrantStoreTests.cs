using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace Jellyfin.Plugin.Lockdown.Tests;

public class GrantStoreTests
{
    private readonly Clock _clock = new();
    private readonly GrantStore _store;
    private readonly Caller _caller = new(Guid.NewGuid(), 1);
    private readonly Guid _item = Guid.NewGuid();
    private readonly string _session = Guid.NewGuid().ToString("N");

    public GrantStoreTests()
    {
        _store = new GrantStore(_clock);
    }

    [Fact]
    public void AGrantCoversTheItemAndItsOtherVersions()
    {
        var version = Guid.NewGuid();
        var grant = Grant(_caller, new MediaSourceInfo { Id = version.ToString("N") }, new MediaSourceInfo { Id = "not a guid", LiveStreamId = "live" }, new MediaSourceInfo());

        Assert.True(grant.Covers(new MediaRequest(_item)));
        Assert.True(grant.Covers(new MediaRequest(version, "anything")));
        Assert.True(grant.Covers(new MediaRequest(_item, LiveStreamId: "live")));
        Assert.True(grant.Covers(new MediaRequest(_item, RunningSourceId: "not a guid")));

        Assert.False(grant.Covers(new MediaRequest(Guid.NewGuid())));
        Assert.False(grant.Covers(MediaRequest.Unknown));
        Assert.False(grant.Covers(new MediaRequest(_item, LiveStreamId: "another")));
        Assert.False(grant.Covers(new MediaRequest(_item, RunningSourceId: "another")));
    }

    [Fact]
    public void AGrantEndsUnlessItIsUsed()
    {
        _store.Add(_session, Grant(_caller));
        _clock.Now += TimeSpan.FromMinutes(59);
        Assert.NotNull(_store.Find(_session));

        _store.Renew(_session, TimeSpan.FromHours(1));
        _clock.Now += TimeSpan.FromMinutes(59);
        Assert.NotNull(_store.Find(_session));

        _clock.Now += TimeSpan.FromMinutes(1);
        Assert.Null(_store.Find(_session));
        _store.Renew(_session, TimeSpan.FromHours(1));
        _store.Renew(null, TimeSpan.FromHours(1));
        Assert.Null(_store.Find(_session));
    }

    [Fact]
    public void AnEndedGrantIsForgottenWhenAnotherIsMade()
    {
        _store.Add(_session, Grant(_caller));
        _clock.Now += TimeSpan.FromHours(1);
        _store.Add("another", Grant(_caller));

        Assert.Equal(1, _store.Count);
    }

    [Fact]
    public void AFullStoreMakesRoomFromWhoeverHasTheMost()
    {
        _store.Add(_session, Grant(_caller));
        var hoarder = new Caller(Guid.NewGuid(), 2);
        for (var i = 0; i < GrantStore.Capacity; i++)
        {
            _clock.Now += TimeSpan.FromMilliseconds(1);
            _store.Add($"hoard {i}", Grant(hoarder));
        }

        Assert.Equal(GrantStore.Capacity, _store.Count);
        Assert.NotNull(_store.Find(_session));
        Assert.Null(_store.Find("hoard 0"));
        Assert.NotNull(_store.Find("hoard 1"));
    }

    [Fact]
    public void ALiveStreamIsAddedToTheSessionItWasOpenedFor()
    {
        _store.Add(_session, Grant(_caller, new MediaSourceInfo { Id = "first" }));
        _store.Extend(_session, Grant(_caller, new MediaSourceInfo { Id = "second", LiveStreamId = "live" }));

        var grant = _store.Find(_session)!;
        Assert.True(grant.Covers(new MediaRequest(_item, RunningSourceId: "first")));
        Assert.True(grant.Covers(new MediaRequest(_item, "second", "live")));
    }

    [Fact]
    public void NobodyCanAddToSomeoneElsesSession()
    {
        var original = Grant(_caller);
        _store.Add(_session, original);
        _store.Extend(_session, Grant(_caller with { TokenHash = 2 }));

        Assert.Same(original, _store.Find(_session));
    }

    [Fact]
    public void ASessionAClientNamesItselfMustBeHardToGuess()
    {
        _store.Extend("1", Grant(_caller));
        _store.Extend(_session, Grant(_caller));

        Assert.Null(_store.Find("1"));
        Assert.NotNull(_store.Find(_session));
    }

    [Fact]
    public async Task PlaybackKeepsItsSessionGoing()
    {
        using var world = new World();
        var store = world.Get<GrantStore>();
        store.Add(_session, Grant(_caller));
        var renewal = world.Get<IEnumerable<IHostedService>>().OfType<GrantRenewal>().Single();

        await renewal.StartAsync(TestContext.Current.CancellationToken);
        world.Sessions.PlaybackProgress += Raise.EventWith(new PlaybackProgressEventArgs { PlaySessionId = _session });
        world.Clock.Now += TimeSpan.FromHours(5);
        Assert.NotNull(store.Find(_session));

        await renewal.StopAsync(TestContext.Current.CancellationToken);
        world.Sessions.PlaybackProgress += Raise.EventWith(new PlaybackProgressEventArgs { PlaySessionId = _session });
        world.Clock.Now += TimeSpan.FromHours(1);
        Assert.Null(store.Find(_session));
    }

    private Grant Grant(Caller caller, params MediaSourceInfo[] sources)
        => Credentials.Grant.For(caller, _item, sources, _clock.Now + TimeSpan.FromHours(1));
}
