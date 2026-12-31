using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Filters;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ImageInfo = Jellyfin.Database.Implementations.Entities.ImageInfo;
using User = Jellyfin.Database.Implementations.Entities.User;

namespace Jellyfin.Plugin.Lockdown.Tests;

public sealed class ImageModulesTests : IDisposable
{
    private readonly World _world = new();
    private readonly BaseItem _film;
    private readonly string _poster;
    private readonly string[] _backdrops;

    public ImageModulesTests()
    {
        _film = _world.Library.GetItemById(_world.AddItem("The film"))!;
        _poster = World.AddPicture(_film, ImageType.Primary);
        _backdrops = [World.AddPicture(_film, ImageType.Backdrop), World.AddPicture(_film, ImageType.Backdrop)];
        Require(ModuleMode.RequireTag);
    }

    private IReadOnlyList<ActivityEntry> Entries => _world.Get<ActivityLog>().Entries;

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task ThePicturesOwnTagIsLetThroughAndNoOther()
    {
        Assert.Null(await Item($"tag={_poster}"));
        foreach (var query in new[] { null, "tag=", $"tag={_backdrops[0]}", $"tag={_poster.ToUpperInvariant()}", $"tag=wrong&tag={_poster}", $"tag={_poster}x" })
        {
            Assert.Equal(401, await Item(query));
        }

        Assert.Equal(
            ["Nothing says who is asking; it has no image tag", "Nothing says who is asking; its image tag is wrong or out of date"],
            Entries.Select(entry => entry.Activity.Reason).Order());
        Assert.All(Entries, entry => Assert.Equal(("Item images", "The film", Outcome.Blocked), (entry.Activity.Module, entry.Activity.Item, entry.Activity.Outcome)));
    }

    [Fact]
    public async Task AnyPictureOfTheSameKindWillDo()
    {
        foreach (var tag in _backdrops)
        {
            Assert.Null(await Item($"tag={tag}", "Backdrop"));
            Assert.Null(await Item($"tag={tag}&imageIndex=1", "backdrop"));
            Assert.Null(await Fetch("GetItemImageByIndex", $"tag={tag}", ("itemId", _film.Id.ToString()), ("imageType", "Backdrop"), ("imageIndex", "0")));
        }

        Assert.Equal(401, await Item($"tag={_poster}", "Backdrop"));
    }

    [Fact]
    public async Task TheOldAddressHasItsTagInThePath()
    {
        Task<int?> Old(string tag, string? query = null)
            => Fetch("GetItemImage2", query, ("itemId", _film.Id.ToString()), ("imageType", "Primary"), ("imageIndex", "0"), ("tag", tag));

        Assert.Null(await Old(_poster));
        Assert.Equal(401, await Old("wrong"));
        Assert.Equal(401, await Old("wrong", $"tag={_poster}"));
    }

    [Fact]
    public async Task WhatDoesNotExistIsLeftForJellyfinToSay()
    {
        Assert.Null(await Item(null, "Logo"));
        Assert.Null(await Item("imageIndex=2", "Backdrop"));
        Assert.Null(await Item("tag=wrong", id: Guid.NewGuid()));
        Assert.Empty(Entries);
    }

    [Theory]
    [InlineData("Backdrop", "0x7")]
    [InlineData("Backdrop", "-1")]
    [InlineData("Backdrop", " 7")]
    [InlineData("Backdrop", "99999999999")]
    [InlineData("Poster", "0")]
    [InlineData("99", "0")]
    public async Task WhatCannotBeReadIsNotTakenForMissing(string type, string index)
        => Assert.Equal(401, await Item($"imageIndex={Uri.EscapeDataString(index)}", type));

    [Fact]
    public async Task NorIsARequestForNothing()
    {
        Assert.Equal(401, await Item(null, id: Guid.Empty));
        Assert.Equal(401, await Fetch("GetItemImage", null, ("itemId", "nonsense"), ("imageType", "Primary")));
        Assert.Equal(401, await Fetch("GetUserImage", null));
        Assert.Equal(401, await Fetch("GetUserImage", $"userId={Guid.Empty}&tag=wrong"));
    }

