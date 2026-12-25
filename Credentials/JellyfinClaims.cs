using System.Security.Claims;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;

namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// The claims Jellyfin gives a signed-in caller, copied from Jellyfin.Api, which a plugin cannot
/// reference.
/// </summary>
public static class JellyfinClaims
{
    /// <summary>The user's ID.</summary>
    public const string UserId = "Jellyfin-UserId";

    /// <summary>The name of the app.</summary>
    public const string Client = "Jellyfin-Client";

    /// <summary>The login token or API key.</summary>
    public const string Token = "Jellyfin-Token";

    /// <summary>Whether the token is an API key.</summary>
    public const string IsApiKey = "Jellyfin-IsApiKey";

    private const string Scheme = "CustomAuthentication";
    private const string Administrator = "Administrator";
    private const string User = "User";

    /// <summary>
    /// Describes a user the way Jellyfin does, so that its own rules can be applied to them.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="token">Their login token, if it is known.</param>
    /// <returns>The user, signed in.</returns>
    public static ClaimsPrincipal For(User user, string? token = null)
        => SignedIn(
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.HasPermission(PermissionKind.IsAdministrator) ? Administrator : User),
            new Claim(UserId, user.Id.ToString("N")),
            new Claim(Token, token ?? string.Empty),
            new Claim(IsApiKey, bool.FalseString));

    /// <summary>
    /// Describes an API key the way Jellyfin does.
    /// </summary>
    /// <param name="token">The key, if it is known.</param>
    /// <returns>The key's owner, signed in.</returns>
    public static ClaimsPrincipal ForApiKey(string? token = null)
        => SignedIn(
            new Claim(ClaimTypes.Role, Administrator),
            new Claim(Token, token ?? string.Empty),
            new Claim(IsApiKey, bool.TrueString));

    private static ClaimsPrincipal SignedIn(params Claim[] claims) => new(new ClaimsIdentity(claims, Scheme));
}
