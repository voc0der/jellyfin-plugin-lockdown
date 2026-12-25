using System.Text.RegularExpressions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Lockdown.Modules;

/// <summary>
/// What Jellyfin will serve in answer to a request, which is not always what its path names.
/// </summary>
/// <param name="ItemId">The item, or <c>null</c> if the request names none.</param>
/// <param name="MediaSourceId">The version of the item.</param>
/// <param name="LiveStreamId">An open live stream, which Jellyfin serves instead of the item.</param>
/// <param name="PlaySessionId">The playback session.</param>
/// <param name="RunningSourceId">
/// The media source of the transcode that session is running, which Jellyfin also serves instead of
/// the item.
/// </param>
/// <param name="Playlist">The name of the playlist that lists an old HLS segment.</param>
public sealed record MediaRequest(
    Guid? ItemId,
    string? MediaSourceId = null,
    string? LiveStreamId = null,
    string? PlaySessionId = null,
    string? RunningSourceId = null,
    string? Playlist = null)
{
    // Positions in the old "params" value, from ParseParams in Jellyfin's StreamingHelpers.
    private const int ParamsMediaSourceId = 2;
    private const int ParamsPlaySessionId = 20;
    private const int ParamsLiveStreamId = 22;

    // The playlist's name and a number, which is -1 for the start of an fMP4 stream.
    private static readonly Regex _segmentName = new(@"\A(?<playlist>[0-9a-fA-F]{32})-?[0-9]+\z", RegexOptions.CultureInvariant);

    /// <summary>Gets a request that names no item.</summary>
    public static MediaRequest Unknown { get; } = new((Guid?)null);

    /// <summary>Gets a value indicating whether nobody can tell what Jellyfin would serve.</summary>
    public bool IsUntraceable { get; private init; }

    /// <summary>Gets a value indicating whether a running transcode replaces the media source asked for.</summary>
    public bool RunsAnotherSource
        => RunningSourceId is not null && !string.Equals(RunningSourceId, MediaSourceId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads a request for an item's artwork.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>What it asks for.</returns>
    public static MediaRequest FromItem(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new MediaRequest(RouteItem(request, "itemId"));
    }

    /// <summary>
    /// Reads a video or audio stream request.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>What it asks for.</returns>
    public static MediaRequest FromStream(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Jellyfin still reads an old semicolon-separated "params" value, and lets it override the
        // ordinary ones.
        var overrides = Query(request, "params")?.Split(';') ?? [];
        string? Effective(string name, int position)
            => position < overrides.Length && !string.IsNullOrWhiteSpace(overrides[position])
                ? overrides[position]
                : Query(request, name);

        var liveStream = Effective("liveStreamId", ParamsLiveStreamId);
        var playSession = Effective("playSessionId", ParamsPlaySessionId);
        return new MediaRequest(
            RouteItem(request, "itemId"),
            Effective("mediaSourceId", ParamsMediaSourceId),
            liveStream,
            playSession,
            playSession is null || liveStream is not null ? null : RunningSource(request, playSession));
    }

    /// <summary>
    /// Reads a subtitle request.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>What it asks for.</returns>
    public static MediaRequest FromSubtitle(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // These two query values are obsolete, but Jellyfin serves them in place of the path's. If
        // the item is not an ID, Jellyfin answers 400 whichever item is checked here.
        return new MediaRequest(
            Guid.TryParse(Query(request, "itemId"), out var item) ? item : RouteItem(request, "routeItemId"),
            Query(request, "mediaSourceId") ?? Route(request, "routeMediaSourceId"),
            PlaySessionId: Query(request, "playSessionId"));
    }

    /// <summary>
    /// Reads an attachment request.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>What it asks for.</returns>
    public static MediaRequest FromAttachment(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new MediaRequest(
            RouteItem(request, "videoId"),
            Route(request, "mediaSourceId"),
            PlaySessionId: Query(request, "playSessionId"));
    }

    /// <summary>
    /// Reads a request for an old HLS segment. Jellyfin ignores the item in the path and serves any file
    /// in its transcode folder, so what counts is the transcode that the file is a part of.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>What it asks for.</returns>
    public static MediaRequest FromSegment(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var item = RouteItem(request, "itemId");
        var name = _segmentName.Match(Route(request, "segmentId") ?? string.Empty);
        if (!name.Success)
        {
            return new MediaRequest(item) { IsUntraceable = true };
        }

        var playlist = name.Groups["playlist"].Value.ToLowerInvariant();
        var services = request.HttpContext.RequestServices;
        var folder = services.GetRequiredService<IServerConfigurationManager>().GetTranscodePath();
        var transcode = services.GetRequiredService<ITranscodeManager>().GetTranscodingJob(Path.Combine(folder, playlist + ".m3u8"), TranscodingJobType.Hls);
        return new MediaRequest(item, PlaySessionId: Query(request, "playSessionId"), RunningSourceId: transcode?.MediaSource?.Id, Playlist: playlist)
        {
            IsUntraceable = transcode?.MediaSource?.Id is null
        };
    }

    /// <summary>
    /// Reads a query value the way Jellyfin does: the first one, and nothing if it is blank.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="name">The value's name, in any casing.</param>
    /// <returns>The value, or <c>null</c>.</returns>
    public static string? Query(HttpRequest request, string name)
    {
        ArgumentNullException.ThrowIfNull(request);
        var values = request.Query[name];
        return values.Count == 0 || string.IsNullOrWhiteSpace(values[0]) ? null : values[0];
    }

    /// <summary>
    /// Reads a value from the path.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="name">The value's name.</param>
    /// <returns>The value, or <c>null</c>.</returns>
    internal static string? Route(HttpRequest request, string name) => request.RouteValues[name]?.ToString();

    /// <summary>
    /// Reads an ID from the path.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="name">The value's name.</param>
    /// <returns>The ID, or <c>null</c>.</returns>
    internal static Guid? RouteItem(HttpRequest request, string name)
        => Guid.TryParse(Route(request, name), out var item) ? item : null;

    private static string? RunningSource(HttpRequest request, string playSession)
        => request.HttpContext.RequestServices.GetRequiredService<ITranscodeManager>().GetTranscodingJob(playSession)?.MediaSource?.Id;
}
