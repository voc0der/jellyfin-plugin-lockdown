namespace Jellyfin.Plugin.Lockdown.Configuration;

/// <summary>
/// The mode picked for a module.
/// </summary>
public sealed class ModuleSetting
{
    /// <summary>Gets or sets the module's ID.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the mode's name.</summary>
    public string Mode { get; set; } = string.Empty;
}
