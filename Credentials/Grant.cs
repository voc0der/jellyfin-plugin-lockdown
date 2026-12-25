using System.Collections.Immutable;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Model.Dto;

namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// What a playback session may fetch: the item someone signed in asked to play, and nothing else.
/// </summary>
/// <param name="Caller">The login that asked.</param>
/// <param name="Items">The item, and any other versions of it that have an ID of their own.</param>
/// <param name="Sources">The IDs of the media sources Jellyfin offered.</param>
/// <param name="LiveStreams">The live streams Jellyfin opened.</param>
/// <param name="Expires">When the grant ends, unless it is used.</param>
public sealed record Grant(
    Caller Caller,
    ImmutableHashSet<Guid> Items,
    ImmutableHashSet<string> Sources,
    ImmutableHashSet<string> LiveStreams,
    DateTimeOffset Expires)
{
    /// <summary>
    /// Makes a grant for an item Jellyfin has just offered to play.
    /// </summary>
    /// <param name="caller">The login that asked.</param>
    /// <param name="itemId">The item.</param>
    /// <param name="sources">What Jellyfin offered.</param>
    /// <param name="expires">When the grant ends.</param>
    /// <returns>The grant.</returns>
    public static Grant For(Caller caller, Guid itemId, IReadOnlyCollection<MediaSourceInfo> sources, DateTimeOffset expires)
        => new(
            caller,
            [itemId, .. sources.Select(source => Guid.TryParse(source.Id, out var id) ? id : itemId)],
            [.. sources.Select(source => source.Id).OfType<string>()],
            [.. sources.Select(source => source.LiveStreamId).OfType<string>()],
            expires);

    /// <summary>
    /// Checks what a request will really be served, not only the item it names.
    /// </summary>
    /// <param name="wanted">What the request asks for.</param>
    /// <returns><c>true</c> if the grant covers it.</returns>
    public bool Covers(MediaRequest wanted)
        => wanted.ItemId is { } item
            && Items.Contains(item)
            && (wanted.LiveStreamId is null || LiveStreams.Contains(wanted.LiveStreamId))
            && (wanted.RunningSourceId is null || Sources.Contains(wanted.RunningSourceId));
}
