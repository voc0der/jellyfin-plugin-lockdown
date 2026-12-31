using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Rules;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Lockdown.Filters;

/// <summary>
/// Runs before every action in the server, and applies the module that covers it, if one does.
/// </summary>
public sealed class LockdownAuthorizationFilter : IAsyncAuthorizationFilter
{
    private readonly ModuleRegistry _registry;
    private readonly KillSwitch _killSwitch;
    private readonly SettingsStore _configuration;
    private readonly IModuleRule[] _rules;
    private readonly ActivityLog _activity;
    private readonly ILogger<LockdownAuthorizationFilter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LockdownAuthorizationFilter"/> class.
    /// </summary>
    /// <param name="registry">The modules.</param>
    /// <param name="killSwitch">Switches the plugin off.</param>
    /// <param name="configuration">The settings.</param>
    /// <param name="rules">The rules for each kind of module.</param>
    /// <param name="activity">Records what an admin should know of.</param>
    /// <param name="logger">Logger.</param>
    public LockdownAuthorizationFilter(
        ModuleRegistry registry,
        KillSwitch killSwitch,
        SettingsStore configuration,
        IEnumerable<IModuleRule> rules,
        ActivityLog activity,
        ILogger<LockdownAuthorizationFilter> logger)
    {
        _registry = registry;
        _killSwitch = killSwitch;
        _configuration = configuration;
        _rules = rules.ToArray();
        _activity = activity;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.ActionDescriptor is not ControllerActionDescriptor action
            || (_registry.Find(action.ControllerName, action.ActionName) ?? OpenEndpoint.ModuleFor(action)) is not { } module
            || _killSwitch.IsOn)
        {
            return;
        }

        // Until the mode is known, a failure refuses the request.
        var mode = ModuleMode.Enforce;
        try
        {
            var settings = _configuration.Current;
            mode = settings.ModeOf(module);
            if (mode == ModuleMode.Off)
            {
                return;
            }

            var verdict = await _rules.Single(rule => rule.Covers(module.Group)).JudgeAsync(context.HttpContext, module, settings).ConfigureAwait(false);
            var logsOnly = mode == ModuleMode.LogOnly;
            if (verdict.Status is not { } status)
            {
                if (verdict.Reason.Length > 0 && !logsOnly)
                {
                    _activity.Record(context.HttpContext, module, verdict, Outcome.LetIn);
                }

                return;
            }

            _activity.Record(context.HttpContext, module, verdict, logsOnly ? Outcome.WouldBeBlocked : Outcome.Blocked);
            if (!logsOnly)
            {
                context.Result = new StatusCodeResult(status);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Whatever went wrong, the request must get an answer that is safe.
            if (mode == ModuleMode.LogOnly)
            {
                _logger.LogError(exception, "{Module} could not check a request, and let it through because it only logs", module.Id);
                return;
            }

            _logger.LogError(exception, "{Module} could not check a request, and refused it", module.Id);
            context.Result = new StatusCodeResult(StatusCodes.Status503ServiceUnavailable);
        }
    }
}
