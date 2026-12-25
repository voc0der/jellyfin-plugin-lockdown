using Jellyfin.Plugin.Lockdown.Modules;

namespace Jellyfin.Plugin.Lockdown.Configuration;

/// <summary>
/// Reads and writes the plugin's settings.
/// </summary>
public class SettingsStore
{
    private readonly ModuleRegistry _registry;
    private volatile Snapshot? _snapshot;

    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsStore"/> class.
    /// </summary>
    /// <param name="registry">The modules.</param>
    public SettingsStore(ModuleRegistry registry)
    {
        _registry = registry;
    }

    /// <summary>Gets the settings as saved.</summary>
    public virtual PluginConfiguration Saved => Plugin.Current.Configuration;

    /// <summary>Gets the settings ready to use. A change takes effect on the next request.</summary>
    public LockdownSettings Current
    {
        get
        {
            // Jellyfin replaces the whole object when settings are saved.
            var saved = Saved;
            var snapshot = _snapshot;
            if (snapshot is null || !ReferenceEquals(snapshot.Source, saved))
            {
                _snapshot = snapshot = new Snapshot(saved, LockdownSettings.From(saved, _registry));
            }

            return snapshot.Settings;
        }
    }

    /// <summary>
    /// Saves new settings.
    /// </summary>
    /// <param name="configuration">The settings, already checked.</param>
    public virtual void Save(PluginConfiguration configuration) => Plugin.Current.UpdateConfiguration(configuration);

    private sealed record Snapshot(PluginConfiguration Source, LockdownSettings Settings);
}
