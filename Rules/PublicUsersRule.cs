using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Rules;

/// <summary>
/// The user list: everyone gets an answer, so all there is to say is that they were sent the whole list.
/// What Trim and Hide leave out of it is the work of <see cref="Filters.PublicUsersResultFilter"/>.
/// </summary>
public sealed class PublicUsersRule : IModuleRule
{
    private static readonly Verdict _seen = Verdict.Unauthorized("Was sent the whole user list", null);

    /// <inheritdoc />
    public bool Covers(ModuleGroup group) => group is ModuleGroup.Users;

    /// <inheritdoc />
    public Task<Verdict> JudgeAsync(HttpContext http, ModuleDefinition module, LockdownSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Task.FromResult(settings.ModeOf(module) == ModuleMode.LogOnly ? _seen : Verdict.Allow);
    }
}
