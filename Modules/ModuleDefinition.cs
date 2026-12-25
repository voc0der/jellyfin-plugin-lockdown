using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Lockdown.Credentials;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Modules;

/// <summary>
/// A controller action, by name: a plugin cannot reference Jellyfin's API assembly, and URL text is
/// easy to disguise with a base URL, casing or encoding.
/// </summary>
/// <param name="Controller">The controller's name, without the word Controller.</param>
/// <param name="Action">The action's name.</param>
public readonly record struct ModuleAction(string Controller, string Action);

/// <summary>
/// A group of endpoints that can be protected on its own. Adding one here is all it takes to add a
/// module: the filter, the settings page and the startup audit read these.
/// </summary>
public sealed record ModuleDefinition
{
    /// <summary>Gets the name the module is saved under.</summary>
    public required string Id { get; init; }

    /// <summary>Gets the name an admin sees.</summary>
    public required string Name { get; init; }

    /// <summary>Gets what the module covers.</summary>
    public required string Description { get; init; }

    /// <summary>Gets what refusing requests is known to do to clients.</summary>
    public required string ClientImpact { get; init; }

    /// <summary>Gets the kind of endpoint.</summary>
    public required ModuleGroup Group { get; init; }

    /// <summary>Gets the actions covered.</summary>
    public required IReadOnlyList<ModuleAction> Actions { get; init; }

    /// <summary>Gets the modes this version can carry out.</summary>
    public required IReadOnlyList<ModuleMode> Modes { get; init; }

    /// <summary>Gets the mode until an admin picks one.</summary>
    public ModuleMode Default { get; init; } = ModuleMode.Off;

    /// <summary>Gets what a caller may identify themselves with.</summary>
    public CredentialKinds Accepts { get; init; } = CredentialKinds.Login | CredentialKinds.LegacyToken;

    /// <summary>Gets how to tell what a request will be served.</summary>
    public Func<HttpRequest, MediaRequest> Locate { get; init; } = _ => MediaRequest.Unknown;

    /// <summary>Gets the permission a user needs for what the module covers, if there is one.</summary>
    public PermissionKind? Permission { get; init; }

    /// <summary>Gets a value indicating whether Jellyfin asks this of itself, with no login.</summary>
    public bool ServesItself { get; init; }

    /// <summary>
    /// Gets a value indicating whether Jellyfin Web needs this to sign in, so that an admin who keeps
    /// their own address out cannot get back to the settings.
    /// </summary>
    public bool LocksOut { get; init; }

    /// <summary>Gets how to recognise a request that is never refused.</summary>
    public Func<HttpRequest, bool> NeverRefuses { get; init; } = _ => false;

    /// <summary>Gets how to tell which picture a request asks for, or <c>null</c> if the module covers none.</summary>
    public Func<HttpRequest, ImageRequest>? LocateImage { get; init; }
}