    [Fact]
    public async Task ChaptersHavePicturesOfTheirOwn()
    {
        var taken = new DateTime(2026, 2, 2);
        ChapterInfo[] chapters = [new(), new() { ImagePath = "/pictures/chapter.jpg", ImageDateModified = taken }];
        _world.Chapters.GetChapters(_film.Id).Returns(chapters);
        _world.Chapters.GetChapter(_film.Id, Arg.Any<int>()).Returns(call => chapters.ElementAtOrDefault(call.Arg<int>()));

        Assert.Null(await Item($"imageIndex=1&tag={World.Tag("The film", taken)}", "Chapter"));
        Assert.Equal(401, await Item($"imageIndex=1&tag={_poster}", "Chapter"));
        Assert.Equal(401, await Item("imageIndex=0x1", "Chapter"));
        // The first chapter has no picture, and there is no third.
        Assert.Null(await Item(null, "Chapter"));
        Assert.Null(await Item("imageIndex=2", "Chapter"));
    }

    [Theory]
    [InlineData("GetArtistImage")]
    [InlineData("GetGenreImage")]
    [InlineData("GetGenreImageByIndex")]
    [InlineData("GetMusicGenreImage")]
    [InlineData("GetMusicGenreImageByIndex")]
    [InlineData("GetPersonImage")]
    [InlineData("GetPersonImageByIndex")]
    [InlineData("GetStudioImage")]
    [InlineData("GetStudioImageByIndex")]
    public async Task ANameIsLookedUpAsWhatItIsANameOf(string action)
    {
        // The same name for everything, so a mix-up would find the wrong tag.
        T Named<T>(T item)
            where T : BaseItem
        {
            item.Name = $"{typeof(T).Name} One";
            World.AddPicture(item, ImageType.Primary);
            return item;
        }

        var library = _world.Library;
        library.GetArtist("One").Returns(Named(new MusicArtist()));
        library.GetGenre("One").Returns(Named(new Genre()));
        library.GetMusicGenre("One").Returns(Named(new MusicGenre()));
        library.GetPerson("One").Returns(Named(new Person()));
        library.GetStudio("One").Returns(Named(new Studio()));
        Task<int?> Look(string query, string name = "One") => Fetch(action, query, ("name", name), ("imageType", "Primary"));

        var kind = action[3..].Split("Image")[0];
        var right = World.Tag($"{(kind == "Artist" ? "MusicArtist" : kind)} One", new DateTime(2026, 1, 1));
        Assert.Null(await Look($"tag={right}"));
        foreach (var other in new[] { "MusicArtist", "Genre", "MusicGenre", "Person", "Studio" })
        {
            var tag = World.Tag($"{other} One", new DateTime(2026, 1, 1));
            Assert.Equal(tag == right ? null : 401, await Look($"tag={tag}"));
        }

        Assert.Equal(401, await Look("tag=wrong"));
        if (kind == "Person")
        {
            library.GetPerson("Nobody").Returns((Person?)null);
            Assert.Null(await Look("tag=wrong", "Nobody"));
        }
    }

    [Fact]
    public async Task AnImageActionNobodyHasExplainedIsRefused()
    {
        Assert.Equal(503, await Run("GetPersonImage", _world.Request(null, ("name", "One"), ("imageType", "Primary"))));
        Assert.Contains("NamedImages could not check a request, and refused it", Assert.Single(_world.Log.Lines));
    }

    [Theory]
    [InlineData("GetUserImage", false)]
    [InlineData("GetUserImageLegacy", true)]
    [InlineData("GetUserImageByIndexLegacy", true)]
    public async Task AProfilePictureHasOneTag(string action, bool inPath)
    {
        var (user, _) = _world.SignIn();
        var (plain, _) = _world.SignIn("plain");
        user.ProfileImage = new ImageInfo("/pictures/viewer.jpg") { LastModified = new DateTime(2026, 3, 3) };
        Task<int?> Picture(Guid id, string query) => inPath
            ? Fetch(action, query, ("userId", id.ToString("N")), ("imageType", "anything"), ("imageIndex", "9"))
            : Fetch(action, $"userId={id}&{query}");

        Assert.Null(await Picture(user.Id, $"tag={World.Tag("viewer", new DateTime(2026, 3, 3))}"));
        Assert.Equal(401, await Picture(user.Id, "tag=wrong"));
        Assert.Equal(401, await Picture(user.Id, string.Empty));
        Assert.Null(await Picture(plain.Id, string.Empty));
        Assert.Null(await Picture(Guid.NewGuid(), string.Empty));
    }

