using System.ComponentModel;
using System.Net;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Jellyfin.Plugin.Lockdown.Tests;

/// <summary>
/// Mutation fuzzing of the whole filter, as a stranger meets it: every module's real actions, asked
/// with thousands of addresses, tags, tokens and headers that are almost right.
/// </summary>
/// <remarks>
/// The unit tests check one example of each attack. A check that refuses those and accepts a
/// variation passes all of them. See <see cref="FuzzCampaign"/> for seeds and replay.
/// </remarks>
[Trait("Category", "Fuzz")]
public sealed class SecurityFuzzTests : IDisposable
{
    private static readonly string[] QueryNames =
        ["tag", "Tag", "lockdown", "api_key", "ApiKey", "playSessionId", "mediaSourceId", "liveStreamId", "itemId", "params", "static", "userId", "imageIndex", "name"];

    private static readonly string[] RouteNames =
        ["itemId", "routeItemId", "videoId", "routeMediaSourceId", "mediaSourceId", "segmentId", "playlistId", "name", "imageType", "imageIndex", "userId", "tag", "container"];

    private static readonly string[] HeaderNames =
        ["Authorization", "X-Emby-Authorization", "X-Emby-Token", "X-MediaBrowser-Token", "X-Forwarded-For", "x-forwarded-for", "X-Forwarded-Host", "X-Original-For", "X-Real-IP", "Forwarded", "Via", "Cookie", "Range"];

    private readonly ITestOutputHelper _output;
    private readonly World _world = new();
    private readonly Guid _film;
    private readonly string _poster;
    private readonly string[] _backdrops;
    private readonly string _token;
    private readonly string _playback;
    private readonly string _attachment;

    public SecurityFuzzTests(ITestOutputHelper output)
    {
        _output = output;
        _film = _world.AddItem("The film");
        var film = _world.Library.GetItemById(_film)!;
        _poster = World.AddPicture(film, ImageType.Primary);
        _backdrops = [World.AddPicture(film, ImageType.Backdrop), World.AddPicture(film, ImageType.Backdrop)];
        (var user, _token) = _world.SignIn();
        var caller = new Caller(user.Id, Caller.Hash(_token));
        var wanted = new MediaRequest(_film, _film.ToString("N"));
        var expires = _world.Clock.Now + TimeSpan.FromHours(6);
        _playback = _world.Get<TagSigner>().Sign(TagPurpose.Playback, caller, wanted, expires);
        _attachment = _world.Get<TagSigner>().Sign(TagPurpose.Attachment, caller, wanted, expires);
    }

    public sealed record Ask(string Controller, string Action, Dictionary<string, string> Route, string Query, string[][] Headers, string Address = "203.0.113.7");

    public void Dispose() => _world.Dispose();

    /// <summary>
    /// Whoever sends no working login, tag or playback session is told 401 by every protected media
    /// and image address, however it is written. Not let in, and not a failure of the check either.
    /// </summary>
    [Fact]
    public Task A_stranger_is_refused_everywhere()
    {
        var modules = Modules(ModuleGroup.Media, ModuleGroup.Images);
        _world.Set([.. modules.Select(module => (module.Id, module.Group == ModuleGroup.Media ? ModuleMode.Enforce : ModuleMode.RequireLogin))]);
        var actions = modules.SelectMany(module => module.Actions).ToArray();

        return new FuzzCampaign(_output).Run("stranger", (random, iteration) => Generate(random, iteration, actions), async ask =>
        {
            var http = Request(ask);
            if (Sent(http).Any(IsCredential))
            {
                // Mutation can put a real one back together. Whoever sends that is no stranger.
                return;
            }

            Assert.Equal(401, await _world.Ask(ask.Controller, ask.Action, http).ConfigureAwait(false));
        });
    }

