using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Lockdown;

/// <summary>
/// Lets an admin who is locked out switch the plugin off without the settings page or a restart.
/// </summary>
public sealed class KillSwitch
{
    /// <summary>The environment variable that switches the plugin off when it is <c>true</c>.</summary>
    public const string Variable = "JELLYFIN_LOCKDOWN_DISABLED";

    private static readonly TimeSpan _checkEvery = TimeSpan.FromSeconds(10);

    private readonly LockdownPaths _paths;
    private readonly TimeProvider _clock;
    private readonly ILogger<KillSwitch> _logger;
    private readonly Lock _lock = new();
    private DateTimeOffset _nextCheck = DateTimeOffset.MinValue;
    private string? _reason;

    /// <summary>
    /// Initializes a new instance of the <see cref="KillSwitch"/> class.
    /// </summary>
    /// <param name="paths">Where the switch's file goes.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Logger.</param>
    public KillSwitch(LockdownPaths paths, TimeProvider clock, ILogger<KillSwitch> logger)
    {
        _paths = paths;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Gets a value indicating whether the plugin is switched off.</summary>
    public bool IsOn => Reason is not null;

    /// <summary>Gets what switched the plugin off, or <c>null</c> if nothing did.</summary>
    public string? Reason
    {
        get
        {
            lock (_lock)
            {
                var now = _clock.GetUtcNow();
                if (now >= _nextCheck)
                {
                    _nextCheck = now + _checkEvery;
                    Check();
                }

                return _reason;
            }
        }
    }

    /// <summary>
    /// Creates the folder that the file goes in, so that an admin who is locked out finds it there.
    /// </summary>
    public void PrepareFolder()
    {
        try
        {
            Directory.CreateDirectory(_paths.Folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Jellyfin would not start if this got out.
            _logger.LogWarning(exception, "Could not create {Folder}. To switch Lockdown off, create it and put a file called lockdown.disabled in it", _paths.Folder);
        }
    }

    private void Check()
    {
        var reason = string.Equals(Environment.GetEnvironmentVariable(Variable)?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
            ? $"the environment variable {Variable}"
            : File.Exists(_paths.KillSwitch) ? $"the file {_paths.KillSwitch}" : null;
        if (reason == _reason)
        {
            return;
        }

        if (reason is null)
        {
            _logger.LogWarning("Lockdown is back on: {Reason} no longer switches it off", _reason);
        }
        else
        {
            _logger.LogWarning("Lockdown is SWITCHED OFF by {Reason}. Nothing is protected", reason);
        }

        _reason = reason;
    }
}
