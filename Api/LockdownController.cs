using System.Net.Mime;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Rules;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Lockdown.Api;

/// <summary>
/// What the settings page reads and writes. Administrators only.
/// </summary>
[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("Lockdown")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class LockdownController : ControllerBase
{
    private readonly ModuleRegistry _registry;
    private readonly SettingsStore _configuration;
    private readonly KillSwitch _killSwitch;
    private readonly StartupAudit _audit;
    private readonly ActivityLog _activity;
    private readonly ClientAddress _addresses;
    private readonly TagSigner _tags;
    private readonly DecisionCache _decisions;

    /// <summary>
    /// Initializes a new instance of the <see cref="LockdownController"/> class.
    /// </summary>
    /// <param name="registry">The modules.</param>
    /// <param name="configuration">The settings.</param>
    /// <param name="killSwitch">Switches the plugin off.</param>
    /// <param name="audit">What the server's endpoints looked like at startup.</param>
    /// <param name="activity">The latest refusals.</param>
    /// <param name="addresses">Knows whether addresses can be relied on.</param>
    /// <param name="tags">Holds the signing key.</param>
    /// <param name="decisions">Requests let through a moment ago.</param>
    public LockdownController(
        ModuleRegistry registry,
        SettingsStore configuration,
        KillSwitch killSwitch,
        StartupAudit audit,
        ActivityLog activity,
        ClientAddress addresses,
        TagSigner tags,
        DecisionCache decisions)
    {
        _registry = registry;
        _configuration = configuration;
        _killSwitch = killSwitch;
        _audit = audit;
        _activity = activity;
        _addresses = addresses;
        _tags = tags;
        _decisions = decisions;
    }

    /// <summary>
    /// Gets what the plugin is doing.
    /// </summary>
    /// <returns>The status.</returns>
    [HttpGet("Status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<LockdownStatus> GetStatus()
    {
        var settings = _configuration.Current;
        return new LockdownStatus(
            _killSwitch.Reason,
            _addresses.HasUnknownProxy,
            _addresses.Trusted(HttpContext)?.ToString(),
            _registry.All.Select(module => Describe(module, settings)).ToArray(),
            [
                .. _audit.MissingEndpoints(settings).Select(id => Describe(new OpenEndpoint(id, string.Empty, [id], string.Empty, string.Empty), settings, isMissing: true)),
                .. _audit.OpenEndpoints.Select(endpoint => Describe(endpoint, settings, isMissing: false))
            ]);
    }

    /// <summary>
    /// Gets the settings.
    /// </summary>
    /// <returns>The settings as saved.</returns>
    [HttpGet("Settings")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PluginConfiguration> GetSettings() => _configuration.Saved;

    /// <summary>
    /// Saves the settings. They take effect at once.
    /// </summary>
    /// <param name="settings">The new settings.</param>
    /// <returns>Nothing, or what is wrong with them.</returns>
    [HttpPut("Settings")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<IReadOnlyList<string>>(StatusCodes.Status400BadRequest)]
    public ActionResult SaveSettings([FromBody] PluginConfiguration settings)
    {
        var problems = LockdownSettings.Problems(settings, _registry, HttpContext);
        if (problems.Count > 0)
        {
            return BadRequest(problems);
        }

        _configuration.Save(settings);
        return NoContent();
    }

    /// <summary>
    /// Gets the latest requests that were refused, or would have been.
    /// </summary>
    /// <returns>The entries, latest first.</returns>
    [HttpGet("Activity")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<ActivityEntry>> GetActivity() => Ok(_activity.Entries);

    /// <summary>
    /// Replaces the key that signs tags, which ends every tag given out so far.
    /// </summary>
    /// <returns>Nothing.</returns>
    [HttpPost("RotateKey")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult RotateKey()
    {
        _tags.Rotate();
        _decisions.Clear();
        return NoContent();
    }

    private static EndpointStatus Describe(OpenEndpoint endpoint, LockdownSettings settings, bool isMissing)
    {
        var known = KnownEndpoint.Find(endpoint.Id);
        return new EndpointStatus(
            endpoint.Id,
            endpoint.Methods,
            endpoint.Paths,
            endpoint.Action,
            endpoint.Source,
            settings.LoginRequired.Contains(endpoint.Id),
            isMissing,
            known.Advice,
            known.Note,
            settings.ShowsToStrangers(endpoint.Id));
    }

    private ModuleStatus Describe(ModuleDefinition module, LockdownSettings settings)
        => new(
            module.Id,
            module.Name,
            module.Description,
            module.ClientImpact,
            module.Group,
            module.Modes,
            settings.ModeOf(module),
            settings.ModulesWithUnusableMode.Contains(module.Id),
            _audit.MissingFrom(module).Select(action => $"{action.Controller}: {action.Action}").ToArray());
}
