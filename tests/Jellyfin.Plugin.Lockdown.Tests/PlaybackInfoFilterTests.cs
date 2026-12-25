using System.Security.Claims;
using System.Text.Json;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Filters;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;

namespace Jellyfin.Plugin.Lockdown.Tests;

public sealed class PlaybackInfoFilterTests : IDisposable
{
    private const string Session = "0123456789abcdef0123456789abcdef";
    private const string AndroidTv = "Jellyfin for Android TV";

    private readonly World _world = new();
    private readonly Guid _item = Guid.NewGuid();
    private readonly User _user;
    private readonly string _token;
    private readonly MediaSourceInfo _source;

    public PlaybackInfoFilterTests()
    {
        (_user, _token) = _world.SignIn();
        _source = new MediaSourceInfo
        {
            Id = _item.ToString("N"),
            ETag = "jellyfin's own",
            Container = "mkv",
            Bitrate = 800_000,
            SupportsDirectPlay = true,
            MediaAttachments =
            [
                new MediaAttachment { Index = 3, FileName = "font.ttf", DeliveryUrl = "/Videos/a/b/Attachments/3" },
                new MediaAttachment { Index = 4, DeliveryUrl = "/Videos/a/b/Attachments/4?x=y" },
                new MediaAttachment { Index = 5 }
            ]
        };
    }

    private Caller Caller => new(_user.Id, Caller.Hash(_token));

    public void Dispose() => _world.Dispose();

    [Theory]
    [InlineData("GetPlaybackInfo")]
    [InlineData("GetPostedPlaybackInfo")]
    public async Task ThePlaybackSessionIsRememberedForWhoeverAsked(string action)
    {
        await Ask(action, Info());

        var grant = _world.Get<GrantStore>().Find(Session)!;
        Assert.Equal(Caller, grant.Caller);
        Assert.True(grant.Covers(new MediaRequest(_item)));
        Assert.Equal(_world.Clock.Now + TimeSpan.FromHours(6), grant.Expires);
    }

    [Fact]
    public async Task AListedClientGetsATagForEachMediaSource()
    {
        var second = new MediaSourceInfo { Id = "second", LiveStreamId = "live" };
        var sources = await Ask("GetPlaybackInfo", Info(_source, second), AndroidTv);

        var signer = _world.Get<TagSigner>();
        Assert.Equal(Caller, signer.Read(sources[0].ETag, TagPurpose.Playback, new MediaRequest(_item, _source.Id))!.Value.Caller);
        Assert.Equal(Caller, signer.Read(sources[1].ETag, TagPurpose.Playback, new MediaRequest(_item, "second", "live"))!.Value.Caller);
    }

    [Fact]
    public async Task AttachmentAddressesGetAPassWhicheverClientAsks()
    {
        var attachments = (await Ask("GetPlaybackInfo", Info(_source), "Jellyfin Web"))[0].MediaAttachments;

        const string First = "/Videos/a/b/Attachments/3?lockdown=";
        Assert.StartsWith(First, attachments[0].DeliveryUrl);
        Assert.StartsWith("/Videos/a/b/Attachments/4?x=y&lockdown=", attachments[1].DeliveryUrl);
        Assert.Null(attachments[2].DeliveryUrl);
        Assert.Equal(Caller, _world.Get<TagSigner>().Read(attachments[0].DeliveryUrl![First.Length..], TagPurpose.Attachment, new MediaRequest(_item, _source.Id))!.Value.Caller);
    }

    [Fact]
    public async Task NothingElseChangesAndTheServersOwnObjectsAreNotTouched()
    {
        var before = JsonSerializer.Serialize(_source);
        var changed = (await Ask("GetPlaybackInfo", Info(_source), AndroidTv))[0];

        Assert.Equal(before, JsonSerializer.Serialize(_source));
        changed.ETag = _source.ETag;
        changed.MediaAttachments = _source.MediaAttachments;
        Assert.Equal(before, JsonSerializer.Serialize(changed));
    }

    [Fact]
    public async Task WithTheModulesOffNothingIsHandedOut()
    {
        _world.Set(_world.Get<ModuleRegistry>().All.Select(module => (module.Id, ModuleMode.Off)).ToArray());
        var before = JsonSerializer.Serialize(_source);

        Assert.Equal(before, JsonSerializer.Serialize((await Ask("GetPlaybackInfo", Info(_source), AndroidTv))[0]));
        // But the session is remembered, so that what is playing goes on if a module is turned on.
        Assert.NotNull(_world.Get<GrantStore>().Find(Session));
    }

    [Fact]
    public async Task TheKillSwitchLeavesTheAnswerAlone()
    {
        Directory.CreateDirectory(_world.Paths.Folder);
        await File.WriteAllTextAsync(_world.Paths.KillSwitch, string.Empty, TestContext.Current.CancellationToken);

        Assert.Same(_source, (await Ask("GetPlaybackInfo", Info(_source), AndroidTv))[0]);
        Assert.Null(_world.Get<GrantStore>().Find(Session));
    }

