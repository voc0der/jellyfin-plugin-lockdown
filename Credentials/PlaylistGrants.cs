using System.Net;

namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// Which addresses were given which old HLS playlists. The segments on them are listed without anything
/// that says who is asking.
/// </summary>
public sealed class PlaylistGrants
{
    /// <summary>
    /// How long a grant lasts without being used. A player asks for the playlist again every few seconds
    /// for as long as it is growing.
    /// </summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    // Apart from the playback sessions: a client names one of those itself.
    private readonly GrantStore _grants;
    private readonly TimeProvider _clock;

    /// <summary>
    /// Initializes a new instance of the <see cref="PlaylistGrants"/> class.
    /// </summary>
    /// <param name="clock">The time.</param>
    public PlaylistGrants(TimeProvider clock)
    {
        _grants = new GrantStore(clock);
        _clock = clock;
    }

    /// <summary>
    /// Notes that a signed-in caller was given a playlist.
    /// </summary>
    /// <param name="address">Where they are.</param>
    /// <param name="playlist">The playlist's name.</param>
    /// <param name="caller">The caller.</param>
    /// <param name="itemId">The item they asked for.</param>
    public void Add(IPAddress address, string playlist, Caller caller, Guid itemId)
        => _grants.Add(Key(address, playlist), Grant.For(caller, itemId, [], _clock.GetUtcNow() + Lifetime));

    /// <summary>
    /// Finds who was given a playlist.
    /// </summary>
    /// <param name="address">Where they are.</param>
    /// <param name="playlist">The playlist's name.</param>
    /// <param name="itemId">The item the segment's address names.</param>
    /// <returns>Their grant, or <c>null</c> if nobody there was.</returns>
    public Grant? Find(IPAddress address, string playlist, Guid? itemId)
        => _grants.Find(Key(address, playlist)) is { } grant && itemId is { } item && grant.Items.Contains(item) ? grant : null;

    /// <summary>
    /// Keeps a grant that is in use from ending.
    /// </summary>
    /// <param name="address">Where the caller is.</param>
    /// <param name="playlist">The playlist's name.</param>
    public void Renew(IPAddress address, string playlist) => _grants.Renew(Key(address, playlist), Lifetime);

    private static string Key(IPAddress address, string playlist) => $"{address} {playlist}";
}