    [Fact]
    public async Task ALoginNeedsNoTagAndStillShowsOnlyWhatTheUserMaySee()
    {
        var (user, token) = _world.SignIn();
        var hidden = _world.Library.GetItemById(_world.AddItem("Hidden", viewer => viewer.Id != user.Id))!;
        var tag = World.AddPicture(hidden, ImageType.Primary);

        foreach (var mode in new[] { ModuleMode.RequireTag, ModuleMode.RequireLogin })
        {
            Require(mode);
            Assert.Null(await Item($"api_key={token}"));
            Assert.Null(await Run("GetItemImage", Signed(_film.Id, user, token)));
            Assert.Equal(404, await Item($"api_key={token}&tag={tag}", id: hidden.Id));
            Assert.Null(await Fetch("GetUserImage", $"api_key={token}"));
        }
    }

    [Fact]
    public async Task RequireLoginTakesNoTagAndLooksNothingUp()
    {
        Require(ModuleMode.RequireLogin);

        Assert.Equal(401, await Item($"tag={_poster}"));
        Assert.Equal(401, await Item(null, "Logo"));
        Assert.Equal(401, await Fetch("GetGenreImage", null, ("name", "Made up"), ("imageType", "Primary")));
        // Looking a genre up creates it.
        _world.Library.DidNotReceive().GetGenre(Arg.Any<string>());
    }

    [Fact]
    public async Task LogOnlySaysWhatEachModeWouldDo()
    {
        Require(ModuleMode.LogOnly);
        foreach (var query in new[] { null, "tag=wrong", $"tag={_poster}", "imageIndex=5" })
        {
            Assert.Null(await Item(query));
        }

        Assert.Equal(
            [
                "Nothing says who is asking; it has no image tag",
                "Nothing says who is asking; its image tag is right, so only Require a login would refuse it",
                "Nothing says who is asking; its image tag is wrong or out of date",
                "Nothing says who is asking; there is no such image, so only Require a login would refuse it"
            ],
            Entries.Select(entry => entry.Activity.Reason).Order(StringComparer.Ordinal));
        Assert.All(Entries, entry => Assert.Equal(Outcome.WouldBeBlocked, entry.Activity.Outcome));
    }

    [Fact]
    public async Task AFailureToMakeATagRefuses()
    {
        _world.Images.GetImageCacheTag(Arg.Any<BaseItem>(), Arg.Any<ItemImageInfo>()).Throws(new IOException("broken"));

        Assert.Equal(503, await Item($"tag={_poster}"));
    }

    [Fact]
    public async Task ANewPictureEndsTheOldTag()
    {
        Assert.Null(await Item($"tag={_poster}"));
        _film.ImageInfos[0].DateModified += TimeSpan.FromSeconds(1);

        Assert.Equal(401, await Item($"tag={_poster}"));
        Assert.DoesNotContain(_poster, string.Join('\n', _world.Log.Lines.Concat(Entries.Select(entry => entry.ToString()))));
    }

    private void Require(ModuleMode mode) => _world.Set(("ItemImages", mode), ("NamedImages", mode), ("UserImages", mode));

    private DefaultHttpContext Signed(Guid item, User user, string token)
    {
        var http = _world.Request(null, ("itemId", item.ToString()), ("imageType", "Primary"));
        http.User = JellyfinClaims.For(user, token);
        return http;
    }

    private Task<int?> Item(string? query, string type = "Primary", Guid? id = null)
        => Fetch("GetItemImage", query, ("itemId", (id ?? _film.Id).ToString()), ("imageType", type));

    private Task<int?> Fetch(string action, string? query, params (string Name, string Value)[] route)
    {
        var http = _world.Request(query, route);
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new ControllerActionDescriptor { ControllerName = "Image", ActionName = action }), null));
        return Run(action, http);
    }

    private async Task<int?> Run(string action, HttpContext http)
    {
        var descriptor = new ControllerActionDescriptor { ControllerName = "Image", ActionName = action };
        var context = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), descriptor), []);
        await _world.Get<LockdownAuthorizationFilter>().OnAuthorizationAsync(context);
        return (context.Result as StatusCodeResult)?.StatusCode;
    }
}
