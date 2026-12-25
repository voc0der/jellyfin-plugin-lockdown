using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.Lockdown;

/// <summary>
/// Where the plugin keeps its own files: beside Jellyfin's database, not in the plugin's folder, which
/// an upgrade replaces.
/// </summary>
public sealed class LockdownPaths
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LockdownPaths"/> class.
    /// </summary>
    /// <param name="applicationPaths">Where the server keeps its files.</param>
    public LockdownPaths(IApplicationPaths applicationPaths)
        : this(Path.Join(applicationPaths.DataPath, "lockdown"))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LockdownPaths"/> class.
    /// </summary>
    /// <param name="folder">The folder.</param>
    public LockdownPaths(string folder)
    {
        Folder = folder;
        SigningKey = Path.Join(folder, "signing.key");
        KillSwitch = Path.Join(folder, "lockdown.disabled");
    }

    /// <summary>Gets the folder.</summary>
    public string Folder { get; }

    /// <summary>Gets the key that signs tags.</summary>
    public string SigningKey { get; }

    /// <summary>Gets the file that switches the plugin off while it exists.</summary>
    public string KillSwitch { get; }
}