    /// <summary>
    /// A picture that exists goes only to whoever has the tag of one of its kind, by every spelling of
    /// its address that Jellyfin would read as that picture.
    /// </summary>
    [Fact]
    public Task A_picture_needs_a_tag_of_its_kind()
    {
        _world.Set(("ItemImages", ModuleMode.RequireTag));
        ModuleAction[] actions = [.. Modules(ModuleGroup.Images).Single(module => module.Id == "ItemImages").Actions];
        string[] types = ["Primary", "primary", "PRIMARY", "0", " Primary", "Backdrop", "backdrop", "2", "+2", "Logo", "99", "Primary,Backdrop"];
        string[] indexes = ["0", "1", "00", "01", "+1", " 1", "1 ", "0x0", "0x1", "#1", "&h1", "-0", "2", "-1", "4294967296", "1.0"];
        string[] tags = ["", _poster, .. _backdrops, World.Tag("The film", DateTime.UnixEpoch), World.Tag("Another", new DateTime(2026, 1, 1))];

        return new FuzzCampaign(_output).Run(
            "image-tag",
            (random, iteration) =>
            {
                var action = FuzzInputs.Pick(random, actions);
                var inPath = random.Next(2) > 0;
                var route = new Dictionary<string, string>
                {
                    ["itemId"] = _film.ToString(FuzzInputs.Pick(random, ["N", "D", "B", "P"])),
                    ["imageType"] = random.Next(8) > 0 ? FuzzInputs.Pick(random, types) : FuzzInputs.Text(random, iteration, types)
                };
                var query = new List<string>();
                foreach (var (name, value) in new[]
                {
                    ("imageIndex", random.Next(8) > 0 ? FuzzInputs.Pick(random, indexes) : FuzzInputs.Text(random, iteration, indexes)),
                    ("tag", random.Next(3) > 0 ? FuzzInputs.Pick(random, tags) : FuzzInputs.Text(random, iteration, tags))
                })
                {
                    if (inPath)
                    {
                        route[name] = value;
                    }
                    else
                    {
                        query.Add(name + "=" + Uri.EscapeDataString(value));
                    }
                }

                return new Ask(action.Controller, action.Action, route, string.Join('&', query), []);
            },
            async ask =>
            {
                var http = Request(ask);
                if (await _world.Ask(ask.Controller, ask.Action, http).ConfigureAwait(false) is not null)
                {
                    return;
                }

                // Let through. Then either Jellyfin has no such picture, or the tag is the right one.
                // The address is read with the converters MVC itself binds it with.
                var type = Convert<ImageType>(Path(http, "imageType"));
                var text = Path(http, "imageIndex") ?? http.Request.Query["imageIndex"].ToString();
                var index = string.IsNullOrWhiteSpace(text) ? 0 : Convert<int>(text);
                string[]? right = (type, index) switch
                {
                    (ImageType.Primary, 0) => [_poster],
                    (ImageType.Backdrop, 0 or 1) => _backdrops,
                    _ => null
                };
                if (right is not null)
                {
                    Assert.Contains(Path(http, "tag") ?? http.Request.Query["tag"].ToString(), right);
                }
            });
    }

    /// <summary>
    /// A signed tag opens what it was signed for and nothing else, and one that was changed opens nothing.
    /// </summary>
    [Fact]
    public Task Only_the_tag_that_was_signed_is_read()
    {
        var signer = _world.Get<TagSigner>();
        var wanted = new MediaRequest(_film, _film.ToString("N"));
        Assert.NotNull(signer.Read(_playback, TagPurpose.Playback, wanted));
        return new FuzzCampaign(_output).Run(
            "signed-tag",
            (random, iteration) =>
            {
                var cut = random.Next(_playback.Length);
                var tag = random.Next(4) == 0 ? _playback[..cut] + _attachment[cut..] : FuzzInputs.Text(random, iteration, _playback, _attachment);
                return (Tag: tag, Source: FuzzInputs.Text(random, iteration, _film.ToString("N"), _film.ToString("D"), Guid.NewGuid().ToString("N")));
            },
            input =>
            {
                Assert.True(signer.Read(input.Tag, TagPurpose.Playback, wanted) is null || Same(input.Tag, _playback), "a tag nobody signed was read");
                Assert.True(signer.Read(input.Tag, TagPurpose.Attachment, wanted) is null || Same(input.Tag, _attachment), "a tag nobody signed was read as a pass");
                if (!Guid.TryParse(input.Source, out var source) || source != _film)
                {
                    Assert.Null(signer.Read(_playback, TagPurpose.Playback, wanted with { MediaSourceId = input.Source }));
                }
            });
    }

