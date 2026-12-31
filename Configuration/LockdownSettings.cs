using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Rules;
using MediaBrowser.Common.Extensions;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Configuration;

/// <summary>
/// The saved settings, checked and ready to use.
/// </summary>
public sealed class LockdownSettings
{
    /// <summary>The shortest and longest a grant may last, in hours.</summary>
    public const int MinimumGrantHours = 1, MaximumGrantHours = 168;

    /// <summary>The shortest and longest a sign-in may count for others at its address, in minutes.</summary>
    public const int MinimumRecentMinutes = 1, MaximumRecentMinutes = 1440;

    private readonly Dictionary<string, ModuleMode> _modes;
    private readonly string[] _signedTagClients;
    private readonly HashSet<string> _loginRequired;
    private readonly HashSet<string> _shownToStrangers;

    private LockdownSettings(PluginConfiguration configuration, ModuleRegistry registry)
    {
        _modes = registry.All.ToDictionary(module => module.Id, module => module.Default);
        var ignored = new List<string>();
        foreach (var setting in configuration.Modules ?? [])
        {
            if (registry.All.FirstOrDefault(module => module.Id == setting.Id) is not { } module)
            {
                continue;
            }

            if (TryReadMode(setting.Mode, module, out var mode))
            {
                _modes[module.Id] = mode;
            }
            else
            {
                // A mode from a newer version, or a typing mistake in the file. Refusing everything
                // could lock everyone out, and quietly doing nothing is worse, so watch, and say so.
                _modes[module.Id] = ModuleMode.LogOnly;
                ignored.Add(module.Id);
            }
        }

        ModulesWithUnusableMode = ignored;
        GrantLifetime = TimeSpan.FromHours(Math.Clamp(configuration.GrantHours, MinimumGrantHours, MaximumGrantHours));
        _signedTagClients = (configuration.SignedTagClients ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()).ToArray();
        _loginRequired = (configuration.LoginRequired ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
        _shownToStrangers = (configuration.ShownToStrangers ?? []).ToHashSet(StringComparer.Ordinal);
        HidesPlugins = configuration.HidePlugins;
        MediaExemptNetworks = new NetworkList(configuration.MediaExemptNetworks);
        ImageExemptNetworks = new NetworkList(configuration.ImageExemptNetworks);
        LoginNetworks = new NetworkList(configuration.LoginNetworks);
        RecentLoginWindow = configuration.AllowRecentLogins
            ? TimeSpan.FromMinutes(Math.Clamp(configuration.RecentLoginMinutes, MinimumRecentMinutes, MaximumRecentMinutes))
            : null;
    }

    /// <summary>Gets the modules whose saved mode this version cannot carry out. They only log.</summary>
    public IReadOnlyList<string> ModulesWithUnusableMode { get; }

    /// <summary>Gets the IDs of the open endpoints that Lockdown asks a login for.</summary>
    public IReadOnlyCollection<string> LoginRequired => _loginRequired;

    /// <summary>Gets a value indicating whether plugins are hidden from strangers.</summary>
    public bool HidesPlugins { get; }

    /// <summary>Gets how long a grant or signed tag lasts.</summary>
    public TimeSpan GrantLifetime { get; }

    /// <summary>Gets the networks the media modules let through.</summary>
    public NetworkList MediaExemptNetworks { get; }

    /// <summary>Gets the networks the image modules let through.</summary>
    public NetworkList ImageExemptNetworks { get; }

    /// <summary>Gets the networks that may use the pre-login endpoints.</summary>
    public NetworkList LoginNetworks { get; }

    /// <summary>
    /// Gets how long a sign-in lets in requests from the same address that say nothing about who is
    /// asking, or <c>null</c> if it does not.
    /// </summary>
    public TimeSpan? RecentLoginWindow { get; }

    /// <summary>
    /// Prepares saved settings for use.
    /// </summary>
    /// <param name="configuration">The settings as saved.</param>
    /// <param name="registry">The modules.</param>
    /// <returns>The settings.</returns>
    public static LockdownSettings From(PluginConfiguration configuration, ModuleRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(registry);
        return new LockdownSettings(configuration, registry);
    }

    /// <summary>
    /// Finds what is wrong with settings an admin wants to save.
    /// </summary>
    /// <param name="configuration">The settings.</param>
    /// <param name="registry">The modules.</param>
    /// <param name="http">The admin's request, or <c>null</c> if the server is saving by itself.</param>
    /// <returns>A sentence for each problem; none if they can be saved.</returns>
    public static IReadOnlyList<string> Problems(PluginConfiguration configuration, ModuleRegistry registry, HttpContext? http)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(registry);

        var problems = new List<string>();
        foreach (var setting in configuration.Modules ?? [])
        {
            if (registry.All.FirstOrDefault(module => module.Id == setting.Id) is not { } module)
            {
                problems.Add($"There is no module called \"{setting.Id}\".");
            }
            else if (!TryReadMode(setting.Mode, module, out _))
            {
                problems.Add($"{module.Name} cannot be set to \"{setting.Mode}\" in this version. It can be: {string.Join(", ", module.Modes)}.");
            }
        }

        if (configuration.GrantHours is < MinimumGrantHours or > MaximumGrantHours)
        {
            problems.Add($"Playback access must last between {MinimumGrantHours} and {MaximumGrantHours} hours.");
        }

        if (configuration.RecentLoginMinutes is < MinimumRecentMinutes or > MaximumRecentMinutes)
        {
            problems.Add($"A sign-in may count for its address for between {MinimumRecentMinutes} and {MaximumRecentMinutes} minutes.");
        }

        if ((configuration.SignedTagClients ?? []).Any(string.IsNullOrWhiteSpace))
        {
            problems.Add("A client name is blank. A blank name would match every client.");
        }

        problems.AddRange(
            new[] { configuration.MediaExemptNetworks, configuration.ImageExemptNetworks, configuration.LoginNetworks }
                .SelectMany(networks => networks ?? [])
                .Where(entry => !NetworkList.TryParse(entry, out _))
                .Select(entry => $"\"{entry}\" is not a network. Write one as 192.168.1.0/24 or fd00::/8, or a single address."));
        if (configuration.HidePlugins && http is not null && ClientAddress.Of(http) is null)
        {
            problems.Add($"{CannotTell(http)} Hiding plugins would hide their settings pages from you too.");
        }

        problems.AddRange(Lockouts(configuration, registry, http));
        return problems;
    }

