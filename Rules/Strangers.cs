using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Lockdown.Rules;

/// <summary>
/// Tells strangers from people who use this server, for hiding plugins. Browsers send no login with a script,
/// a picture or a settings page, so being where someone was signed in counts too.
/// </summary>
public sealed class Strangers
{
    /// <summary>How long after someone was signed in at an address nobody there is a stranger.</summary>
    public static readonly TimeSpan Remembered = TimeSpan.FromDays(1);

    private readonly KillSwitch _killSwitch;
    private readonly SettingsStore _configuration;
    private readonly CredentialResolver _resolver;
    private readonly ClientAddress _addresses;
    private readonly RecentLogins _recent;
    private readonly ILogger<Strangers> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="Strangers"/> class.
    /// </summary>
    /// <param name="killSwitch">Switches the plugin off.</param>
    /// <param name="configuration">The settings.</param>
    /// <param name="resolver">Finds out who is asking.</param>
    /// <param name="addresses">Finds out where a request comes from.</param>
    /// <param name="recent">Knows who was where.</param>
    /// <param name="logger">Logger.</param>
    public Strangers(
        KillSwitch killSwitch,
        SettingsStore configuration,
        CredentialResolver resolver,
        ClientAddress addresses,
        RecentLogins recent,
        ILogger<Strangers> logger)
    {
        _killSwitch = killSwitch;
        _configuration = configuration;
        _resolver = resolver;
        _addresses = addresses;
        _recent = recent;
        _logger = logger;
    }

    /// <summary>Gets a value indicating whether plugins are hidden from strangers.</summary>
    public bool SeeNoPlugins => _configuration.Current.HidesPlugins && !_killSwitch.IsOn;

    /// <summary>
    /// Checks whether whoever is asking is a stranger. The server itself is not, nor is anyone on the pre-login
    /// allow list.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <returns><c>true</c> if they are, or if it cannot be told.</returns>
    public async Task<bool> IsStrangerAsync(HttpContext http)
    {
        try
        {
            if (ClientAddress.IsServer(http)
                || (_addresses.Trusted(http) is { } address
                    && (_recent.Find(address, Remembered).Count > 0 || _configuration.Current.LoginNetworks.Contains(address))))
            {
                return false;
            }

            return (await _resolver.ResolveAsync(http, MediaRequest.Unknown, OpenEndpoint.Accepts).ConfigureAwait(false)).Caller is null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _logger.LogError(exception, "Could not tell whether a request is from a stranger, and hid the plugins from it");
            return true;
        }
    }
}
