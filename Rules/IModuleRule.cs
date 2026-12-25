using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Rules;

/// <summary>
/// Decides whether a request to one kind of endpoint is let through.
/// </summary>
public interface IModuleRule
{
    /// <summary>
    /// Checks whether this rule is the one for a kind of endpoint.
    /// </summary>
    /// <param name="group">The kind.</param>
    /// <returns><c>true</c> if it is.</returns>
    bool Covers(ModuleGroup group);

    /// <summary>
    /// Judges a request. What becomes of the verdict depends on the module's mode, which is not the
    /// rule's concern.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="module">The module that covers it.</param>
    /// <param name="settings">The settings.</param>
    /// <returns>The verdict.</returns>
    Task<Verdict> JudgeAsync(HttpContext http, ModuleDefinition module, LockdownSettings settings);
}
