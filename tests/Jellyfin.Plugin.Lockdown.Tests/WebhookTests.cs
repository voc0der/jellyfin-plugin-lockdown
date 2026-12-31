using System.Net;
using System.Text;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Filters;
using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Notifications;
using Jellyfin.Plugin.Webhook;
using Jellyfin.Plugin.Webhook.Destinations;
using MediaBrowser.Common.Plugins;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Jellyfin.Plugin.Lockdown.Tests;

public sealed class WebhookTests : IDisposable
{
    private const string Page = """
        values: {
            "ItemAdded": "Item Added",
            "ItemDeleted": "Item Deleted"
        },
        """;

    private readonly World _world = new();
    private readonly List<Dictionary<string, object>> _sent = [];

    public WebhookTests()
    {
        _world.Set(("VideoStreams", ModuleMode.Enforce), ("AudioStreams", ModuleMode.LogOnly), ("Subtitles", ModuleMode.Enforce));
        _world.Webhook = new WebhookPlugin();
        _world.Sender.SendNotification(NotificationType.Generic, Arg.Do<Dictionary<string, object>>(_sent.Add), null).Returns(Task.CompletedTask);
    }

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task ABlockedRequestIsSent()
    {
        var film = _world.AddItem("Film \"One\" \\ Two\n");
        await Block(film, "Jellyfin Android TV/0.19.10 (Android 14)");

        Assert.Equal(ActivityNotifier.Quiet, await Look());

        var message = Assert.Single(_sent);
        Assert.Equal("LockdownBlocked", message["NotificationType"]);
        Assert.Equal("Blocked by Lockdown", message["Name"]);
        Assert.Equal("Warning", message["Level"]);
        Assert.Equal("The 'server'", message["ServerName"]);
        Assert.Equal("server-id", message["ServerId"]);
        Assert.Equal("12.4.0", message["ServerVersion"]);
        Assert.Equal(_world.Clock.Now.UtcDateTime, message["UtcTimestamp"]);
        Assert.Equal(_world.Clock.Now.LocalDateTime, message["Timestamp"]);
        Assert.Equal("Video streams", message["Module"]);
        Assert.Equal("Jellyfin Android TV/0.19.10 (Android 14)", message["ClientName"]);
        Assert.Equal("203.0.113.7", message["RemoteEndPoint"]);
        Assert.Equal("Film 'One' / Two ", message["Item"]);
        Assert.Equal(0, message["Others"]);
        Assert.Equal(
            $"Jellyfin Android TV/0.19.10 (Android 14) at 203.0.113.7 was refused Film 'One' / Two  (Video streams). {message["Reason"]}.",
            message["Description"]);
    }

    [Fact]
    public async Task WhatWasLetThroughIsNot()
    {
        await _world.Ask("Audio", "GetAudioStream", Request(_world.AddItem("Song"), "app"));

        Assert.Single(_world.Get<ActivityLog>().Entries);
        Assert.Equal(ActivityNotifier.Interval, await Look());
        Assert.Empty(_sent);
    }

    [Theory]
    [InlineData("<b>@everyone</b> `x` *y* [z](https://evil.example/?a=\"b\")", "beveryone/b x y z(https//evil.example/ab)")]
    [InlineData("\"\u0007\"", "An unnamed client")]
    [InlineData("", "An unnamed client")]
    public async Task AStrangerCannotFormatTheMessage(string client, string shown)
    {
        await Block(_world.AddItem("Film"), client);
        await Look();

        Assert.Equal(shown, Assert.Single(_sent)["ClientName"]);
    }

