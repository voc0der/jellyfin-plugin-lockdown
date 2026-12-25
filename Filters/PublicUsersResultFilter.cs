using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Lockdown.Filters;

/// <summary>
/// Leaves things out of the list of users Jellyfin gives to anyone who asks.
/// </summary>
public sealed class PublicUsersResultFilter : IResultFilter
{
    private readonly ModuleRegistry _registry;
    private readonly KillSwitch _killSwitch;
    private readonly SettingsStore _configuration;
    private readonly IServerConfigurationManager _server;
    private readonly ILogger<PublicUsersResultFilter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PublicUsersResultFilter"/> class.
    /// </summary>
    /// <param name="registry">The modules.</param>
    /// <param name="killSwitch">Switches the plugin off.</param>
    /// <param name="configuration">The settings.</param>
    /// <param name="server">The server's own settings.</param>
    /// <param name="logger">Logger.</param>
    public PublicUsersResultFilter(
        ModuleRegistry registry,
        KillSwitch killSwitch,
        SettingsStore configuration,
        IServerConfigurationManager server,
        ILogger<PublicUsersResultFilter> logger)
    {
        _registry = registry;
        _killSwitch = killSwitch;
        _configuration = configuration;
        _server = server;
        _logger = logger;
    }

    /// <inheritdoc />
    public void OnResultExecuting(ResultExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.ActionDescriptor is not ControllerActionDescriptor action
            || _registry.Find(action.ControllerName, action.ActionName) is not { Group: ModuleGroup.Users } module
            || _killSwitch.IsOn)
        {
            return;
        }

        try
        {
            var mode = _configuration.Current.ModeOf(module);

            // The setup wizard reads the whole list to find the first user.
            if (mode is ModuleMode.Off or ModuleMode.LogOnly || !_server.Configuration.IsStartupWizardCompleted)
            {
                return;
            }

            if (context.Result is not ObjectResult { Value: IEnumerable<UserDto> users } result)
            {
                throw new InvalidOperationException("The answer is not a list of users");
            }

            result.Value = mode == ModuleMode.Trim ? users.Select(Trim).ToArray() : Array.Empty<UserDto>();
        }
#pragma warning disable CA1031 // Whatever went wrong, the list as it was must not go out.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _logger.LogError(exception, "{Module} could not change the user list, and refused the request", module.Id);
            context.Result = new StatusCodeResult(StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <inheritdoc />
    public void OnResultExecuted(ResultExecutedContext context)
    {
    }

    // A list of what stays, so that anything a later Jellyfin adds is left out. A new object fills in
    // an empty policy and preferences, which a client could take for the user's real ones.
    // HasConfiguredEasyPassword says nothing, and goes out as false: Android clients cannot read a user
    // without it.
#pragma warning disable CS0618 // Jellyfin still sends these two, and older clients read them.
    private static UserDto Trim(UserDto user) => new()
    {
        Name = user.Name,
        Id = user.Id,
        ServerId = user.ServerId,
        PrimaryImageTag = user.PrimaryImageTag,
        HasPassword = user.HasPassword,
        HasConfiguredPassword = user.HasConfiguredPassword,
        Configuration = null,
        Policy = null
    };
#pragma warning restore CS0618
}
