using System.Reflection;
using System.Security.Claims;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Lockdown.Filters;

/// <summary>
/// Notes what each signed-in client has been offered to play, and hands out what it needs to fetch it.
/// Jellyfin itself asks for a login on these actions.
/// </summary>
public sealed class PlaybackInfoFilter : IAsyncActionFilter
{
    // Neither class has a copy constructor. This also copies properties that a later Jellyfin adds,
    // which a list of assignments would silently drop.
    private static readonly MethodInfo _shallowCopy =
        typeof(object).GetMethod(nameof(MemberwiseClone), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly ModuleRegistry _registry;
    private readonly KillSwitch _killSwitch;
    private readonly SettingsStore _configuration;
    private readonly GrantStore _grants;
    private readonly TagSigner _tags;
    private readonly TimeProvider _clock;
    private readonly ILogger<PlaybackInfoFilter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PlaybackInfoFilter"/> class.
    /// </summary>
    /// <param name="registry">The modules.</param>
    /// <param name="killSwitch">Switches the plugin off.</param>
    /// <param name="configuration">The settings.</param>
    /// <param name="grants">Keeps playback sessions.</param>
    /// <param name="tags">Signs tags.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Logger.</param>
    public PlaybackInfoFilter(
        ModuleRegistry registry,
        KillSwitch killSwitch,
        SettingsStore configuration,
        GrantStore grants,
        TagSigner tags,
        TimeProvider clock,
        ILogger<PlaybackInfoFilter> logger)
    {
        _registry = registry;
        _killSwitch = killSwitch;
        _configuration = configuration;
        _grants = grants;
        _tags = tags;
        _clock = clock;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var executed = await next().ConfigureAwait(false);
        if (context.ActionDescriptor is not ControllerActionDescriptor
            {
                ControllerName: "MediaInfo",
                ActionName: "GetPlaybackInfo" or "GetPostedPlaybackInfo" or "OpenLiveStream"
            }
            || executed.Result is not ObjectResult result
            || _killSwitch.IsOn)
        {
            return;
        }

        try
        {
            // The login that asked, not the user it asked for: an admin may ask on someone's behalf.
            var user = context.HttpContext.User;
            if (Caller.From(user) is not { } caller)
            {
                return;
            }

            switch (result.Value)
            {
                case PlaybackInfoResponse { PlaySessionId: { Length: > 0 } session } info
                    when Argument(context, "itemId") is Guid item:
                    _grants.Add(session, GrantFor(caller, item, info.MediaSources));
                    info.MediaSources = HandOut(user, caller, item, info.MediaSources);
                    break;

                case LiveStreamResponse live when LiveItem(context) is { } item:
                    if (LiveSession(context) is { Length: > 0 } liveSession)
                    {
                        _grants.Extend(liveSession, GrantFor(caller, item, [live.MediaSource]));
                    }

                    result.Value = new LiveStreamResponse(HandOut(user, caller, item, [live.MediaSource])[0]);
                    break;
            }
        }
#pragma warning disable CA1031 // Without this, a client that sends its login could not play either.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _logger.LogError(exception, "Could not prepare a playback. Clients that do not send their login may be refused");
        }
    }

    private static object? Argument(ActionExecutingContext context, string name)
        => context.ActionArguments.TryGetValue(name, out var value) ? value : null;

    // Jellyfin takes these from the query first, and then from the body, whose type is in Jellyfin.Api.
    private static Guid? LiveItem(ActionExecutingContext context)
        => (Argument(context, "itemId") ?? Body(context, "ItemId")) as Guid?;

    private static string? LiveSession(ActionExecutingContext context)
        => (Argument(context, "playSessionId") ?? Body(context, "PlaySessionId")) as string;

    private static object? Body(ActionExecutingContext context, string property)
        => Argument(context, "openLiveStreamDto") is { } body ? body.GetType().GetProperty(property)?.GetValue(body) : null;

    private static T Copy<T>(T original)
        where T : class
        => (T)_shallowCopy.Invoke(original, null)!;

    private Grant GrantFor(Caller caller, Guid item, IReadOnlyCollection<MediaSourceInfo> sources)
        => Grant.For(caller, item, sources, _clock.GetUtcNow() + _configuration.Current.GrantLifetime);

    private MediaSourceInfo[] HandOut(ClaimsPrincipal user, Caller caller, Guid item, IReadOnlyList<MediaSourceInfo> sources)
    {
        var settings = _configuration.Current;
        bool Uses(CredentialKinds kind) => _registry.All.Any(module => module.Accepts.HasFlag(kind) && settings.ModeOf(module) != ModuleMode.Off);

        var signTags = settings.GetsSignedTag(user.FindFirstValue(JellyfinClaims.Client)) && Uses(CredentialKinds.Tag);
        var signPasses = Uses(CredentialKinds.AttachmentPass);
        var expires = _clock.GetUtcNow() + settings.GrantLifetime;

        // Jellyfin may hold on to these objects, as it does for an open live stream, so change copies.
        return sources.Select(original =>
        {
            var source = Copy(original);
            if (signTags)
            {
                source.ETag = _tags.Sign(TagPurpose.Playback, caller, new MediaRequest(item, source.Id, source.LiveStreamId), expires);
            }

            if (signPasses && source.MediaAttachments is { Count: > 0 } attachments)
            {
                var pass = _tags.Sign(TagPurpose.Attachment, caller, new MediaRequest(item, source.Id), expires);
                source.MediaAttachments = attachments.Select(attachment => WithPass(attachment, pass)).ToArray();
            }

            return source;
        }).ToArray();
    }

    private static MediaAttachment WithPass(MediaAttachment original, string pass)
    {
        if (string.IsNullOrEmpty(original.DeliveryUrl))
        {
            return original;
        }

        var attachment = Copy(original);
        attachment.DeliveryUrl += (original.DeliveryUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?") + CredentialResolver.PassName + "=" + pass;
        return attachment;
    }
}
