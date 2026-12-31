using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Rules;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.Lockdown.Filters;

/// <summary>
/// Hides plugins' settings pages and pictures from strangers. The server itself answers for these, by name, so a
/// stranger gets what it says about a plugin that it does not have.
/// </summary>
public sealed class HiddenPluginPageFilter : IAsyncAuthorizationFilter
{
    private readonly ModuleRegistry _registry;
    private readonly Strangers _strangers;
    private readonly ActivityLog _activity;

    /// <summary>
    /// Initializes a new instance of the <see cref="HiddenPluginPageFilter"/> class.
    /// </summary>
    /// <param name="registry">The modules.</param>
    /// <param name="strangers">Knows who is a stranger.</param>
    /// <param name="activity">Records what an admin should know of.</param>
    public HiddenPluginPageFilter(ModuleRegistry registry, Strangers strangers, ActivityLog activity)
    {
        _registry = registry;
        _strangers = strangers;
        _activity = activity;
    }

    /// <inheritdoc />
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.ActionDescriptor is ControllerActionDescriptor action
            && _registry.Find(action.ControllerName, action.ActionName) is { Id: ModuleRegistry.PluginAssets } module
            && _strangers.SeeNoPlugins
            && await _strangers.IsStrangerAsync(context.HttpContext).ConfigureAwait(false))
        {
            _activity.Record(context.HttpContext, module, Verdict.NotFound(HiddenEndpointPolicy.Reason, null), Outcome.Blocked);
            context.Result = new NotFoundResult();
        }
    }
}
