using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Lockdown.Api;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Lockdown.Tests;

public class StartupAuditTests
{
    [Fact]
    public async Task AServerWithEveryActionPassesTheAudit()
    {
        using var world = new World(Everything());
        var audit = await Audit(world);

        Assert.All(world.Get<ModuleRegistry>().All, module => Assert.Empty(audit.MissingFrom(module)));
        Assert.Empty(audit.OpenEndpoints);
        Assert.Equal(
            "Information: Lockdown is refusing requests to nothing, and logging VideoStreams, AudioStreams, Subtitles, Attachments. 0 other endpoints ask for no login",
            Assert.Single(world.Log.Lines));
    }

    [Fact]
    public async Task AnActionTheServerNoLongerHasIsReported()
    {
        using var world = new World(Everything().Where(action => ((ControllerActionDescriptor)action).ActionName != "GetVideoStreamByContainer").ToArray());
        await Audit(world);

        Assert.Contains("Warning: Video streams is NOT PROTECTING everything it should: this version of Jellyfin has no Videos.GetVideoStreamByContainer", world.Log.Lines);
        var status = Controller(world).GetStatus().Value!;
        Assert.Equal(["Videos: GetVideoStreamByContainer"], status.Modules.Single(module => module.Id == "VideoStreams").MissingActions);
        Assert.Empty(status.Modules.Single(module => module.Id == "AudioStreams").MissingActions);
    }

    [Fact]
    public async Task OpenEndpointsNoModuleCoversAreListedWithWhereTheyComeFrom()
    {
        ActionDescriptor[] others =
        [
            Action("Other", "Open", "Other/Open", "GET", "HEAD"),
            Action("Other", "Protected", "Other/Protected", new AuthorizeAttribute()),
            Action("Other", "Reopened", "Other/Reopened", new AuthorizeAttribute(), new AllowAnonymousAttribute()),

            // One action with two paths, and one path that has an action for each method.
            Action("Other", "Twice", "Other/b", "GET"),
            Action("Other", "Twice", "Other/a", "GET", "POST"),

            // What ASP.NET makes of a class that is only named like a controller.
            new ControllerActionDescriptor { ControllerName = "Limit", ActionName = "Apply", EndpointMetadata = [], ControllerTypeInfo = typeof(StartupAuditTests).GetTypeInfo() },
            new()
        ];
        using var world = new World([.. Everything(), .. others]);

        Assert.Equal(
            [
                ("Jellyfin.Plugin.Lockdown.Tests/Other.Twice", "GET, POST", "/Other/a /Other/b", "Other: Twice", "Jellyfin.Plugin.Lockdown.Tests"),
                ("Jellyfin.Plugin.Lockdown.Tests/Other.Open", "GET, HEAD", "/Other/Open", "Other: Open", "Jellyfin.Plugin.Lockdown.Tests"),
                ("Jellyfin.Plugin.Lockdown.Tests/Other.Reopened", string.Empty, "/Other/Reopened", "Other: Reopened", "Jellyfin.Plugin.Lockdown.Tests")
            ],
            (await Audit(world)).OpenEndpoints.Select(endpoint => (endpoint.Id, endpoint.Methods, string.Join(' ', endpoint.Paths), endpoint.Action, endpoint.Source)));
    }

    [Fact]
    public async Task ASavedModeThisVersionDoesNotHaveIsReported()
    {
        using var world = new World(Everything());
        world.Set(("PasswordLogin", ModuleMode.Enforce), ("VideoStreams", ModuleMode.Enforce));
        await Audit(world);

        Assert.StartsWith("Warning: PasswordLogin is NOT PROTECTING", world.Log.Lines[0]);
        Assert.Contains("refusing requests to VideoStreams, and logging", world.Log.Lines[1]);
        Assert.True(Controller(world).GetStatus().Value!.Modules.Single(module => module.Id == "PasswordLogin").HasUnusableMode);
    }

    [Fact]
    public async Task AnAllowListWithNobodyOnItIsReported()
    {
        using var world = new World(Everything());
        world.Set(("ServerInfo", ModuleMode.RestrictToNetworks));
        await Audit(world);
        Assert.StartsWith("Warning: The pre-login allow list is empty, but some modules answer nobody else", world.Log.Lines[0]);
        Assert.Equal(2, world.Log.Lines.Count);

        world.Settings.LoginNetworks = ["10.0.0.0/8"];
        world.Set(("ServerInfo", ModuleMode.RestrictToNetworks));
        await Audit(world);
        Assert.Equal(3, world.Log.Lines.Count);
    }

    [Fact]
    public async Task TheFolderForTheKillSwitchIsThereAfterStartup()
    {
        using var world = new World(Everything());
        Assert.False(Directory.Exists(world.Paths.Folder));
        await Audit(world);

        Assert.True(Directory.Exists(world.Paths.Folder));
    }

    [Fact]
    public async Task JellyfinStartsEvenIfThatFolderCannotBeCreated()
    {
        using var world = new World(Everything());
        await File.WriteAllTextAsync(world.Paths.Folder, "in the way", TestContext.Current.CancellationToken);
        await Audit(world);

        Assert.StartsWith($"Warning: Could not create {world.Paths.Folder}.", world.Log.Lines[0]);
        Assert.StartsWith("Information: Lockdown is refusing requests to", world.Log.Lines[^1]);
    }

