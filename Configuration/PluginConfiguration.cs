using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Lockdown.Configuration;

/// <summary>
/// The plugin's settings, as Jellyfin saves them. Nothing secret belongs here: Jellyfin's API returns
/// it. The signing key is a file of its own.
/// </summary>
/// <remarks>
/// Lists are arrays because the XML serializer adds to a collection's defaults instead of replacing
/// them.
/// </remarks>
public sealed class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the modes an admin has picked. A module that is not here has its default.</summary>
    public ModuleSetting[] Modules { get; set; } = [];

    /// <summary>Gets or sets how many hours a playback session or signed tag stays good without being used.</summary>
    public int GrantHours { get; set; } = 6;

    /// <summary>Gets or sets the starts of the names of clients that are given a signed tag.</summary>
    public string[] SignedTagClients { get; set; } = ["Jellyfin for Android TV"];

    /// <summary>Gets or sets the networks the media modules let through without asking anything.</summary>
    public string[] MediaExemptNetworks { get; set; } = [];

    /// <summary>Gets or sets the networks the image modules let through without asking anything.</summary>
    public string[] ImageExemptNetworks { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether a request that says nothing about who is asking is let
    /// through if a user who may see the item was signed in at the same address a while ago.
    /// </summary>
    public bool AllowRecentLogins { get; set; }

    /// <summary>Gets or sets how many minutes ago that may be.</summary>
    public int RecentLoginMinutes { get; set; } = 240;

    /// <summary>Gets or sets the networks that may use the pre-login endpoints.</summary>
    public string[] LoginNetworks { get; set; } = [];
}
