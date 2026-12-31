using System.Reflection;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Lockdown.Api;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NSubstitute.Extensions;

namespace Jellyfin.Plugin.Lockdown.Tests;

/// <summary>
/// Asking a login for endpoints that no module covers.
/// </summary>
public sealed class OpenEndpointTests : IDisposable
{
    private const string Id = "Jellyfin.Plugin.Lockdown.Tests/Calendar.GetImage";

    private readonly ControllerActionDescriptor _action = Action("GetImage", "Calendar/Image/{id}");
    private readonly World _world;

    public OpenEndpointTests()
    {
        _world = new World([_action, Action("GetImage", "Calendar/Old/{id}"), Action("GetClient", "Calendar/Client"), Action("GetHint", "Calendar/Hint", new AuthorizeAttribute())]);
    }

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task NothingIsAskedUntilAnAdminSaysSo()
    {
        Assert.Null(await _world.Ask(_action, _world.Request()));

        Require(Id);
        Assert.Equal(401, await _world.Ask(_action, _world.Request()));
        Assert.Equal(401, await _world.Ask(Action("GetImage", "Calendar/Old/{id}"), _world.Request()));
        Assert.Null(await _world.Ask(Action("GetClient", "Calendar/Client"), _world.Request()));

        Require();
        Assert.Null(await _world.Ask(_action, _world.Request()));
    }

    [Fact]
    public async Task WhoeverIsSignedInGetsIn()
    {
        Require(Id);
        var (user, token) = _world.SignIn();
        var http = _world.Request();
        http.User = JellyfinClaims.For(user, token);
        Assert.Null(await _world.Ask(_action, http));

        // As older scripts and Seerr's apps send it, and an API key.
        Assert.Null(await _world.Ask(_action, _world.Request("api_key=" + token)));
        Assert.Null(await _world.Ask(_action, _world.Request("api_key=" + _world.AddApiKey())));

        var asKey = _world.Request();
        asKey.Request.Headers["X-Api-Key"] = token;
        Assert.Null(await _world.Ask(_action, asKey));

        user.SetPermission(PermissionKind.IsDisabled, true);
        Assert.Equal(401, await _world.Ask(_action, asKey));
        Assert.Equal(401, await _world.Ask(_action, _world.Request("api_key=" + token)));
        Assert.Equal(401, await _world.Ask(_action, _world.Request("ApiKey=" + new string('0', 32))));
    }

    [Fact]
    public async Task ASignInAtTheSameAddressDoesNotCount()
    {
        var (user, token) = _world.SignIn();
        _world.Settings.AllowRecentLogins = true;
        _world.Get<RecentLogins>().Note(_world.Request().Connection.RemoteIpAddress!, new Caller(user.Id, Caller.Hash(token)));
        Require(Id);

        Assert.Equal(401, await _world.Ask(_action, _world.Request()));
    }

    [Fact]
    public async Task WhatIsRefusedIsInTheActivityTable()
    {
        Require(Id);
        await _world.Ask(_action, _world.Request());

        Assert.Equal(
            new Activity("/Calendar/Image/{id}", string.Empty, "203.0.113.7", string.Empty, "Nothing says who is asking", Outcome.Blocked),
            Assert.Single(_world.Get<ActivityLog>().Entries).Activity);
    }

    [Fact]
    public async Task ALoginThatCannotBeCheckedIsRefused()
    {
        Require(Id);
        _world.Authorization.Configure().GetAuthorizationInfo(Arg.Any<HttpRequest>()).ThrowsAsync(new InvalidOperationException("no database"));

        Assert.Equal(503, await _world.Ask(_action, _world.Request("api_key=" + new string('0', 32))));
    }

    [Fact]
    public async Task TheKillSwitchOpensItAgain()
    {
        Require(Id);
        Directory.CreateDirectory(_world.Paths.Folder);
        await File.WriteAllTextAsync(_world.Paths.KillSwitch, string.Empty, TestContext.Current.CancellationToken);

        Assert.Null(await _world.Ask(_action, _world.Request()));
    }

    [Fact]
    public async Task OneThisServerDoesNotHaveIsRememberedAndReported()
    {
        // The last asks for a login itself, so there is nothing left to do for it.
        Require("Gone/Old.Action", Id, " ", "Jellyfin.Plugin.Lockdown.Tests/Calendar.GetHint");
        await _world.Get<StartupAudit>().StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Warning: Gone/Old.Action should ask for a login, but this server does not have it. Its plugin may be gone, or have given it another name", Assert.Single(_world.Log.Lines, line => line.Contains("Gone", StringComparison.Ordinal)));
        Assert.EndsWith(" 1 other endpoints ask for no login", _world.Log.Lines[^1], StringComparison.Ordinal);

        var controller = ActivatorUtilities.CreateInstance<LockdownController>(_world.Get<IServiceProvider>());
        controller.ControllerContext.HttpContext = _world.Request();
        Assert.Equal(
            [("Gone/Old.Action", "Gone/Old.Action", true, true), ("Jellyfin.Plugin.Lockdown.Tests/Calendar.GetClient", "/Calendar/Client", false, false), (Id, "/Calendar/Image/{id} /Calendar/Old/{id}", true, false)],
            controller.GetStatus().Value!.OpenEndpoints.Select(endpoint => (endpoint.Id, string.Join(' ', endpoint.Paths), endpoint.RequiresLogin, endpoint.IsMissing)));
        Assert.Contains("Gone/Old.Action", controller.GetSettings().Value!.LoginRequired);
    }

    [Fact]
    public async Task ThePageSaysWhatIsKnownAboutAnEndpoint()
    {
        // Its plugin is gone, but it is known all the same.
        Require("Jellyfin.Plugin.SeerrProxy/SeerrProxy.ForwardApiRequest");
        await _world.Get<StartupAudit>().StartAsync(TestContext.Current.CancellationToken);
        var controller = ActivatorUtilities.CreateInstance<LockdownController>(_world.Get<IServiceProvider>());
        controller.ControllerContext.HttpContext = _world.Request();
        var endpoints = controller.GetStatus().Value!.OpenEndpoints;

        var known = Assert.Single(endpoints, endpoint => endpoint.IsMissing);
        Assert.Equal(EndpointAdvice.RequireLogin, known.Advice);
        Assert.StartsWith("Can be ticked. ", known.Note, StringComparison.Ordinal);
        Assert.All(endpoints.Where(endpoint => !endpoint.IsMissing), endpoint => Assert.Equal((EndpointAdvice.Unknown, string.Empty), (endpoint.Advice, endpoint.Note)));

        // The settings page says of each what its presets do.
        Assert.All(KnownEndpoint.All.Values, one => Assert.StartsWith(one.Advice is EndpointAdvice.RequireLogin ? "Can be ticked. " : "Keep open. ", one.Note, StringComparison.Ordinal));
    }

    [Fact]
    public void SettingsWithoutTheListAreFine()
        => Assert.Empty(LockdownSettings.From(new PluginConfiguration { LoginRequired = null! }, new ModuleRegistry()).LoginRequired);

    private static ControllerActionDescriptor Action(string name, string path, params object[] metadata)
        => new()
        {
            ControllerName = "Calendar",
            ActionName = name,
            AttributeRouteInfo = new AttributeRouteInfo { Template = path },
            EndpointMetadata = metadata,
            ControllerTypeInfo = typeof(OpenEndpointTests).GetTypeInfo()
        };

    private void Require(params string[] ids)
    {
        _world.Settings.LoginRequired = ids;
        _world.Set();
    }
}