    /// <summary>
    /// What a caller writes in a header never puts them on an allow list, or makes them the server itself.
    /// </summary>
    [Fact]
    public Task No_header_changes_where_a_caller_is()
    {
        var modules = Modules(ModuleGroup.PreLogin);
        _world.Settings.LoginNetworks = ["10.0.0.0/8", "fd00::/8"];
        _world.Set([.. modules.Select(module => (module.Id, ModuleMode.RestrictToNetworks)), ("LiveTvFiles", ModuleMode.Enforce)]);
        var actions = modules.SelectMany(module => module.Actions).ToArray();
        string[] claims = ["10.0.0.1", "10.0.0.9", "10.0.0.9, 10.0.0.9", "127.0.0.1", "::1", "fd00::1", "10.0.0.1, 203.0.113.7", "for=10.0.0.1", "for=\"[::1]\"", "203.0.113.7,10.0.0.1", "localhost"];
        string[] proxied = ["X-Forwarded-For", "x-forwarded-for", "X-FORWARDED-FOR"];

        return new FuzzCampaign(_output).Run(
            "caller-address",
            (random, iteration) =>
            {
                string[][] headers = [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => new[] { FuzzInputs.Pick(random, HeaderNames), FuzzInputs.Text(random, iteration, claims) })];
                var action = FuzzInputs.Pick(random, actions);
                string[] forwarded = [FuzzInputs.Pick(random, proxied), FuzzInputs.Pick(random, claims)];
                return random.Next(4) switch
                {
                    // Through a proxy that is on the allow list itself.
                    0 => new Ask(action.Controller, action.Action, [], string.Empty, [.. headers, forwarded], "10.0.0.9"),
                    // Through a proxy on the server.
                    1 => new Ask("LiveTv", "GetLiveStreamFile", [], string.Empty, [.. headers, forwarded], "127.0.0.1"),
                    _ => new Ask(action.Controller, action.Action, [], string.Empty, headers)
                };
            },
            async ask => Assert.Equal(ask.Controller == "LiveTv" ? 401 : 403, await _world.Ask(ask.Controller, ask.Action, Request(ask)).ConfigureAwait(false)));
    }

    /// <summary>An entry of an allow list holds the address it names, or is refused; it never means something else.</summary>
    [Fact]
    public Task A_network_holds_the_address_it_was_written_with()
        => new FuzzCampaign(_output).Run(
            "network-list",
            (random, iteration) => FuzzInputs.Text(random, iteration, "10.0.0.0/8", "192.168.1.77/24", "203.0.113.7", "::1", "fd00::/8", "::ffff:10.0.0.1/104", "0.0.0.0/0", "1", "10.1", "0x0a.0.0.1", "010.0.0.1", "10.0.0.1/33", "10.0.0.1/-1", "10.0.0.1/8/8", "fe80::1%1/64"),
            text =>
            {
                if (!NetworkList.TryParse(text, out var network))
                {
                    Assert.True(new NetworkList([text]).IsEmpty);
                    return;
                }

                var parts = text.Trim().Split('/');
                var address = IPAddress.Parse(parts[0]);

                // .NET is unreliable for an IPv4 address in its IPv6 form. No caller has one: Jellyfin
                // turns it into plain IPv4 first.
                Assert.True(network.Contains(address) || address.IsIPv4MappedToIPv6);
                Assert.Equal(parts.Length == 2 ? int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : network.BaseAddress.GetAddressBytes().Length * 8, network.PrefixLength);
            });

    private static T? Convert<T>(string? text)
        where T : struct
    {
        try
        {
            return (T?)TypeDescriptor.GetConverter(typeof(T)).ConvertFromInvariantString(text ?? string.Empty);
        }
        catch (Exception error) when (error is ArgumentException or FormatException or NotSupportedException)
        {
            // Jellyfin answers 400.
            return null;
        }
    }

    private static string? Path(HttpContext http, string name) => http.Request.RouteValues[name]?.ToString();

    // White space and padding do not count in base64url, nor do the last character's spare bits.
    private static bool Same(string text, string tag)
    {
        var bare = string.Concat(text.Where(character => character is not (' ' or '\t' or '\r' or '\n' or '=' or '%')));
        return bare.Length == tag.Length && string.Equals(bare[..^1], tag[..^1], StringComparison.Ordinal);
    }

    private static IEnumerable<string> Sent(HttpContext http)
        => http.Request.Query.SelectMany(pair => pair.Value).Concat(http.Request.Headers.SelectMany(pair => pair.Value)).OfType<string>();

    private ModuleDefinition[] Modules(params ModuleGroup[] groups)
        => [.. _world.Get<ModuleRegistry>().All.Where(module => groups.Contains(module.Group))];

    private bool IsCredential(string text)
        => text.Contains(_token, StringComparison.OrdinalIgnoreCase) || Same(text, _playback) || Same(text, _attachment);

    private DefaultHttpContext Request(Ask ask)
    {
        var http = _world.Request(ask.Query, [.. ask.Route.Select(pair => (pair.Key, pair.Value))]);
        http.Connection.RemoteIpAddress = IPAddress.Parse(ask.Address);
        foreach (var header in ask.Headers)
        {
            http.Request.Headers.Append(header[0], header[1]);
        }

        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new ControllerActionDescriptor { ControllerName = ask.Controller, ActionName = ask.Action }), null));
        return http;
    }

    private Ask Generate(Random random, int iteration, ModuleAction[] actions)
    {
        var film = _film.ToString("N");
        string[] seeds =
        [
            _playback, _attachment, _token, film, _film.ToString("D"), _poster, string.Join(';', Enumerable.Repeat(film, 23)), "0123456789abcdef0123456789abcdef0", film + "-1", "Primary",
            $"MediaBrowser Client=\"x\", Token=\"{_token[1..]}\"", $"MediaBrowser Token=\"{_token[..^1]}\"", $"{_token[1..]}\", Token=\"",
        ];
        string Value() => random.Next(3) == 0 ? film : FuzzInputs.Mutate(random, FuzzInputs.Text(random, iteration, seeds));
        var action = actions[iteration % actions.Length];
        var query = string.Join('&', Enumerable.Range(0, random.Next(5)).Select(_ => FuzzInputs.Pick(random, QueryNames) + "=" + (random.Next(8) == 0 ? Value().Replace('\0', ' ') : Uri.EscapeDataString(Value()))));
        return new Ask(
            action.Controller,
            action.Action,
            RouteNames.Where(_ => random.Next(3) > 0).ToDictionary(name => name, _ => Value()),
            query,
            [.. Enumerable.Range(0, random.Next(3)).Select(_ => new[] { FuzzInputs.Pick(random, HeaderNames), Value() })]);
    }
}
