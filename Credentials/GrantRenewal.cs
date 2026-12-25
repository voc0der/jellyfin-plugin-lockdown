using Jellyfin.Plugin.Lockdown.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// Keeps a playback session from ending while its client still reports progress.
/// </summary>
public sealed class GrantRenewal : IHostedService
{
    private readonly ISessionManager _sessions;
    private readonly GrantStore _grants;
    private readonly SettingsStore _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="GrantRenewal"/> class.
    /// </summary>
    /// <param name="sessions">Reports progress.</param>
    /// <param name="grants">The playback sessions.</param>
    /// <param name="configuration">The settings.</param>
    public GrantRenewal(ISessionManager sessions, GrantStore grants, SettingsStore configuration)
    {
        _sessions = sessions;
        _grants = grants;
        _configuration = configuration;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _sessions.PlaybackProgress += OnProgress;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sessions.PlaybackProgress -= OnProgress;
        return Task.CompletedTask;
    }

    private void OnProgress(object? sender, PlaybackProgressEventArgs progress)
        => _grants.Renew(progress.PlaySessionId, _configuration.Current.GrantLifetime);
}