    /// <summary>
    /// Gets a module's mode.
    /// </summary>
    /// <param name="module">The module.</param>
    /// <returns>Its mode.</returns>
    public ModuleMode ModeOf(ModuleDefinition module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return module.Group != ModuleGroup.OpenEndpoints ? _modes[module.Id]
            : _loginRequired.Contains(module.Id) ? ModuleMode.RequireLogin : ModuleMode.Off;
    }

    /// <summary>
    /// Checks whether strangers can see an open endpoint while plugins are hidden from them.
    /// </summary>
    /// <param name="id">The name it is saved under.</param>
    /// <returns><c>true</c> if people sign in with it, or an admin says so.</returns>
    public bool ShowsToStrangers(string id) => KnownEndpoint.Find(id).Advice == EndpointAdvice.SignIn || _shownToStrangers.Contains(id);

    /// <summary>
    /// Checks whether a client is one that is given a signed tag.
    /// </summary>
    /// <param name="client">The client's name.</param>
    /// <returns><c>true</c> if it is on the list.</returns>
    public bool GetsSignedTag(string? client)
        => client is not null && _signedTagClients.Any(name => client.StartsWith(name, StringComparison.OrdinalIgnoreCase));

    // Ways to keep out everyone, or the admin who is saving.
    private static IEnumerable<string> Lockouts(PluginConfiguration configuration, ModuleRegistry registry, HttpContext? http)
    {
        var settings = From(configuration, registry);
        var restricted = registry.All.Where(module => settings.ModeOf(module) == ModuleMode.RestrictToNetworks).ToArray();
        if (restricted.Length == 0)
        {
            yield break;
        }

        if (settings.LoginNetworks.IsEmpty)
        {
            yield return $"The pre-login allow list is empty, so nobody could use: {Names(restricted)}. Add your networks to it first.";
            yield break;
        }

        var needed = restricted.Where(module => module.LocksOut).ToArray();
        if (http is null || needed.Length == 0)
        {
            yield break;
        }

        if (ClientAddress.Of(http) is not { } address)
        {
            yield return $"{CannotTell(http)} You could lock yourself out of: {Names(needed)}.";
        }
        else if (!settings.LoginNetworks.Contains(address))
        {
            yield return $"Your own address, {address}, is not on the pre-login allow list. You would lock yourself out of: {Names(needed)}.";
        }
    }

    private static string CannotTell(HttpContext http)
    {
        var address = http.GetNormalizedRemoteIP();
        return $"Lockdown cannot tell your address. Jellyfin puts you at {address}, but your request says it came there from somewhere else. If {address} is your proxy, add it to Known Proxies in Jellyfin's networking settings and restart Jellyfin.";
    }

    private static string Names(IEnumerable<ModuleDefinition> modules) => string.Join(", ", modules.Select(module => module.Name));

    private static bool TryReadMode(string? text, ModuleDefinition module, out ModuleMode mode)
        => Enum.TryParse(text, ignoreCase: true, out mode) && module.Modes.Contains(mode);
}