    [Fact]
    public async Task SeveralAreOneMessage()
    {
        var film = _world.AddItem("Film");
        await Block(film, "one");
        await Block(film, "two");
        await Look();
        Assert.Equal(1, _sent[0]["Others"]);
        Assert.EndsWith(" 1 other kind of request was blocked too.", (string)_sent[0]["Description"], StringComparison.Ordinal);

        foreach (var client in new[] { "three", "four", "five" })
        {
            await Block(film, client);
        }

        await Look();
        Assert.Equal(2, _sent[1]["Others"]);
        Assert.EndsWith(" 2 other kinds of request were blocked too.", (string)_sent[1]["Description"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSameTroubleIsSentOnceADay()
    {
        await Block(_world.AddItem("Film"), "tv");
        await Look();

        _world.Clock.Now += ActivityNotifier.Reminder - TimeSpan.FromMinutes(1);
        await Block(_world.AddItem("Another film"), "tv");
        Assert.Equal(ActivityNotifier.Interval, await Look());
        Assert.Single(_sent);

        // Nothing new was blocked, so there is nothing to remind anyone of.
        _world.Clock.Now += TimeSpan.FromMinutes(2);
        Assert.Equal(ActivityNotifier.Interval, await Look());
        Assert.Single(_sent);

        await Block(_world.AddItem("A third film"), "tv");
        await Look();
        Assert.Equal(2, _sent.Count);
    }

    [Fact]
    public async Task APlayerLetInIsSentToo()
    {
        var film = _world.AddItem("Film");
        SomeoneWasSignedIn();
        await LetIn("Videos", "GetVideoStream", film);
        await LetIn("Subtitle", "GetSubtitle", film);

        Assert.Equal(ActivityNotifier.Interval, await Look());
        Assert.Equal(ActivityNotifier.Quiet, await Look(Outcome.LetIn));

        var message = Assert.Single(_sent);
        Assert.Equal("LockdownLetIn", message["NotificationType"]);
        Assert.Equal("Let in by Lockdown", message["Name"]);
        Assert.Equal("Information", message["Level"]);
        Assert.Equal(1, message["Others"]);
        Assert.Equal(
            "VLC/3.0.21 LibVLC/3.0.21 at 203.0.113.7 was given Film (Video streams). Nothing says who is asking, but alice was signed in at this address. 1 other kind of request was let in too.",
            message["Description"]);

        // Another film is no news.
        await LetIn("Videos", "GetVideoStream", _world.AddItem("Another film"));
        Assert.Equal(ActivityNotifier.Interval, await Look(Outcome.LetIn));
        Assert.Single(_sent);
    }

    [Fact]
    public async Task APlayerLetInDoesNotHoldUpWhatWasBlocked()
    {
        var film = _world.AddItem("Film");
        SomeoneWasSignedIn();
        await LetIn("Videos", "GetVideoStream", film);
        var refused = Request(film, "tv");
        refused.Request.QueryString = new QueryString("?tag=wrong");
        Assert.Equal(StatusCodes.Status401Unauthorized, await _world.Ask("Videos", "GetVideoStream", refused));

        await Look(Outcome.LetIn);
        await Look();

        Assert.Equal(["Let in by Lockdown", "Blocked by Lockdown"], _sent.Select(message => message["Name"]));
    }

    [Fact]
    public async Task ARequestWithoutAnItemNamesTheModule()
    {
        _world.Set(("PasswordLogin", ModuleMode.RestrictToNetworks));
        Assert.Equal(StatusCodes.Status403Forbidden, await _world.Ask("User", "AuthenticateUserByName", _world.Request()));
        await Look();

        Assert.Contains(" was refused Password sign-in. ", (string)Assert.Single(_sent)["Description"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutWebhookNothingHappens()
    {
        _world.Webhook = null;
        await Block(_world.AddItem("Film"), "tv");

        Assert.Equal(ActivityNotifier.Interval, await Look());
        Assert.Empty(_sent);
        Assert.DoesNotContain(_world.Log.Lines, line => line.StartsWith("Warning", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AWebhookLockdownDoesNotKnowIsLeftAlone()
    {
        _world.Webhook = Substitute.For<IPlugin>();
        await Block(_world.AddItem("Film"), "tv");

        Assert.Equal(ActivityNotifier.Quiet, await Look());
        Assert.Empty(_sent);
        Assert.Contains("Warning: Could not send an alert through the Webhook plugin This version of the Webhook plugin cannot be used by Lockdown.", _world.Log.Lines);
    }

    [Fact]
    public async Task AFailureIsLoggedAndBlockingGoesOn()
    {
        _world.Sender.SendNotification(default, default!, default).ThrowsAsyncForAnyArgs(new HttpRequestException("no answer"));
        await Block(_world.AddItem("Film"), "tv");

        Assert.Equal(ActivityNotifier.Quiet, await Look());
        Assert.Contains("Warning: Could not send an alert through the Webhook plugin no answer", _world.Log.Lines);
        await Block(_world.AddItem("Film"), "tv");
    }

    [Fact]
    public async Task ItLooksByItselfUntilTheServerStops()
    {
        var told = new TaskCompletionSource();
        _world.Sender.WhenForAnyArgs(sender => sender.SendNotification(default, default!, default)).Do(_ => told.TrySetResult());
        await Block(_world.AddItem("Film"), "tv");
        var notifier = _world.Get<ActivityNotifier>();

        await notifier.StartAsync(TestContext.Current.CancellationToken);
        await told.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await notifier.StopAsync(TestContext.Current.CancellationToken);

        Assert.True(notifier.ExecuteTask!.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task WebhooksPageOffersTheEvent()
    {
        var answer = Assert.IsType<ContentResult>(await Open("webhook.js"));

        Assert.Equal("text/javascript", answer.ContentType);
        Assert.Equal(Page.Replace("\"ItemAdded\"", "\"Generic\": \"Plugin Alerts\", \"ItemAdded\"", StringComparison.Ordinal), answer.Content);
    }

    [Theory]
    [InlineData("a page with no list")]
    [InlineData("values: { \"Generic\": \"Generic\", \"ItemAdded\": \"Item Added\" }")]
    public void APageLockdownDoesNotKnowIsLeftAsItIs(string script) => Assert.Equal(script, WebhookPageFilter.AddEvent(script));

    [Fact]
    public async Task OtherPagesAreLeftAlone()
    {
        Assert.IsType<FileStreamResult>(await Open("Webhook"));
        Assert.IsType<FileStreamResult>(await Open("Webhook.js", new ControllerActionDescriptor { ControllerName = "Dashboard", ActionName = "GetConfigurationPages" }));
        Assert.IsType<FileStreamResult>(await Open("Webhook.js", new ActionDescriptor()));

        Directory.CreateDirectory(_world.Paths.Folder);
        await File.WriteAllTextAsync(_world.Paths.KillSwitch, string.Empty, TestContext.Current.CancellationToken);
        Assert.IsType<FileStreamResult>(await Open("Webhook.js"));
    }

    private Task<TimeSpan> Look(Outcome outcome = Outcome.Blocked)
    {
        _world.Clock.Now += TimeSpan.FromSeconds(1);
        return _world.Get<ActivityNotifier>().LookAsync(outcome);
    }

    private DefaultHttpContext Request(Guid item, string client)
    {
        var http = _world.Request(null, ("itemId", item.ToString()));
        http.Request.Headers.UserAgent = client;
        return http;
    }

    private void SomeoneWasSignedIn()
    {
        var (user, token) = _world.SignIn("alice");
        _world.Settings.AllowRecentLogins = true;
        _world.Set(("VideoStreams", ModuleMode.Enforce), ("Subtitles", ModuleMode.Enforce));
        _world.Get<RecentLogins>().Note(IPAddress.Parse("203.0.113.7"), new Caller(user.Id, Caller.Hash(token)));
    }

    private async Task LetIn(string controller, string action, Guid item)
        => Assert.Null(await _world.Ask(controller, action, Request(item, "VLC/3.0.21 LibVLC/3.0.21")));

    private async Task Block(Guid item, string client)
        => Assert.Equal(StatusCodes.Status401Unauthorized, await _world.Ask("Videos", "GetVideoStream", Request(item, client)));

    private async Task<IActionResult> Open(string name, ActionDescriptor? action = null)
    {
        var page = new FileStreamResult(new MemoryStream(Encoding.UTF8.GetBytes(Page)), "text/javascript");
        action ??= new ControllerActionDescriptor { ControllerName = "Dashboard", ActionName = "GetDashboardConfigurationPage" };
        var context = new ResultExecutingContext(new ActionContext(_world.Request("name=" + name), new RouteData(), action), [], page, new object());
        var sent = false;
        await _world.Get<WebhookPageFilter>().OnResultExecutionAsync(context, () =>
        {
            sent = true;
            return Task.FromResult(new ResultExecutedContext(context, [], context.Result, context.Controller));
        });
        Assert.True(sent);
        return context.Result;
    }
}
