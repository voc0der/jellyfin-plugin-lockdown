using Jellyfin.Plugin.Lockdown.Modules;

namespace Jellyfin.Plugin.Lockdown.Api;

/// <summary>
/// What the plugin is doing.
/// </summary>
/// <param name="SwitchedOffBy">What switched the plugin off, or <c>null</c> if nothing did.</param>
/// <param name="HasUnknownProxy">Whether requests come through a proxy Jellyfin has not been told about.</param>
/// <param name="YourAddress">The address of whoever is asking, or <c>null</c> if it cannot be relied on.</param>
/// <param name="Modules">Every module.</param>
/// <param name="OpenEndpoints">Endpoints that ask for no login themselves and that no module covers.</param>
public sealed record LockdownStatus(
    string? SwitchedOffBy,
    bool HasUnknownProxy,
    string? YourAddress,
    IReadOnlyList<ModuleStatus> Modules,
    IReadOnlyList<EndpointStatus> OpenEndpoints);

/// <summary>
/// What an endpoint that no module covers is doing.
/// </summary>
/// <param name="Id">The name it is saved under.</param>
/// <param name="Methods">The HTTP methods it answers.</param>
/// <param name="Paths">Its paths.</param>
/// <param name="Action">The controller and action behind it.</param>
/// <param name="Source">The assembly it is in: Jellyfin's own, or a plugin's.</param>
/// <param name="RequiresLogin">Whether Lockdown asks a login for it.</param>
/// <param name="IsMissing">Whether this server does not have it, so that only its ID is known.</param>
/// <param name="Advice">Whether it can ask for a login.</param>
/// <param name="Note">Why, or nothing if it is not known.</param>
/// <param name="ShownToStrangers">Whether strangers can see it while plugins are hidden from them.</param>
public sealed record EndpointStatus(
    string Id,
    string Methods,
    IReadOnlyList<string> Paths,
    string Action,
    string Source,
    bool RequiresLogin,
    bool IsMissing,
    EndpointAdvice Advice,
    string Note,
    bool ShownToStrangers);

/// <summary>
/// What a module is doing.
/// </summary>
/// <param name="Id">The name it is saved under.</param>
/// <param name="Name">The name an admin sees.</param>
/// <param name="Description">What it covers.</param>
/// <param name="ClientImpact">What refusing requests does to clients.</param>
/// <param name="Group">The kind of endpoint.</param>
/// <param name="Modes">The modes this version can carry out.</param>
/// <param name="Mode">The mode it is in.</param>
/// <param name="HasUnusableMode">Whether the saved mode is not one of them, so that it only logs.</param>
/// <param name="MissingActions">The actions it should cover but this server does not have.</param>
public sealed record ModuleStatus(
    string Id,
    string Name,
    string Description,
    string ClientImpact,
    ModuleGroup Group,
    IReadOnlyList<ModuleMode> Modes,
    ModuleMode Mode,
    bool HasUnusableMode,
    IReadOnlyList<string> MissingActions);
