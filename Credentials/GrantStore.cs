namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// The playback sessions this server has set up, in memory only.
/// </summary>
public sealed class GrantStore
{
    /// <summary>The most grants kept.</summary>
    public const int Capacity = 10_000;

    private readonly Dictionary<string, Grant> _grants = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private readonly TimeProvider _clock;

    /// <summary>
    /// Initializes a new instance of the <see cref="GrantStore"/> class.
    /// </summary>
    /// <param name="clock">The time.</param>
    public GrantStore(TimeProvider clock)
    {
        _clock = clock;
    }

    /// <summary>Gets how many grants are kept.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _grants.Count;
            }
        }
    }

    /// <summary>
    /// Keeps a grant for a session ID Jellyfin has just made.
    /// </summary>
    /// <param name="playSessionId">The session ID.</param>
    /// <param name="grant">The grant.</param>
    public void Add(string playSessionId, Grant grant)
    {
        lock (_lock)
        {
            MakeRoom();
            _grants[playSessionId] = grant;
        }
    }

    /// <summary>
    /// Adds to a session what Jellyfin has just opened for it. Here the client says which session, so
    /// one that belongs to another login is left alone.
    /// </summary>
    /// <param name="playSessionId">The session ID.</param>
    /// <param name="grant">What was opened.</param>
    public void Extend(string playSessionId, Grant grant)
    {
        lock (_lock)
        {
            if (Current(playSessionId) is not { } existing)
            {
                // Something as easy to guess as "1" must not become a credential.
                if (Guid.TryParse(playSessionId, out _))
                {
                    MakeRoom();
                    _grants[playSessionId] = grant;
                }
            }
            else if (existing.Caller == grant.Caller)
            {
                _grants[playSessionId] = grant with
                {
                    Items = existing.Items.Union(grant.Items),
                    Sources = existing.Sources.Union(grant.Sources),
                    LiveStreams = existing.LiveStreams.Union(grant.LiveStreams)
                };
            }
        }
    }

    /// <summary>
    /// Finds the grant of a session.
    /// </summary>
    /// <param name="playSessionId">The session ID.</param>
    /// <returns>The grant, or <c>null</c> if there is none or it has ended.</returns>
    public Grant? Find(string playSessionId)
    {
        lock (_lock)
        {
            return Current(playSessionId);
        }
    }

    /// <summary>
    /// Keeps a session that is in use from ending.
    /// </summary>
    /// <param name="playSessionId">The session ID.</param>
    /// <param name="lifetime">How long it lasts from now.</param>
    public void Renew(string? playSessionId, TimeSpan lifetime)
    {
        lock (_lock)
        {
            if (playSessionId is not null && Current(playSessionId) is { } grant)
            {
                _grants[playSessionId] = grant with { Expires = _clock.GetUtcNow() + lifetime };
            }
        }
    }

    private Grant? Current(string playSessionId)
        => _grants.TryGetValue(playSessionId, out var grant) && grant.Expires > _clock.GetUtcNow() ? grant : null;

    private void MakeRoom()
    {
        var now = _clock.GetUtcNow();
        foreach (var (id, _) in _grants.Where(entry => entry.Value.Expires <= now).ToArray())
        {
            _grants.Remove(id);
        }

        if (_grants.Count >= Capacity)
        {
            // From whoever has the most, so that one login cannot push out everyone else's.
            var oldest = _grants.GroupBy(entry => entry.Value.Caller).MaxBy(login => login.Count())!.MinBy(entry => entry.Value.Expires);
            _grants.Remove(oldest.Key);
        }
    }
}
