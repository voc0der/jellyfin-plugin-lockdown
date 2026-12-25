using System.Text.RegularExpressions;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Rules;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.Lockdown.Filters;

/// <summary>
/// Notes who has been given an old HLS playlist, so that they can fetch the segments on it. Jellyfin
/// itself asks for a login before it gives one out.
/// </summary>
public sealed class LivePlaylistFilter : IAsyncActionFilter
{
    // Segments are listed as hls/0123456789abcdef0123456789abcdef/0123456789abcdef0123456789abcdef7.ts
    private static readonly Regex _segmentFolder = new(@"\bhls/(?<playlist>[0-9a-f]{32})/", RegexOptions.CultureInvariant);

    private readonly ClientAddress _addresses;
    private readonly PlaylistGrants _grants;

    /// <summary>
    /// Initializes a new instance of the <see cref="LivePlaylistFilter"/> class.
    /// </summary>
    /// <param name="addresses">Finds out where a request comes from.</param>
    /// <param name="grants">Keeps who was given what.</param>
    public LivePlaylistFilter(ClientAddress addresses, PlaylistGrants grants)
    {
        _addresses = addresses;
        _grants = grants;
    }

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var executed = await next().ConfigureAwait(false);
        var http = context.HttpContext;
        if (context.ActionDescriptor is ControllerActionDescriptor { ControllerName: "DynamicHls", ActionName: "GetLiveHlsStream" }
            && executed.Result is ContentResult { Content: { } content }
            && _segmentFolder.Match(content) is { Success: true } folder
            && MediaRequest.FromItem(http.Request).ItemId is { } item
            && Caller.From(http.User) is { } caller
            && _addresses.Trusted(http) is { } address)
        {
            _grants.Add(address, folder.Groups["playlist"].Value, caller, item);
        }
    }
}
