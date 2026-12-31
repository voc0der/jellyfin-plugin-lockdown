using System.Net;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Lockdown.Rules;

/// <summary>
/// Works out where a request comes from, and whether that can be relied on.
/// </summary>
public sealed class ClientAddress
{
    private const string ForwardedFor = "X-Forwarded-For";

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

        var address = http.GetNormalizedRemoteIP();
        return !http.Request.Headers.ContainsKey(ForwardedFor) || IsNamedTwice(http, address) ? address : null;
    }

    // Jellyfin takes out of the header what its Known Proxies wrote, and goes by the last of that. Proxies
    // in a row that know each other all write down the caller, so the next entry is the same address again,
    // and anything before it was made up by the caller. Any other entry means that the address passed the
    // request on for someone else: it is a proxy that Jellyfin does not know.
    private static bool IsNamedTwice(HttpContext http, IPAddress address)
        => http.Request.Headers.GetCommaSeparatedValues(ForwardedFor) is [.., var last]
            && IPEndPoint.TryParse(last, out var next)
            && (next.Address.IsIPv4MappedToIPv6 ? next.Address.MapToIPv4() : next.Address).Equals(address)
            && http.RequestServices.GetRequiredService<IServerConfigurationManager>().GetNetworkConfiguration().KnownProxies.Length > 0;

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
