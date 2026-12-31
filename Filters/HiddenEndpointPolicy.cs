using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Rules;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;

namespace Jellyfin.Plugin.Lockdown.Filters;

/// <summary>
/// Hides plugins' endpoints from strangers. It takes them out while the server looks for what answers an address,
/// so that a stranger gets the same answer as for an address that nothing has.
/// </summary>
/// <remarks>
/// It also takes out the server's "405 Method Not Allowed". That one lists the methods an address does answer, so
/// it says that there is something.
/// </remarks>
public sealed class HiddenEndpointPolicy : MatcherPolicy, IEndpointSelectorPolicy
{
    /// <summary>Why a request got nothing, for the activity table.</summary>
    public const string Reason = "Plugins are hidden from strangers";

    private readonly Strangers _strangers;
    private readonly SettingsStore _configuration;
    private readonly ActivityLog _activity;

    /// <summary>
    /// Initializes a new instance of the <see cref="HiddenEndpointPolicy"/> class.
    /// </summary>
    /// <param name="strangers">Knows who is a stranger.</param>
    /// <param name="configuration">The settings.</param>
    /// <param name="activity">Records what an admin should know of.</param>
    public HiddenEndpointPolicy(Strangers strangers, SettingsStore configuration, ActivityLog activity)
    {
        _strangers = strangers;
        _configuration = configuration;
        _activity = activity;
    }

    /// <inheritdoc />
    public override int Order => int.MaxValue;

    /// <inheritdoc />
    public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints.Any(endpoint => IsRefusal(endpoint) || PluginAction(endpoint) is not null);
    }

    /// <inheritdoc />
    public async Task ApplyAsync(HttpContext httpContext, CandidateSet candidates)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(candidates);
        if (!_strangers.SeeNoPlugins || !await _strangers.IsStrangerAsync(httpContext).ConfigureAwait(false))
        {
            return;
        }

        for (var i = 0; i < candidates.Count; i++)
        {
            var endpoint = candidates[i].Endpoint;
            var action = PluginAction(endpoint);
            if (!candidates.IsValidCandidate(i)
                || (action is null ? !IsRefusal(endpoint) : _configuration.Current.ShowsToStrangers(OpenEndpoint.IdOf(action))))
            {
                continue;
            }

            candidates.SetValidity(i, false);

            // One that asks for a login itself would have refused a stranger anyway.
            if (action is not null && OpenEndpoint.ModuleFor(action) is { } module)
            {
                _activity.Record(httpContext, module, Verdict.NotFound(Reason, null), Outcome.Blocked);
            }
        }
    }

    // ASP.NET makes these up where only the method, or the kind of content, is wrong. They have no route.
    private static bool IsRefusal(Endpoint endpoint) => endpoint is not RouteEndpoint;

    private static ControllerActionDescriptor? PluginAction(Endpoint endpoint)
        => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action && OpenEndpoint.IsFromPlugin(action) ? action : null;
}
