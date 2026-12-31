using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Rules;

/// <summary>
/// Open endpoints an admin has picked: anyone who is signed in may use them.
/// </summary>
public sealed class LoginRule : IModuleRule
{
    private readonly CredentialResolver _resolver;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoginRule"/> class.
    /// </summary>
    /// <param name="resolver">Finds out who is asking.</param>
    public LoginRule(CredentialResolver resolver)
    {
        _resolver = resolver;
    }

    /// <inheritdoc />
    public bool Covers(ModuleGroup group) => group is ModuleGroup.OpenEndpoints;

    /// <inheritdoc />
    public async Task<Verdict> JudgeAsync(HttpContext http, ModuleDefinition module, LockdownSettings settings)
    {
        ArgumentNullException.ThrowIfNull(module);
        var answer = await _resolver.ResolveAsync(http, MediaRequest.Unknown, module.Accepts).ConfigureAwait(false);
        return answer.Caller is null ? Verdict.Unauthorized(answer.Problem ?? "Nothing says who is asking", null) : Verdict.Allow;
    }
}
