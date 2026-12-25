using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.Lockdown.Filters;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;

namespace Jellyfin.Plugin.Lockdown.Tests;

public sealed class PublicUsersResultFilterTests : IDisposable
{
    private readonly World _world = new();
    private readonly UserDto _user = new()
    {
        Name = "viewer",
        Id = Guid.NewGuid(),
        ServerId = "server",
        ServerName = "The server",
        PrimaryImageTag = "picture",
        EnableAutoLogin = true,
        LastLoginDate = DateTime.UnixEpoch,
        LastActivityDate = DateTime.UnixEpoch,
        PrimaryImageAspectRatio = 1,
        Policy = new UserPolicy { IsAdministrator = true }
    };

    public void Dispose() => _world.Dispose();

    [Fact]
    public void TrimLeavesOnlyWhatASignInScreenShows()
    {
        var sent = Assert.IsType<UserDto[]>(Answer(ModuleMode.Trim).Value);

        // As Jellyfin writes it. Android clients cannot read a user without HasConfiguredEasyPassword.
        var json = JsonSerializer.Serialize(Assert.Single(sent), new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
        Assert.Equal(
            $$"""{"Name":"viewer","ServerId":"server","Id":"{{_user.Id}}","PrimaryImageTag":"picture","HasPassword":true,"HasConfiguredPassword":true,"HasConfiguredEasyPassword":false}""",
            json);
        // The server's own copy is left alone.
        Assert.True(_user.Policy.IsAdministrator);
    }

    [Fact]
    public void HideLeavesNothing() => Assert.Empty(Assert.IsType<UserDto[]>(Answer(ModuleMode.Hide).Value));

    [Theory]
    [InlineData(ModuleMode.Off)]
    [InlineData(ModuleMode.LogOnly)]
    public void TheOtherModesChangeNothing(ModuleMode mode) => Untouched(mode);

    [Fact]
    public void NothingChangesUntilTheSetupWizardIsFinished()
    {
        _world.Server.IsStartupWizardCompleted = false;

        Untouched(ModuleMode.Trim);
        Untouched(ModuleMode.Hide);
    }

    [Fact]
    public void NorWithTheKillSwitchOn()
    {
        Directory.CreateDirectory(_world.Paths.Folder);
        File.WriteAllText(_world.Paths.KillSwitch, string.Empty);

        Untouched(ModuleMode.Hide);
    }

    [Fact]
    public void OtherAnswersAreLeftAlone()
    {
        _world.Set(("PublicUsers", ModuleMode.Hide));
        foreach (var action in new[] { new ActionDescriptor(), new ControllerActionDescriptor { ControllerName = "User", ActionName = "GetUsers" }, new ControllerActionDescriptor { ControllerName = "Videos", ActionName = "GetVideoStream" } })
        {
            var result = new ObjectResult(new[] { _user });
            Assert.Same(result, Run(result, action).Result);
            Assert.Same(_user, Assert.Single((UserDto[])result.Value!));
        }
    }

    [Fact]
    public void AnAnswerThatCannotBeTrimmedDoesNotGoOut()
    {
        _world.Set(("PublicUsers", ModuleMode.Trim));
        IActionResult[] answers =
        [
            new ObjectResult("something else"),
            new JsonResult(new[] { _user }),
            new ObjectResult(new[] { 1 }.Select(UserDto (_) => throw new InvalidOperationException("broken")))
        ];
        foreach (var answer in answers)
        {
            Assert.Equal(503, Assert.IsType<StatusCodeResult>(Run(answer).Result).StatusCode);
        }

        _world.Settings = null!;
        Assert.Equal(503, Assert.IsType<StatusCodeResult>(Run(new ObjectResult(new[] { _user })).Result).StatusCode);
        Assert.All(_world.Log.Lines, line => Assert.StartsWith("Error: PublicUsers could not change the user list, and refused the request", line));
        Assert.Equal(4, _world.Log.Lines.Count);
    }

    private void Untouched(ModuleMode mode) => Assert.Same(_user, Assert.Single((IEnumerable<UserDto>)Answer(mode).Value!));

    private ObjectResult Answer(ModuleMode mode)
    {
        _world.Set(("PublicUsers", mode));
        // Not a list yet: Jellyfin leaves the work until the answer is written.
        return Assert.IsType<OkObjectResult>(Run(new OkObjectResult(new[] { _user }.Select(user => user))).Result);
    }

    private ResultExecutingContext Run(IActionResult result, ActionDescriptor? action = null)
    {
        var descriptor = action ?? new ControllerActionDescriptor { ControllerName = "User", ActionName = "GetPublicUsers" };
        var http = new ActionContext(_world.Request(), new RouteData(), descriptor);
        var context = new ResultExecutingContext(http, [], result, new object());
        var filter = _world.Get<PublicUsersResultFilter>();
        filter.OnResultExecuting(context);
        filter.OnResultExecuted(new ResultExecutedContext(http, [], context.Result, new object()));
        return context;
    }
}
