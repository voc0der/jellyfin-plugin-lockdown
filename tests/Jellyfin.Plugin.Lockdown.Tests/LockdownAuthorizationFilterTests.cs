using System.Net;
using System.Security.Claims;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Filters;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Jellyfin.Plugin.Lockdown.Tests;

public sealed class LockdownAuthorizationFilterTests : IDisposable
{
    private readonly World _world = new();
    private readonly Guid _film;

    public LockdownAuthorizationFilterTests()
    {
        _film = _world.AddItem("The film");
        _world.Set(("VideoStreams", ModuleMode.Enforce), ("Attachments", ModuleMode.Enforce), ("Subtitles", ModuleMode.Enforce));
    }

    private IReadOnlyList<ActivityEntry> Entries => _world.Get<ActivityLog>().Entries;

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task AStrangerIsRefusedAndRecorded()
    {
        Assert.Equal(401, await Watch());

        var entry = Assert.Single(Entries);
        Assert.Equal(new Activity("Video streams", "a player", "203.0.113.7", "The film", "Nothing says who is asking", Outcome.Blocked), entry.Activity);
        Assert.Equal((_world.Clock.Now, 1L), (entry.LastSeen, entry.Count));
    }

    [Fact]
    public async Task AModuleThatIsOffDoesNothing()
    {
        _world.Set(("VideoStreams", ModuleMode.Off));

        Assert.Null(await Watch());
        Assert.Empty(Entries);
    }

    [Fact]
    public async Task LogOnlyRecordsAndLetsThrough()
    {
        _world.Set(("VideoStreams", ModuleMode.LogOnly));

        Assert.Null(await Watch());
        Assert.Equal(Outcome.WouldBeBlocked, Assert.Single(Entries).Activity.Outcome);
    }

    [Fact]
    public async Task ActionsNoModuleCoversAreLeftAlone()
    {
        Assert.Null(await Run(new ControllerActionDescriptor { ControllerName = "Items", ActionName = "GetItems" }, _world.Request()));
        Assert.Null(await Run(new ActionDescriptor(), _world.Request()));
    }

    [Fact]
    public async Task TheKillSwitchLetsEverythingThrough()
    {
        Directory.CreateDirectory(_world.Paths.Folder);
        await File.WriteAllTextAsync(_world.Paths.KillSwitch, string.Empty, TestContext.Current.CancellationToken);

        Assert.Null(await Watch());
        Assert.Empty(Entries);
    }

    [Fact]
    public async Task AFailureRefusesInEnforceAndLetsThroughInLogOnly()
    {
        _world.Transcodes.GetTranscodingJob(Arg.Any<string>()).Throws(new InvalidOperationException("broken"));

        Assert.Equal(503, await Watch("playSessionId=secret-session"));
        _world.Set(("VideoStreams", ModuleMode.LogOnly));
        Assert.Null(await Watch("playSessionId=secret-session"));

        Assert.Equal(
            ["Error: VideoStreams could not check a request, and refused it broken", "Error: VideoStreams could not check a request, and let it through because it only logs broken"],
            _world.Log.Lines);
    }

    [Fact]
    public async Task SettingsThatCannotBeReadRefuse()
    {
        _world.Settings = null!;

        Assert.Equal(503, await Watch());
    }

    [Fact]
    public async Task ALoginIsLetThroughHoweverItIsSent()
    {
        var (user, token) = _world.SignIn();

        Assert.Null(await Watch(null, JellyfinClaims.For(user, token)));
        Assert.Null(await Watch($"api_key={token}"));
        Assert.Null(await Watch($"API_KEY={token}"));
        foreach (var header in new[] { "X-Emby-Token", "X-MediaBrowser-Token" })
        {
            var http = Video();
            http.Request.Headers[header] = token;
            Assert.Null(await Run("Videos", "GetVideoStream", http));
        }
    }

