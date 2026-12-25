using System.Buffers.Binary;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// The login or API key a request, grant or tag belongs to.
/// </summary>
/// <param name="UserId">The user, or an empty ID for an API key, which belongs to none.</param>
/// <param name="TokenHash">Tells the user's logins apart without keeping the token itself.</param>
public sealed record Caller(Guid UserId, ulong TokenHash)
{
    /// <summary>Gets a value indicating whether this is an API key.</summary>
    public bool IsApiKey => UserId == Guid.Empty;

    /// <summary>
    /// Reads who Jellyfin signed in.
    /// </summary>
    /// <param name="principal">The signed-in caller.</param>
    /// <returns>The caller, or <c>null</c> if nobody is signed in.</returns>
    public static Caller? From(ClaimsPrincipal principal)
    {
        if (principal.FindFirstValue(JellyfinClaims.Token) is not { Length: > 0 } token)
        {
            return null;
        }

        if (string.Equals(principal.FindFirstValue(JellyfinClaims.IsApiKey), bool.TrueString, StringComparison.OrdinalIgnoreCase))
        {
            return new Caller(Guid.Empty, Hash(token));
        }

        return Guid.TryParse(principal.FindFirstValue(JellyfinClaims.UserId), out var user) && user != Guid.Empty
            ? new Caller(user, Hash(token))
            : null;
    }

    /// <summary>
    /// Shortens a token to something that can be compared and not used.
    /// </summary>
    /// <param name="token">The token.</param>
    /// <returns>Part of its SHA-256 hash.</returns>
    public static ulong Hash(string? token)
        => BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? string.Empty)));
}