    [Fact]
    public async Task ASwitchedOffPluginSaysSoAtStartup()
    {
        using var world = new World(Everything());
        Directory.CreateDirectory(world.Paths.Folder);
        await File.WriteAllTextAsync(world.Paths.KillSwitch, string.Empty, TestContext.Current.CancellationToken);
        await Audit(world);

        Assert.StartsWith("Warning: Lockdown is SWITCHED OFF", Assert.Single(world.Log.Lines));
        Assert.NotNull(Controller(world).GetStatus().Value!.SwitchedOffBy);
    }

    [Fact]
    public void EveryEndpointOfThePluginItselfIsForAdministrators()
    {
        Assert.Equal("RequiresElevation", typeof(LockdownController).GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.DoesNotContain(typeof(LockdownController).GetMethods(), method => method.GetCustomAttributes().OfType<IAllowAnonymous>().Any());
    }

    [Fact]
    public async Task TheStatusHasEverythingTheSettingsPageReads()
    {
        using var world = new World([.. Everything(), Action("Other", "Open", "Other/Open", "GET")]);
        await Audit(world);
        var status = JsonSerializer.SerializeToElement(Controller(world).GetStatus().Value);
        var module = status.GetProperty("Modules").EnumerateArray().First();
        var endpoint = status.GetProperty("OpenEndpoints").EnumerateArray().First();

        await using var stream = typeof(Plugin).Assembly.GetManifestResourceStream("Jellyfin.Plugin.Lockdown.Configuration.configPage.html")!;
        using var reader = new StreamReader(stream);
        var page = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
        foreach (var (name, element) in new[] { ("status", status), ("module", module), ("endpoint", endpoint) })
        {
            var read = Regex.Matches(page, $@"\b{name}\.([A-Z]\w+)").Select(match => match.Groups[1].Value).Distinct().ToArray();
            Assert.NotEmpty(read);
            Assert.All(read, property => Assert.True(element.TryGetProperty(property, out _), $"{name}.{property}"));
        }
    }

    [Fact]
    public void SettingsAreCheckedAndThenSaved()
    {
        using var world = new World();
        var controller = Controller(world);

        var refused = Assert.IsType<BadRequestObjectResult>(controller.SaveSettings(new PluginConfiguration { GrantHours = 0 }));
        Assert.Contains("between 1 and 168", Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<string>>(refused.Value)));
        Assert.Equal(6, controller.GetSettings().Value!.GrantHours);

        Assert.IsType<NoContentResult>(controller.SaveSettings(new PluginConfiguration { GrantHours = 7 }));
        Assert.Equal(7, controller.GetSettings().Value!.GrantHours);
    }

    [Fact]
    public void AnAdminIsToldWhereTheyAreIfThatIsKnown()
    {
        using var world = new World();
        var controller = Controller(world);
        Assert.Equal("203.0.113.7", controller.GetStatus().Value!.YourAddress);

        controller.Request.Headers["X-Forwarded-For"] = "10.0.0.1";
        Assert.Null(controller.GetStatus().Value!.YourAddress);
    }

    [Fact]
    public void ANewKeyAlsoForgetsWhoWasLetThrough()
    {
        using var world = new World();
        var settings = world.Get<SettingsStore>().Current;
        world.Get<DecisionCache>().Add("key", settings, null);

        Assert.IsType<NoContentResult>(Controller(world).RotateKey());

        Assert.False(world.Get<DecisionCache>().Has("key", settings));
        Assert.True(File.Exists(world.Paths.SigningKey));
    }

    [Fact]
    public void ActivityIsPassedOn()
    {
        using var world = new World();
        var result = Assert.IsType<OkObjectResult>(Controller(world).GetActivity().Result);

        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<ActivityEntry>>(result.Value));
    }

    private static LockdownController Controller(World world)
    {
        var controller = ActivatorUtilities.CreateInstance<LockdownController>(world.Get<IServiceProvider>());
        controller.ControllerContext.HttpContext = world.Request();
        return controller;
    }

    private static async Task<StartupAudit> Audit(World world)
    {
        var audit = world.Get<StartupAudit>();
        await audit.StartAsync(TestContext.Current.CancellationToken);
        await audit.StopAsync(TestContext.Current.CancellationToken);
        return audit;
    }

    private static ActionDescriptor[] Everything()
        => new ModuleRegistry().All.SelectMany(module => module.Actions).Select(action => Action(action.Controller, action.Action, action.Action)).ToArray();

    private static ActionDescriptor Action(string controller, string name, string route, params string[] methods)
    {
        var action = Action(controller, name, route, Array.Empty<object>());
        action.ActionConstraints = [new HttpMethodActionConstraint(methods.Length > 0 ? methods : ["GET"])];
        return action;
    }

    private static ActionDescriptor Action(string controller, string name, string route, params object[] metadata)
        => new ControllerActionDescriptor
        {
            ControllerName = controller,
            ActionName = name,
            AttributeRouteInfo = new AttributeRouteInfo { Template = route },
            EndpointMetadata = metadata,
            ControllerTypeInfo = typeof(StartupAuditTests).GetTypeInfo()
        };
}
