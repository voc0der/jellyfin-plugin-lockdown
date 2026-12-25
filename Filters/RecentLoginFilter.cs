using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Rules;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Lockdown.Filters;

/// <summary>
/// Notes where signed-in users are, if an admin lets others at the same address in on their account.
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

        try
        {
            // An API key may see everything, and whoever holds it is a program: it vouches for nobody.
            var http = context.HttpContext;
            if (_configuration.Current.RecentLoginWindow is not null
                && Caller.From(http.User) is { IsApiKey: false } caller
                && _addresses.Trusted(http) is { } address)
            {
                _recent.Note(address, caller);
            }
        }
#pragma warning disable CA1031 // This sees every request to the server, and none may fail because of it.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _logger.LogError(exception, "Could not note where a user is signed in. Players that send no login may be refused");
        }
    }

    /// <inheritdoc />
    public void OnResourceExecuted(ResourceExecutedContext context)
    {
        // Nothing to do once there is an answer.
    }
}
