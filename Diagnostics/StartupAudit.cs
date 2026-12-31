using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Lockdown.Diagnostics;

/// <summary>
/// Compares the modules with the endpoints this server really has, so that a Jellyfin upgrade cannot
/// quietly remove protection.
/// </summary>
public sealed class StartupAudit : IHostedService
{
    private readonly IActionDescriptorCollectionProvider _actions;
    private readonly ModuleRegistry _registry;
    private readonly SettingsStore _configuration;
    private readonly KillSwitch _killSwitch;
    private readonly ILogger<StartupAudit> _logger;
    private Dictionary<string, ModuleAction[]> _missing = [];
    private HashSet<string> _present = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="StartupAudit"/> class.
    /// </summary>
    /// <param name="actions">The server's endpoints.</param>
    /// <param name="registry">The modules.</param>
    /// <param name="configuration">The settings.</param>
    /// <param name="killSwitch">Switches the plugin off.</param>
    /// <param name="logger">Logger.</param>
    public StartupAudit(
        IActionDescriptorCollectionProvider actions,
        ModuleRegistry registry,
        SettingsStore configuration,
        KillSwitch killSwitch,
        ILogger<StartupAudit> logger)
    {
        _actions = actions;
        _registry = registry;
        _configuration = configuration;
        _killSwitch = killSwitch;
        _logger = logger;
    }

    /// <summary>Gets the endpoints that ask for no login and that no module covers.</summary>
    public IReadOnlyList<OpenEndpoint> OpenEndpoints { get; private set; } = [];

    /// <summary>
    /// Finds which of a module's actions this server does not have.
    /// </summary>
    /// <param name="module">The module.</param>
    /// <returns>The actions; none if all is well.</returns>
    public IReadOnlyList<ModuleAction> MissingFrom(ModuleDefinition module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return _missing.GetValueOrDefault(module.Id) ?? [];
    }

    /// <summary>
    /// Finds which of the endpoints that should ask for a login this server does not have. Their plugin may be
    /// gone, or have given them another name.
    /// </summary>
    /// <param name="settings">The settings.</param>
    /// <returns>Their IDs; none if all is well.</returns>
    public IReadOnlyList<string> MissingEndpoints(LockdownSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.LoginRequired.Where(id => !_present.Contains(id)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _killSwitch.PrepareFolder();

        var actions = _actions.ActionDescriptors.Items.OfType<ControllerActionDescriptor>().ToArray();
        var present = actions.Select(action => new ModuleAction(action.ControllerName, action.ActionName)).ToHashSet();
        _missing = _registry.All.ToDictionary(module => module.Id, module => module.Actions.Where(action => !present.Contains(action)).ToArray());
        _present = actions.Select(OpenEndpoint.IdOf).ToHashSet(StringComparer.Ordinal);
        OpenEndpoints = actions
            .Where(action => OpenEndpoint.IsOpen(action) && _registry.Find(action.ControllerName, action.ActionName) is null)
            .GroupBy(OpenEndpoint.IdOf, (_, same) => OpenEndpoint.Of(same.ToArray()))
            .OrderBy(endpoint => endpoint.Paths[0], StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Report();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void Report()
    {
        foreach (var module in _registry.All.Where(module => MissingFrom(module).Count > 0))
        {
            _logger.LogWarning(
                "{Module} is NOT PROTECTING everything it should: this version of Jellyfin has no {Actions}",
                module.Name,
                string.Join(", ", MissingFrom(module).Select(action => $"{action.Controller}.{action.Action}")));
        }

        var settings = _configuration.Current;
        foreach (var id in settings.ModulesWithUnusableMode)
        {
            _logger.LogWarning("{Module} is NOT PROTECTING: its saved mode does not exist in this version, so it only logs", id);
        }

        foreach (var id in MissingEndpoints(settings))
        {
            _logger.LogWarning("{Endpoint} should ask for a login, but this server does not have it. Its plugin may be gone, or have given it another name", id);
        }

        // The settings page refuses to save this, so someone has edited the file.
        if (settings.LoginNetworks.IsEmpty && _registry.All.Any(module => settings.ModeOf(module) == ModuleMode.RestrictToNetworks))
        {
            _logger.LogWarning("The pre-login allow list is empty, but some modules answer nobody else. To get in again, use the kill switch");
        }

        string Names(Func<ModuleMode, bool> wanted)
            => string.Join(", ", _registry.All.Where(module => wanted(settings.ModeOf(module))).Select(module => module.Id).DefaultIfEmpty("nothing"));

        // Asking also logs the answer if the plugin is switched off.
        if (!_killSwitch.IsOn)
        {
            _logger.LogInformation(
                "Lockdown is refusing requests to {Enforced}, and logging {Logged}. {Open} other endpoints ask for no login",
                Names(mode => mode is not ModuleMode.Off and not ModuleMode.LogOnly),
                Names(mode => mode is ModuleMode.LogOnly),
                OpenEndpoints.Count(endpoint => !settings.LoginRequired.Contains(endpoint.Id)));
            if (settings.HidesPlugins)
            {
                _logger.LogInformation("Lockdown is hiding plugins from strangers");
            }
        }
    }
}
