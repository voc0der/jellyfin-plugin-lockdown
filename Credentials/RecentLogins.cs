using System.Net;

namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// Which users were signed in at which addresses lately, in memory only. Nothing is kept unless an admin
/// asked for it.
/// </summary>
public sealed class RecentLogins
{
    /// <summary>The most logins kept.</summary>
    public const int Capacity = 10_000;

    private readonly Dictionary<(IPAddress Address, Caller Caller), DateTimeOffset> _seen = [];
    private readonly Lock _lock = new();
    private readonly TimeProvider _clock;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecentLogins"/> class.
    /// </summary>
    /// <param name="clock">The time.</param>
    public RecentLogins(TimeProvider clock)
    {
        _clock = clock;
    }

    /// <summary>
    /// Notes that someone who is signed in made a request.
    /// </summary>
    /// <param name="address">Where from.</param>
    /// <param name="caller">Who.</param>
    public void Note(IPAddress address, Caller caller)
    {
        lock (_lock)
        {
            if (_seen.Count >= Capacity && !_seen.ContainsKey((address, caller)))
            {
                _seen.Remove(_seen.MinBy(entry => entry.Value).Key);
            }

            _seen[(address, caller)] = _clock.GetUtcNow();
        }
    }

    /// <summary>
    /// Finds who was signed in at an address.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <param name="window">How far back to look.</param>
    /// <returns>Each login, and when it stops counting.</returns>
    public IReadOnlyList<(Caller Caller, DateTimeOffset Expires)> Find(IPAddress address, TimeSpan window)
    {
        lock (_lock)
        {
            return _seen
                .Where(entry => entry.Key.Address.Equals(address) && entry.Value + window > _clock.GetUtcNow())
                .Select(entry => (entry.Key.Caller, entry.Value + window))
                .ToArray();
        }
    }
}