    [Fact]
    public async Task ALiveStreamOpenedLaterJoinsItsSession()
    {
        await Ask("GetPlaybackInfo", Info());
        var opened = await Open(new() { ["playSessionId"] = Session, ["itemId"] = _item });

        Assert.NotSame(_source, opened.MediaSource);
        Assert.NotNull(_world.Get<TagSigner>().Read(opened.MediaSource.ETag, TagPurpose.Playback, new MediaRequest(_item, _source.Id, "live")));
        Assert.True(_world.Get<GrantStore>().Find(Session)!.Covers(new MediaRequest(_item, LiveStreamId: "live")));
    }

    [Fact]
    public async Task ALiveStreamCanBeAskedForInTheBody()
    {
        await Open(new() { ["playSessionId"] = null, ["itemId"] = null, ["openLiveStreamDto"] = new { PlaySessionId = Session, ItemId = (Guid?)_item } });

        Assert.True(_world.Get<GrantStore>().Find(Session)!.Covers(new MediaRequest(_item, LiveStreamId: "live")));
    }

    [Fact]
    public async Task ALiveStreamForNoSessionOrItemIsOnlyPassedOn()
    {
        var opened = await Open(new() { ["itemId"] = _item, ["openLiveStreamDto"] = new { } });
        Assert.NotSame(_source, opened.MediaSource);
        Assert.Equal(0, _world.Get<GrantStore>().Count);

        Assert.Same(_source, (await Open(new() { ["playSessionId"] = Session })).MediaSource);
        Assert.Equal(0, _world.Get<GrantStore>().Count);
    }

    [Theory]
    [InlineData("Items", "GetPlaybackInfo")]
    [InlineData("MediaInfo", "GetBitrateTestBytes")]
    public async Task OtherActionsAreLeftAlone(string controller, string action)
    {
        var info = Info(_source);
        await Run(controller, action, new ObjectResult(info), new() { ["itemId"] = _item }, AndroidTv);

        Assert.Same(_source, info.MediaSources[0]);
        Assert.Equal(0, _world.Get<GrantStore>().Count);
    }

    [Fact]
    public async Task AnswersWithNothingToPlayAreLeftAlone()
    {
        Dictionary<string, object?> arguments = new() { ["itemId"] = _item };
        await Run("MediaInfo", "GetPlaybackInfo", new NotFoundResult(), arguments, AndroidTv);
        await Run("MediaInfo", "GetPlaybackInfo", new ObjectResult(new PlaybackInfoResponse { ErrorCode = MediaBrowser.Model.Dlna.PlaybackErrorCode.NotAllowed }), arguments, AndroidTv);
        await Run("MediaInfo", "GetPlaybackInfo", new ObjectResult(Info(_source)), arguments, client: null);

        Assert.Equal(0, _world.Get<GrantStore>().Count);
        Assert.Empty(_world.Log.Lines);
    }

    [Fact]
    public async Task IfTheKeyCannotBeWrittenTheAnswerIsLeftAlone()
    {
        await File.WriteAllTextAsync(_world.Paths.Folder, "a file where the folder should be", TestContext.Current.CancellationToken);

        Assert.Same(_source, (await Ask("GetPlaybackInfo", Info(_source), AndroidTv))[0]);
        Assert.NotNull(_world.Get<GrantStore>().Find(Session));
        Assert.StartsWith("Error: Could not prepare a playback", Assert.Single(_world.Log.Lines));
    }

    private static PlaybackInfoResponse Info(params MediaSourceInfo[] sources) => new() { PlaySessionId = Session, MediaSources = sources };

    private async Task<IReadOnlyList<MediaSourceInfo>> Ask(string action, PlaybackInfoResponse info, string client = "Swiftfin")
    {
        await Run("MediaInfo", action, new ObjectResult(info), new() { ["itemId"] = _item }, client);
        return info.MediaSources;
    }

    private async Task<LiveStreamResponse> Open(Dictionary<string, object?> arguments)
    {
        _source.LiveStreamId = "live";
        var result = new ObjectResult(new LiveStreamResponse(_source));
        await Run("MediaInfo", "OpenLiveStream", result, arguments, AndroidTv);
        return (LiveStreamResponse)result.Value!;
    }

    // Without a client, nobody is signed in.
    private async Task Run(string controller, string action, IActionResult result, Dictionary<string, object?> arguments, string? client)
    {
        var http = _world.Request();
        if (client is not null)
        {
            http.User = JellyfinClaims.For(_user, _token);
            ((ClaimsIdentity)http.User.Identity!).AddClaim(new Claim(JellyfinClaims.Client, client));
        }

        ActionDescriptor descriptor = new ControllerActionDescriptor { ControllerName = controller, ActionName = action };
        var request = new ActionContext(http, new RouteData(), descriptor);
        await _world.Get<PlaybackInfoFilter>().OnActionExecutionAsync(
            new ActionExecutingContext(request, [], arguments, new object()),
            () => Task.FromResult(new ActionExecutedContext(request, [], new object()) { Result = result }));
    }
}
