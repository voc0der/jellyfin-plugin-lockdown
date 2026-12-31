using System.Security.Claims;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// Reads a login or API key sent one of the ways Jellyfin 12 ignores. The official Chromecast receiver
/// still sends <c>api_key</c>.
/// </summary>
public sealed class LegacyTokenReader
{
    private const int TokenLength = 32;

    private readonly IAuthorizationContext _context;
    private readonly LoginRules _logins;

    /// <summary>
    /// Initializes a new instance of the <see cref="LegacyTokenReader"/> class.
    /// </summary>
    /// <param name="context">Finds the owner of a token.</param>
    /// <param name="logins">Finds users.</param>
    public LegacyTokenReader(IAuthorizationContext context, LoginRules logins)
    {
        _context = context;
        _logins = logins;
    }

    /// <summary>
    /// Finds the token a request carries.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The token as sent, or <c>null</c> if there is none.</returns>
    public static string? Find(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return MediaRequest.Query(request, "api_key")
            ?? Header(request, "X-Emby-Token")
            ?? Header(request, "X-MediaBrowser-Token");
    }

    /// <summary>
    /// Finds the token a request carries as <c>X-Api-Key</c>.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The token as sent, or <c>null</c> if there is none.</returns>
    public static string? FindApiKeyHeader(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Header(request, "X-Api-Key");
    }

    /// <summary>
    /// Finds who a token belongs to.
    /// </summary>
    /// <param name="token">The token as sent.</param>
    /// <returns>Its owner, signed in, or <c>null</c> if it is nobody's or theirs is a disabled account.</returns>
    public async Task<ClaimsPrincipal?> SignInAsync(string token)
    {
        // Every token Jellyfin makes looks like this. Anything else could add parts to the header.
        if (token.Length != TokenLength || !token.All(char.IsAsciiHexDigit))
        {
            return null;
        }

        // Only a client and a token: with a device or version, Jellyfin would overwrite the real
        // device's record with them.
        var request = new DefaultHttpContext().Request;
        request.Headers.Authorization = $"MediaBrowser Client=\"Lockdown\", Token=\"{token}\"";
        var login = await _context.GetAuthorizationInfo(request).ConfigureAwait(false);
        if (!login.IsAuthenticated)
        {
            return null;
        }

        if (login.IsApiKey)
        {
            return JellyfinClaims.ForApiKey(token);
        }

        return _logins.FindActive(login.UserId) is { } user ? JellyfinClaims.For(user, token) : null;
    }

    private static string? Header(HttpRequest request, string name)
        => request.Headers[name] is { Count: > 0 } values && !string.IsNullOrWhiteSpace(values[0]) ? values[0] : null;
}
