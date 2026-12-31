using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown;

/// <summary>
/// The Lockdown plugin.
/// </summary>
public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>The name Jellyfin Web asks for the settings page by.</summary>
    public const string PageName = "Lockdown";

    private static Plugin? Loaded { get; set; }

    // Jellyfin makes the plugin with nothing it registers later. Every accessor finds the same request.
    private readonly HttpContextAccessor _request = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">Where the server keeps its files.</param>
    /// <param name="xmlSerializer">Reads and writes the configuration.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Loaded = this;
    }

    /// <summary>
    /// Gets the plugin Jellyfin loaded. Without it there are no settings to go by, so this throws: a
    /// request that needs them must fail and not be let through.
    /// </summary>
    public static Plugin Current => Loaded ?? throw new InvalidOperationException("Jellyfin has not loaded the Lockdown plugin yet.");

    /// <inheritdoc />
    public override string Name => "Lockdown";

    /// <inheritdoc />
    public override string Description => "Authentication for the endpoints Jellyfin serves without it, and plugins hidden from strangers.";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("39ab642a-44c3-43b0-8352-a90a9394c4ae");

    /// <summary>
    /// Saves settings, unless something is wrong with them. The settings page checks first and says what
    /// is wrong; this covers Jellyfin's own configuration endpoint, which anything can call.
    /// </summary>
    /// <param name="configuration">The settings.</param>
    /// <exception cref="ArgumentException">Something is wrong with them.</exception>
    public override void UpdateConfiguration(BasePluginConfiguration configuration)
    {
        var problems = LockdownSettings.Problems((PluginConfiguration)configuration, new ModuleRegistry(), _request.HttpContext);
        if (problems.Count > 0)
        {
            throw new ArgumentException(string.Join(' ', problems), nameof(configuration));
        }

        base.UpdateConfiguration(configuration);
    }

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new()
        {
            Name = PageName,
            EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html"
        }
    ];
}
