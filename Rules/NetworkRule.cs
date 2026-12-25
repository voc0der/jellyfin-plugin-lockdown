using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Rules;

/// <summary>
/// Pre-login endpoints: nobody can show who they are yet, so only where they are counts.
/// </summary>
public sealed class NetworkRule : IModuleRule
{
    private readonly ClientAddress _addresses;

    /// <summary>
    /// Initializes a new instance of the <see cref="NetworkRule"/> class.
    /// </summary>
    /// <param name="addresses">Finds out where a request comes from.</param>
    public NetworkRule(ClientAddress addresses)
    {
        _addresses = addresses;
    }

    /// <inheritdoc />
    public bool Covers(ModuleGroup group) => group is ModuleGroup.PreLogin;

    /// <inheritdoc />
    public Task<Verdict> JudgeAsync(HttpContext http, ModuleDefinition module, LockdownSettings settings)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(settings);
        return Task.FromResult(module.NeverRefuses(http.Request) ? Verdict.Allow : Judge(_addresses.Trusted(http), settings.LoginNetworks));
    }

    private static Verdict Judge(System.Net.IPAddress? address, NetworkList allowed)
    {
        if (allowed.IsEmpty)
        {
            return Verdict.Forbidden("The pre-login allow list is empty, so every address is outside it");
        }

        if (address is null)
        {
            return Verdict.Forbidden("It came through a proxy that Jellyfin does not know, so its real address is not known either");
        }

        return allowed.Contains(address) ? Verdict.Allow : Verdict.Forbidden("The address is not on the pre-login allow list");
    }
}
