using System.Net;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Rules;

/// <summary>
/// Works out where a request comes from, and whether that can be relied on.
/// </summary>
public sealed class ClientAddress
{
    // What a proxy adds. Jellyfin takes the X-Forwarded headers out if it knows the proxy, and leaves
    // X-Original ones in their place.
    private static readonly string[] _forwarding = ["Forwarded", "Via", "X-Forwarded-", "X-Original-", "X-Real-IP"];

    private readonly IServerConfigurationManager _configuration;
    private volatile bool _sawForwarded;

    /// <summary>
    /// Initializes a new instance of the <see cref="ClientAddress"/> class.
    /// </summary>
    /// <param name="configuration">Jellyfin's settings.</param>
    public ClientAddress(IServerConfigurationManager configuration)
    {
        _configuration = configuration;
    }

    /// <summary>
    /// Gets a value indicating whether requests come through a proxy that Jellyfin has not been told
    /// about, which makes everyone seem to be at the proxy's address.
    /// </summary>
    public bool HasUnknownProxy => _sawForwarded && _configuration.GetNetworkConfiguration().KnownProxies.Length == 0;

    /// <summary>
    /// Gets the address to hold against a list of networks.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <returns>The address, or <c>null</c> if it may be a proxy's and not the caller's.</returns>
    public IPAddress? Trusted(HttpContext http)
    {
        var address = Of(http);
        if (address is null)
        {
            _sawForwarded = true;
        }

        return address;
    }

    /// <summary>
    /// Gets where a request comes from, like <see cref="Trusted"/>, without remembering how it came.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <returns>The address, or <c>null</c> if it may be a proxy's and not the caller's.</returns>
    public static IPAddress? Of(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);

        // Jellyfin takes out of this header what it believes. Anything left is either from a proxy it
        // does not know or made up by the caller.
        return http.Request.Headers.ContainsKey("X-Forwarded-For") ? null : http.GetNormalizedRemoteIP();
    }

    /// <summary>
    /// Checks whether a request comes from the server itself, by loopback or by an address of its own,
    /// and not through a proxy that runs there.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool IsServer(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);

        // There is no address on a Unix socket, which only a proxy uses.
        return http.Connection.RemoteIpAddress is { } remote
            && (IPAddress.IsLoopback(remote) || remote.Equals(http.Connection.LocalIpAddress))
            && !http.Request.Headers.Keys.Any(name => _forwarding.Any(header => name.StartsWith(header, StringComparison.OrdinalIgnoreCase)));
    }
}
