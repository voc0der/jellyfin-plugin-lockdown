using System.Security.Claims;
using Jellyfin.Data;
using Jellyfin.Data.Queries;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// Asks Jellyfin whether a caller may use the server right now.
/// </summary>
public sealed class LoginRules
{
    private readonly IUserManager _users;
    private readonly IDeviceManager _devices;
    private readonly IAuthorizationPolicyProvider _policies;
    private readonly IAuthorizationService _authorization;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoginRules"/> class.
    /// </summary>
    /// <param name="users">The server's users.</param>
    /// <param name="devices">Their logins.</param>
    /// <param name="policies">Supplies Jellyfin's default policy.</param>
    /// <param name="authorization">Evaluates it.</param>
    public LoginRules(
        IUserManager users,
        IDeviceManager devices,
        IAuthorizationPolicyProvider policies,
        IAuthorizationService authorization)
    {
        _users = users;
        _devices = devices;
        _policies = policies;
        _authorization = authorization;
    }

    /// <summary>
    /// Holds a signed-in caller to Jellyfin's default policy, which covers remote access and the hours
    /// a user is allowed on the server.
    /// </summary>
    /// <param name="principal">The caller.</param>
    /// <returns><c>true</c> if the policy lets them in.</returns>
    public async Task<bool> AllowAsync(ClaimsPrincipal principal)
    {
        var policy = await _policies.GetDefaultPolicyAsync().ConfigureAwait(false);
        return (await _authorization.AuthorizeAsync(principal, null, policy).ConfigureAwait(false)).Succeeded;
    }

    /// <summary>
    /// Checks a login a grant or tag was made for: it must still exist, its user must not be disabled,
    /// and Jellyfin's default policy must let them in.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="caller">The login.</param>
    /// <returns><c>true</c> if it could be used to sign in now.</returns>
    public async Task<bool> StillAllowAsync(HttpContext http, Caller caller)
    {
        if (caller.IsApiKey)
        {
            // Scoped, unlike this class.
            var keys = await http.RequestServices.GetRequiredService<IAuthenticationManager>().GetApiKeys().ConfigureAwait(false);
            return keys.Any(key => Caller.Hash(key.AccessToken) == caller.TokenHash)
                && await AllowAsync(JellyfinClaims.ForApiKey()).ConfigureAwait(false);
        }

        return FindActive(caller.UserId) is { } user
            && _devices.GetDevices(new DeviceQuery { UserId = user.Id }).Items.Any(device => Caller.Hash(device.AccessToken) == caller.TokenHash)
            && await AllowAsync(JellyfinClaims.For(user)).ConfigureAwait(false);
    }

    /// <summary>
    /// Finds a user who is not disabled.
    /// </summary>
    /// <param name="userId">The user's ID.</param>
    /// <returns>The user, or <c>null</c>.</returns>
    public User? FindActive(Guid userId)
        => _users.GetUserById(userId) is { } user && !user.HasPermission(PermissionKind.IsDisabled) ? user : null;
}
