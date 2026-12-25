using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// What comparing a request's image tag with the picture's own shows.
/// </summary>
public enum ImageTagResult
{
    /// <summary>The tag is the picture's.</summary>
    Right,

    /// <summary>The tag is another picture's, out of date or made up.</summary>
    Wrong,

    /// <summary>There is a picture, and the request has no tag.</summary>
    Absent,

    /// <summary>There is no such picture, so there is nothing to protect.</summary>
    NoImage
}

/// <summary>
/// Checks the tags Jellyfin puts in image addresses. Jellyfin gives them out with an item's details,
/// which take a login, but does not check them itself. A tag shows that somebody was given the
/// address. It does not show who is asking.
/// </summary>
public sealed class ImageTagVerifier
{
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IChapterManager _chapters;
    private readonly IImageProcessor _images;

    /// <summary>
    /// Initializes a new instance of the <see cref="ImageTagVerifier"/> class.
    /// </summary>
    /// <param name="library">The server's items.</param>
    /// <param name="users">The server's users.</param>
    /// <param name="chapters">Videos' chapters, which have pictures of their own.</param>
    /// <param name="images">Makes the tags.</param>
    public ImageTagVerifier(ILibraryManager library, IUserManager users, IChapterManager chapters, IImageProcessor images)
    {
        _library = library;
        _users = users;
        _chapters = chapters;
        _images = images;
    }

    /// <summary>
    /// Checks a request's tag.
    /// </summary>
    /// <param name="wanted">What the request asks for.</param>
    /// <returns>What that shows.</returns>
    public ImageTagResult Check(ImageRequest wanted)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        var refused = wanted.Tag is null ? ImageTagResult.Absent : ImageTagResult.Wrong;
        if (wanted.Type is not { } type || (wanted.Name is null && (wanted.Id ?? Guid.Empty) == Guid.Empty))
        {
            // Jellyfin has no answer to this either.
            return refused;
        }

        if (wanted.Owner == ImageOwner.User)
        {
            return _users.GetUserById(wanted.Id!.Value) is { } user && _images.GetImageCacheTag(user) is { } tag
                ? Matches(wanted, tag) ? ImageTagResult.Right : refused
                : ImageTagResult.NoImage;
        }

        // Jellyfin looks an item up the same way when it answers, so both see the same pictures. For
        // some names that also creates the item, as it would without this plugin.
        if (Find(wanted) is not { } item)
        {
            return ImageTagResult.NoImage;
        }

        // Clients leave the index out, or send the tag of another picture of the same kind.
        var tags = type == ImageType.Chapter
            ? _chapters.GetChapters(item.Id).Select(chapter => _images.GetImageCacheTag(item, chapter))
            : item.GetImages(type).Select(image => _images.GetImageCacheTag(item, image));
        return tags.Any(tag => Matches(wanted, tag)) ? ImageTagResult.Right
            : wanted.Index is { } index && item.GetImageInfo(type, index) is null ? ImageTagResult.NoImage
            : refused;
    }

    private static bool Matches(ImageRequest wanted, string? tag)
        => wanted.Tag is not null
            && tag is not null
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(wanted.Tag), Encoding.UTF8.GetBytes(tag));

    private BaseItem? Find(ImageRequest wanted) => wanted.Owner switch
    {
        ImageOwner.Artist => _library.GetArtist(wanted.Name!),
        ImageOwner.Genre => _library.GetGenre(wanted.Name!),
        ImageOwner.MusicGenre => _library.GetMusicGenre(wanted.Name!),
        ImageOwner.Person => _library.GetPerson(wanted.Name!),
        ImageOwner.Studio => _library.GetStudio(wanted.Name!),
        _ => _library.GetItemById(wanted.Id!.Value)
    };
}
