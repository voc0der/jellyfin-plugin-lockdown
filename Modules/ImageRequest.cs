using System.Globalization;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Jellyfin.Plugin.Lockdown.Modules;

/// <summary>
/// What a picture belongs to.
/// </summary>
public enum ImageOwner
{
    /// <summary>An item, by ID.</summary>
    Item,

    /// <summary>An artist, by name.</summary>
    Artist,

    /// <summary>A genre, by name.</summary>
    Genre,

    /// <summary>A music genre, by name.</summary>
    MusicGenre,

    /// <summary>A person, by name.</summary>
    Person,

    /// <summary>A studio, by name.</summary>
    Studio,

    /// <summary>A user, by ID.</summary>
    User
}

/// <summary>
/// The picture Jellyfin will serve in answer to a request.
/// </summary>
/// <param name="Owner">What it belongs to.</param>
/// <param name="Id">The owner's ID, or <c>null</c> if it goes by name or the request has none.</param>
/// <param name="Name">The owner's name, or <c>null</c> if it goes by ID.</param>
/// <param name="Type">The kind of picture, or <c>null</c> if that cannot be read.</param>
/// <param name="Index">Which one of that kind, or <c>null</c> if that cannot be read.</param>
/// <param name="Tag">The tag the caller sent.</param>
public sealed record ImageRequest(ImageOwner Owner, Guid? Id, string? Name, ImageType? Type, int? Index, string? Tag)
{
    /// <summary>
    /// Reads a request for an item's picture.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>What it asks for.</returns>
    public static ImageRequest OfItem(HttpRequest request)
        => new(ImageOwner.Item, MediaRequest.RouteItem(request, "itemId"), null, KindOf(request), IndexOf(request), TagOf(request));

    /// <summary>
    /// Reads a request for a picture that goes by its owner's name.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>What it asks for.</returns>
    public static ImageRequest OfName(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Only the action says what the name is a name of.
        var action = request.HttpContext.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>()?.ActionName;
        var owner = action switch
        {
            "GetArtistImage" => ImageOwner.Artist,
            "GetGenreImage" or "GetGenreImageByIndex" => ImageOwner.Genre,
            "GetMusicGenreImage" or "GetMusicGenreImageByIndex" => ImageOwner.MusicGenre,
            "GetPersonImage" or "GetPersonImageByIndex" => ImageOwner.Person,
            "GetStudioImage" or "GetStudioImageByIndex" => ImageOwner.Studio,
            _ => throw new InvalidOperationException($"Nothing says whose pictures {action} serves")
        };
        return new ImageRequest(owner, null, MediaRequest.Route(request, "name"), KindOf(request), IndexOf(request), TagOf(request));
    }

    /// <summary>
    /// Reads a request for a user's profile picture.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>What it asks for.</returns>
    public static ImageRequest OfUser(HttpRequest request)
    {
        // Only the old addresses have the user in the path. A user has one picture, and Jellyfin
        // ignores the type and index those addresses also have.
        var user = MediaRequest.RouteItem(request, "userId")
            ?? (Guid.TryParse(MediaRequest.Query(request, "userId"), out var id) ? id : null);
        return new ImageRequest(ImageOwner.User, user, null, ImageType.Profile, 0, TagOf(request));
    }

    private static string? TagOf(HttpRequest request) => MediaRequest.Route(request, "tag") ?? MediaRequest.Query(request, "tag");

    private static ImageType? KindOf(HttpRequest request)
        => Enum.TryParse<ImageType>(MediaRequest.Route(request, "imageType"), ignoreCase: true, out var type) && Enum.IsDefined(type) ? type : null;

    // Jellyfin also reads forms such as 0x1. Taking one of those for a number that has no picture would
    // let the request through, so anything but plain digits counts as unreadable.
    private static int? IndexOf(HttpRequest request)
        => (MediaRequest.Route(request, "imageIndex") ?? MediaRequest.Query(request, "imageIndex")) is not { } text ? 0
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : null;
}
