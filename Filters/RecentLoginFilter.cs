using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Rules;
using MediaBrowser.Controller.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Lockdown.Filters;

/// <summary>
/// Notes where signed-in users are, if an admin lets others at the same address in on their account, or hides
/// plugins from everyone else.
/// </summary>
public sealed class RecentLoginFilter : IResourceFilter
{
    private readonly SettingsStore _configuration;
    private readonly ClientAddress _addresses;
    private readonly RecentLogins _recent;
    private readonly ILogger<RecentLoginFilter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecentLoginFilter"/> class.
    /// </summary>
    /// <param name="configuration">The settings.</param>
    /// <param name="addresses">Finds out where a request comes from.</param>
    /// <param name="recent">Keeps who was where.</param>
    /// <param name="logger">Logger.</param>
    public RecentLoginFilter(SettingsStore configuration, ClientAddress addresses, RecentLogins recent, ILogger<RecentLoginFilter> logger)
    {
        _configuration = configuration;
        _addresses = addresses;
        _recent = recent;
        _logger = logger;
    }

    /// <inheritdoc />
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Note(context.HttpContext, () => Caller.From(context.HttpContext.User));
    }

    /// <inheritdoc />
    public void OnResourceExecuted(ResourceExecutedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Whoever has just signed in, in whichever way: a page they are sent to next asks with no login.
        if (context.Result is ObjectResult { Value: AuthenticationResult { User: { } user, AccessToken: { Length: > 0 } token } })
        {
            Note(context.HttpContext, () => new Caller(user.Id, Caller.Hash(token)));
        }
    }

    private void Note(HttpContext http, Func<Caller?> who)
    {
        try
        {
            // An API key may see everything, and whoever holds it is a program: it vouches for nobody.
            if (_configuration.Current is { RecentLoginWindow: not null } or { HidesPlugins: true }
                && who() is { IsApiKey: false } caller
                && _addresses.Trusted(http) is { } address)
            {
                _recent.Note(address, caller);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // This sees every request to the server, and none may fail because of it.
            _logger.LogError(exception, "Could not note where a user is signed in. Players that send no login may be refused");
        }
    }
}
