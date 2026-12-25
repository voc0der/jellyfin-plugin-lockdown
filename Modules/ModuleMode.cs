namespace Jellyfin.Plugin.Lockdown.Modules;

/// <summary>
/// What a module does with a request it covers.
/// </summary>
public enum ModuleMode
{
    /// <summary>Nothing: Jellyfin behaves as if the plugin were not installed.</summary>
    Off,

    /// <summary>Records what would have been refused, and refuses nothing.</summary>
    LogOnly,

    /// <summary>Refuses a caller who cannot show who they are, or may not see the item.</summary>
    Enforce,

    /// <summary>Images: asks for a login or the image's own tag.</summary>
    RequireTag,

    /// <summary>Images: asks for a login.</summary>
    RequireLogin,

    /// <summary>User list: leaves out everything a sign-in screen does not need.</summary>
    Trim,

    /// <summary>User list: returns an empty list.</summary>
    Hide,

    /// <summary>Pre-login endpoints: answers only the addresses on the allow list.</summary>
    RestrictToNetworks
}