    [Fact]
    public async Task ALoginJellyfinsPolicyRefusesIsRefused()
    {
        // Signed in, but not with a kind of login the policy accepts.
        var (user, token) = _world.SignIn();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(JellyfinClaims.For(user, token).Claims));

        Assert.Equal(401, await Watch(null, principal));
        Assert.Contains("or at this hour", Assert.Single(Entries).Activity.Reason);
    }

    [Theory]
    [InlineData("ApiKey=nobodys", null, "The login token is not valid")]
    [InlineData(null, "MediaBrowser Client=\"a\", Token=\"nobodys\"", "The login token is not valid")]
    [InlineData(null, "MediaBrowser Token=nobodys", "The login token is not valid")]
    [InlineData(null, "MediaBrowser Client=\"a\", Token=\"\"", "Nothing says who is asking")]
    [InlineData("ApiKey=", "MediaBrowser Client=\"a\"", "Nothing says who is asking")]
    public async Task ALoginThatHasEndedIsNotTheSameAsNone(string? query, string? header, string reason)
    {
        var http = Video(query);
        http.Request.Headers.Authorization = header;

        Assert.Equal(401, await Run("Videos", "GetVideoStream", http));
        Assert.Equal(reason, Assert.Single(Entries).Activity.Reason);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef\", Device=\"x")]
    [InlineData("0123456789abcdef0123456789abcdef\n")]
    public async Task AnOldTokenNobodyHasIsRefused(string token)
    {
        Assert.Equal(401, await Watch($"api_key={Uri.EscapeDataString(token)}"));
        Assert.Equal("The login token is not valid", Assert.Single(Entries).Activity.Reason);
    }

    [Fact]
    public async Task OnlyAWholeTokenIsLookedUpAndNothingAboutTheDevice()
    {
        var (_, token) = _world.SignIn();
        await Watch($"api_key={token}\"");
        await _world.Authorization.DidNotReceive().GetAuthorizationInfo(Arg.Any<HttpRequest>());

        await Watch($"api_key={token}");
        await _world.Authorization.Received(1).GetAuthorizationInfo(
            Arg.Is<HttpRequest>(request => request.Headers.Authorization == $"MediaBrowser Client=\"Lockdown\", Token=\"{token}\""));
    }

    [Fact]
    public async Task ADisabledUsersOldTokenIsRefused()
    {
        var (user, token) = _world.SignIn();
        user.SetPermission(PermissionKind.IsDisabled, true);

        Assert.Equal(401, await Watch($"api_key={token}"));
    }

    [Fact]
    public async Task AUserWhoMayNotSeeTheItemIsToldItDoesNotExist()
    {
        var (user, token) = _world.SignIn();
        var hidden = _world.AddItem("Hidden", viewer => viewer.Id != user.Id);

        Assert.Equal(404, await Watch($"api_key={token}", item: hidden));
        Assert.Equal(("Hidden", "This user may not see the item"), (Entries[0].Activity.Item, Entries[0].Activity.Reason));

        // What does not exist is Jellyfin's to say.
        Assert.Null(await Watch($"api_key={token}", item: Guid.NewGuid()));
        Assert.Null(await Watch($"api_key={token}", item: Guid.Empty));
    }

    [Fact]
    public async Task NorMayTheyFetchItThroughARunningTranscode()
    {
        var (user, token) = _world.SignIn();
        var hidden = _world.AddItem("Hidden", viewer => viewer.Id != user.Id);
        _world.Transcoding("session", hidden.ToString("N"));

        Assert.Null(await Watch($"api_key={token}"));
        Assert.Equal(404, await Watch($"api_key={token}&playSessionId=session"));
    }

    [Fact]
    public async Task AnApiKeySeesEverythingUntilItIsDeleted()
    {
        var key = _world.AddApiKey();
        var hidden = _world.AddItem("Hidden", _ => false);
        var caller = Caller.From(JellyfinClaims.ForApiKey(key))!;
        _world.Get<GrantStore>().Add("session", Grant.For(caller, hidden, [], _world.Clock.Now + TimeSpan.FromHours(1)));

        Assert.Null(await Watch(null, JellyfinClaims.ForApiKey(key), hidden));
        Assert.Null(await Watch($"api_key={key}", item: hidden));
        Assert.Null(await Watch("playSessionId=session", item: hidden));

        _world.DeleteApiKeys();
        _world.Clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(401, await Watch("playSessionId=session", item: hidden));
    }

    [Fact]
    public async Task APlaybackSessionOpensItsOwnItemOnly()
    {
        var (user, token) = _world.SignIn();
        Remember("session", user.Id, token);

        Assert.Null(await Watch("playSessionId=session"));
        Assert.Equal(401, await Watch("playSessionId=session", item: _world.AddItem("Another")));
        Assert.Equal(401, await Watch("playSessionId=unknown"));
        Assert.Equal(
            ["The playback session is for something else", "The playback session is unknown or has ended"],
            Entries.Select(entry => entry.Activity.Reason).Order());
    }

    [Fact]
    public async Task UsingAPlaybackSessionKeepsItGoing()
    {
        var (user, token) = _world.SignIn();
        Remember("session", user.Id, token);
        for (var hours = 0; hours < 20; hours += 5)
        {
            Assert.Null(await Watch("playSessionId=session"));
            _world.Clock.Now += TimeSpan.FromHours(5);
        }

        _world.Clock.Now += TimeSpan.FromHours(1);
        Assert.Equal(401, await Watch("playSessionId=session"));
    }

    [Theory]
    [InlineData("signed out")]
    [InlineData("disabled")]
    [InlineData("deleted")]
    public async Task SessionsAndTagsEndWithTheLoginWithinThirtySeconds(string how)
    {
        var (user, token) = _world.SignIn();
        _world.AddLogin(user);
        Remember("session", user.Id, token);
        var tag = Sign(TagPurpose.Playback, user.Id, token);
        Assert.Null(await Watch("playSessionId=session"));
        Assert.Null(await Watch(tag));

        switch (how)
        {
            case "signed out":
                _world.SignOut(token);
                break;
            case "disabled":
                user.SetPermission(PermissionKind.IsDisabled, true);
                break;
            default:
                _world.Known.Remove(user);
                break;
        }

        _world.Clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(401, await Watch("playSessionId=session"));
        Assert.Equal(401, await Watch(tag));
        Assert.All(Entries, entry => Assert.Contains("no longer works", entry.Activity.Reason));
    }

    [Fact]
    public async Task AUserWhoIsDeletedMeanwhileSeesNothing()
    {
        var (user, token) = _world.SignIn();
        var principal = JellyfinClaims.For(user, token);
        _world.Known.Remove(user);

        Assert.Equal(404, await Watch(null, principal));
    }

    [Fact]
    public async Task ATagOpensItsOwnMediaSourceOnly()
    {
        var (user, token) = _world.SignIn();
        var tag = Sign(TagPurpose.Playback, user.Id, token);

        Assert.Null(await Watch(tag));
        Assert.Equal(401, await Watch(tag, item: _world.AddItem("Another")));
        Assert.Equal(401, await Watch(Sign(TagPurpose.Attachment, user.Id, token)));
        Assert.Equal(401, await Watch(Sign(TagPurpose.Attachment, user.Id, token, name: "lockdown")));

        // Jellyfin would serve what the session is transcoding instead.
        _world.Transcoding("session", "another");
        Assert.Equal(401, await Watch($"{tag}&playSessionId=session"));
    }

    [Fact]
    public async Task AnAttachmentTakesItsPassOrATag()
    {
        var (user, token) = _world.SignIn();
        Task<int?> Fetch(string? query) => Run("VideoAttachments", "GetAttachment", _world.Request(query, ("videoId", _film.ToString("N")), ("mediaSourceId", _film.ToString("N"))));

        Assert.Equal(401, await Fetch(null));
        Assert.Null(await Fetch(Sign(TagPurpose.Attachment, user.Id, token, name: "lockdown")));
        Assert.Null(await Fetch(Sign(TagPurpose.Playback, user.Id, token)));
        Assert.Equal(401, await Fetch(Sign(TagPurpose.Playback, user.Id, token, name: "lockdown")));
        Assert.Equal(401, await Fetch(Sign(TagPurpose.Attachment, user.Id, token)));
    }

    [Fact]
    public async Task SubtitlesAreCheckedForTheItemThatWillBeServed()
    {
        var (user, token) = _world.SignIn();
        var hidden = _world.AddItem("Hidden", viewer => viewer.Id != user.Id);
        (string, string)[] route = [("routeItemId", _film.ToString()), ("routeMediaSourceId", _film.ToString())];

        Assert.Null(await Run("Subtitle", "GetSubtitle", _world.Request($"api_key={token}", route)));
        Assert.Equal(404, await Run("Subtitle", "GetSubtitleWithTicks", _world.Request($"api_key={token}&itemId={hidden}", route)));
    }

    [Fact]
    public async Task ADecisionIsRememberedForAMoment()
    {
        var (_, token) = _world.SignIn();
        await Watch($"api_key={token}");
        await Watch($"api_key={token}");
        await _world.Authorization.Received(1).GetAuthorizationInfo(Arg.Any<HttpRequest>());

        _world.Clock.Now += TimeSpan.FromSeconds(20);
        await Watch($"api_key={token}");
        await _world.Authorization.Received(2).GetAuthorizationInfo(Arg.Any<HttpRequest>());
    }

    [Fact]
    public async Task AnExemptNetworkIsLetThroughUnlessAProxyMayBeInTheWay()
    {
        _world.Settings.MediaExemptNetworks = ["203.0.113.0/24"];
        _world.Set(("VideoStreams", ModuleMode.Enforce));
        Assert.Null(await Watch());
        Assert.False(_world.Get<Rules.ClientAddress>().HasUnknownProxy);

        var http = Video();
        http.Request.Headers["X-Forwarded-For"] = "203.0.113.8";
        Assert.Equal(401, await Run("Videos", "GetVideoStream", http));
        Assert.True(_world.Get<Rules.ClientAddress>().HasUnknownProxy);

        _world.Network.KnownProxies = ["203.0.113.7"];
        Assert.False(_world.Get<Rules.ClientAddress>().HasUnknownProxy);
        Assert.Equal(401, await Run("Videos", "GetVideoStream", http));
    }

    [Fact]
    public async Task ImagesHaveAnExemptNetworkOfTheirOwn()
    {
        _world.Settings.MediaExemptNetworks = ["203.0.113.0/24"];
        _world.Set(("ItemImages", ModuleMode.RequireLogin));
        Assert.Equal(401, await Run("Image", "GetItemImage", _world.Request(null, ("itemId", _film.ToString()))));

        _world.Settings.ImageExemptNetworks = ["203.0.113.7"];
        _world.Set(("ItemImages", ModuleMode.RequireLogin));
        Assert.Null(await Run("Image", "GetItemImage", _world.Request(null, ("itemId", _film.ToString()))));
    }

    [Fact]
    public async Task TheUserListIsRecordedWhenAllOfItGoesOut()
    {
        foreach (var mode in new[] { ModuleMode.Trim, ModuleMode.Hide })
        {
            _world.Set(("PublicUsers", mode));
            Assert.Null(await Run("User", "GetPublicUsers", _world.Request()));
        }

        Assert.Empty(Entries);
        _world.Set(("PublicUsers", ModuleMode.LogOnly));
        Assert.Null(await Run("User", "GetPublicUsers", _world.Request()));
        Assert.Equal(("Public user list", "Was sent the whole user list", string.Empty), (Entries[0].Activity.Module, Entries[0].Activity.Reason, Entries[0].Activity.Item));
    }

    [Fact]
    public async Task RepeatsAreOneEntryAndOnlyTheLatestAreKept()
    {
        await Watch();
        for (var i = 0; i < ActivityLog.Capacity; i++)
        {
            _world.Clock.Now += TimeSpan.FromSeconds(1);
            var http = Video();
            http.Request.Headers.UserAgent = $"{i} {new string('x', 500)}";
            await Run("Videos", "GetVideoStream", http);
            await Run("Videos", "GetVideoStream", http);
        }

        Assert.Equal(ActivityLog.Capacity, Entries.Count);
        Assert.All(Entries, entry => Assert.Equal((200, 2L), (entry.Activity.Client.Length, entry.Count)));
        Assert.StartsWith("499 ", Entries[0].Activity.Client);
    }

    [Fact]
    public async Task ASignedInClientIsRecordedByNameAndAnItemThatDoesNotExistAsUnknown()
    {
        var (user, token) = _world.SignIn();
        var principal = JellyfinClaims.For(user, token);
        ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(JellyfinClaims.Client, "Swiftfin"));
        await Watch(null, principal, _world.AddItem("Hidden", _ => false));
        await Watch(item: Guid.NewGuid());
        await Watch(item: Guid.Empty);

        Assert.Equal(["Swiftfin", "a player"], Entries.Select(entry => entry.Activity.Client).OrderDescending(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        Assert.Equal(2, Entries.Single(entry => entry.Activity.Item == "Unknown item").Count);
    }

    [Fact]
    public async Task NothingSecretIsLogged()
    {
        var (user, token) = _world.SignIn();
        Remember("secret-session", user.Id, token);
        var tag = Sign(TagPurpose.Playback, user.Id, token);
        foreach (var query in new[] { null, $"api_key={token}", "playSessionId=secret-session", tag })
        {
            await Watch(query);
            await Watch(query, item: Guid.NewGuid());
        }

        _world.Get<TagSigner>().Rotate();

        var said = string.Join('\n', _world.Log.Lines.Concat(Entries.Select(entry => entry.ToString())));
        Assert.DoesNotContain(token, said);
        Assert.DoesNotContain("secret-session", said);
        Assert.DoesNotContain(tag[4..], said);
    }

    private void Remember(string session, Guid user, string token)
        => _world.Get<GrantStore>().Add(session, Grant.For(new Caller(user, Caller.Hash(token)), _film, [new MediaSourceInfo { Id = _film.ToString("N") }], _world.Clock.Now + TimeSpan.FromHours(6)));

    private string Sign(TagPurpose purpose, Guid user, string token, string name = "tag")
        => $"{name}={_world.Get<TagSigner>().Sign(purpose, new Caller(user, Caller.Hash(token)), new MediaRequest(_film, _film.ToString("N")), _world.Clock.Now + TimeSpan.FromHours(6))}&mediaSourceId={_film:N}";

    private DefaultHttpContext Video(string? query = null, Guid? item = null)
    {
        var http = _world.Request(query, ("itemId", (item ?? _film).ToString("N")));
        http.Request.Headers.UserAgent = "a player";
        return http;
    }

    private Task<int?> Watch(string? query = null, ClaimsPrincipal? user = null, Guid? item = null)
    {
        var http = Video(query, item);
        http.User = user ?? http.User;
        return Run("Videos", "GetVideoStream", http);
    }

    private Task<int?> Run(string controller, string action, HttpContext http)
        => Run(new ControllerActionDescriptor { ControllerName = controller, ActionName = action }, http);

    // The status it is refused with, or null if it is let through.
    private async Task<int?> Run(ActionDescriptor action, HttpContext http)
    {
        var context = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), action), []);
        await _world.Get<LockdownAuthorizationFilter>().OnAuthorizationAsync(context);
        return (context.Result as StatusCodeResult)?.StatusCode;
    }
}
