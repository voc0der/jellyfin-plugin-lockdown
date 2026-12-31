using System.Net;
using Jellyfin.Data;
using Jellyfin.Data.Queries;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Entities.Security;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Filters;
using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Notifications;
using Jellyfin.Plugin.Webhook;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Security;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Jellyfin.Plugin.Lockdown.Tests;

/// <summary>
/// The plugin as the server would build it, on top of a make-believe Jellyfin.
/// </summary>
public sealed class World : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly List<Device> _devices = [];
    private readonly List<AuthenticationInfo> _keys = [];

    public World(IReadOnlyList<ActionDescriptor>? actions = null)
    {
        Folder = Directory.CreateTempSubdirectory("lockdown-tests").FullName;

        var paths = Substitute.For<IApplicationPaths>();
        paths.DataPath.Returns(Folder);
        Users.GetUserById(Arg.Any<Guid>()).Returns(call => Known.Find(user => user.Id == call.Arg<Guid>()));
        Devices.GetDevices(Arg.Any<DeviceQuery>()).Returns(call =>
            new QueryResult<Device>(_devices.Where(device => device.UserId == call.Arg<DeviceQuery>().UserId).ToArray()));
        Authorization.GetAuthorizationInfo(Arg.Any<HttpRequest>()).Returns(call => Identify(call.Arg<HttpRequest>()));
        var keys = Substitute.For<IAuthenticationManager>();
        keys.GetApiKeys().Returns(_ => _keys.ToArray());
        var configuration = Substitute.For<IServerConfigurationManager>();
        configuration.GetConfiguration("network").Returns(Network);
        configuration.GetConfiguration("encoding").Returns(new EncodingOptions { TranscodingTempPath = TranscodeFolder });
        configuration.Configuration.Returns(Server);
        var descriptors = Substitute.For<IActionDescriptorCollectionProvider>();
        descriptors.ActionDescriptors.Returns(new ActionDescriptorCollection(actions ?? [], 1));

        // As Jellyfin makes them: from the picture's owner and the time it last changed.
        Images.GetImageCacheTag(Arg.Any<BaseItem>(), Arg.Any<ItemImageInfo>()).Returns(call => Tag(call.Arg<BaseItem>().Name, call.Arg<ItemImageInfo>().DateModified));
        Images.GetImageCacheTag(Arg.Any<BaseItem>(), Arg.Any<ChapterInfo>()).Returns(call =>
            call.Arg<ChapterInfo>() is { ImagePath: not null } chapter ? Tag(call.Arg<BaseItem>().Name, chapter.ImageDateModified) : null);
        Images.GetImageCacheTag(Arg.Any<User>()).Returns(call =>
            call.Arg<User>() is { ProfileImage: { } picture } user ? Tag(user.Username, picture.LastModified) : null);
        BaseItem.ChapterManager = Chapters;
        var plugins = Substitute.For<IPluginManager>();
        plugins.GetPlugin(WebhookBridge.WebhookId).Returns(_ => Webhook is null ? null : new LocalPlugin(Folder, true, new PluginManifest()) { Instance = Webhook });
        var server = Substitute.For<IServerApplicationHost>();
        server.SystemId.Returns("server-id");
        server.FriendlyName.Returns("The \"server\"");
        server.ApplicationVersionString.Returns("12.4.0");

        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(Log));
        // The default policy here asks for a login, as Jellyfin's does.
        services.AddAuthorizationCore();
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton(paths);
        services.AddSingleton(Users);
        services.AddSingleton(Devices);
        services.AddSingleton(Library);
        services.AddSingleton(Chapters);
        services.AddSingleton(Images);
        services.AddSingleton(Authorization);
        services.AddSingleton(Transcodes);
        services.AddSingleton(Sessions);
        services.AddSingleton(configuration);
        services.AddSingleton(descriptors);
        services.AddScoped(_ => keys);
        services.AddSingleton(plugins);
        services.AddSingleton(server);
        services.AddScoped(_ => Sender);
        new PluginServiceRegistrator().RegisterServices(services, server);
        services.AddSingleton<SettingsStore>(provider => new Store(this, provider.GetRequiredService<ModuleRegistry>()));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    public string Folder { get; }

    public string TranscodeFolder => Path.Combine(Folder, "transcodes");

    public Clock Clock { get; } = new();

    public LogLines Log { get; } = new();

    public PluginConfiguration Settings { get; set; } = new();

    public NetworkConfiguration Network { get; } = new();

    public ServerConfiguration Server { get; } = new() { IsStartupWizardCompleted = true };

    public List<User> Known { get; } = [];

    public IUserManager Users { get; } = Substitute.For<IUserManager>();

    public IDeviceManager Devices { get; } = Substitute.For<IDeviceManager>();

    public ILibraryManager Library { get; } = Substitute.For<ILibraryManager>();

    public IChapterManager Chapters { get; } = Substitute.For<IChapterManager>();

    public IImageProcessor Images { get; } = Substitute.For<IImageProcessor>();

    public IAuthorizationContext Authorization { get; } = Substitute.For<IAuthorizationContext>();

    public ITranscodeManager Transcodes { get; } = Substitute.For<ITranscodeManager>();

    public ISessionManager Sessions { get; } = Substitute.For<ISessionManager>();

    /// <summary>Gets or sets the Webhook plugin, or <c>null</c> on a server that does not have it.</summary>
    public IPlugin? Webhook { get; set; }

    public IWebhookSender Sender { get; } = Substitute.For<IWebhookSender>();

    public LockdownPaths Paths => Get<LockdownPaths>();

    public T Get<T>()
        where T : notnull
        => _services.GetRequiredService<T>();

    public void Set(params (string Module, ModuleMode Mode)[] modes)
        => Settings = new PluginConfiguration
        {
            Modules = modes.Select(mode => new ModuleSetting { Id = mode.Module, Mode = mode.Mode.ToString() }).ToArray(),
            GrantHours = Settings.GrantHours,
            SignedTagClients = Settings.SignedTagClients,
            MediaExemptNetworks = Settings.MediaExemptNetworks,
            ImageExemptNetworks = Settings.ImageExemptNetworks,
            LoginNetworks = Settings.LoginNetworks,
            AllowRecentLogins = Settings.AllowRecentLogins,
            RecentLoginMinutes = Settings.RecentLoginMinutes,
            LoginRequired = Settings.LoginRequired,
            HidePlugins = Settings.HidePlugins,
            ShownToStrangers = Settings.ShownToStrangers
        };

    /// <summary>Adds a user, and signs them in.</summary>
    public (User User, string Token) SignIn(string name = "viewer")
    {
        var user = new User(name, "auth", "reset");
        user.AddDefaultPermissions();
        Known.Add(user);
        return (user, AddLogin(user));
    }

    public string AddLogin(User user)
    {
        var token = Guid.NewGuid().ToString("N");
        _devices.Add(new Device(user.Id, "app", "1", "device", Guid.NewGuid().ToString()) { AccessToken = token });
        return token;
    }

    public void SignOut(string token) => _devices.RemoveAll(device => device.AccessToken == token);

    public string AddApiKey()
    {
        var token = Guid.NewGuid().ToString("N");
        _keys.Add(new AuthenticationInfo { AccessToken = token });
        return token;
    }

    public void DeleteApiKeys() => _keys.Clear();

    /// <summary>Adds an item that only some users may see.</summary>
    public Guid AddItem(string name, Func<User, bool>? visible = null)
    {
        var item = new Item(visible ?? (_ => true)) { Id = Guid.NewGuid(), Name = name };
        Library.GetItemById(item.Id).Returns(item);
        return item.Id;
    }

    public static string Tag(string owner, DateTime changed) => $"tag-{owner}-{changed.Ticks}";

    /// <summary>Gives an item a picture.</summary>
    /// <returns>Its tag.</returns>
    public static string AddPicture(BaseItem item, ImageType type)
    {
        var picture = new ItemImageInfo { Type = type, Path = $"/pictures/{item.ImageInfos.Length}.jpg", DateModified = new DateTime(2026, 1, 1 + item.ImageInfos.Length) };
        item.ImageInfos = [.. item.ImageInfos, picture];
        return Tag(item.Name, picture.DateModified);
    }

    public void Transcoding(string playSessionId, string mediaSourceId)
    {
        var job = new TranscodingJob(Substitute.For<ILogger<TranscodingJob>>()) { MediaSource = new MediaSourceInfo { Id = mediaSourceId } };
        Transcodes.GetTranscodingJob(playSessionId).Returns(job);
    }

    /// <summary>Starts a transcode that old HLS segments come from.</summary>
    public void TranscodingTo(string playlist, string? mediaSourceId)
    {
        var job = new TranscodingJob(Substitute.For<ILogger<TranscodingJob>>()) { MediaSource = new MediaSourceInfo { Id = mediaSourceId } };
        Transcodes.GetTranscodingJob(Path.Combine(TranscodeFolder, playlist + ".m3u8"), TranscodingJobType.Hls).Returns(job);
    }

    public void StopTranscoding(string playlist)
        => Transcodes.GetTranscodingJob(Path.Combine(TranscodeFolder, playlist + ".m3u8"), TranscodingJobType.Hls).Returns((TranscodingJob?)null);

    /// <summary>Asks the filter about an action.</summary>
    /// <returns>The status it is refused with, or <c>null</c> if it is let through.</returns>
    public Task<int?> Ask(string controller, string action, HttpContext http)
        => Ask(new ControllerActionDescriptor { ControllerName = controller, ActionName = action }, http);

    /// <summary>Asks the filter about an action, as the server describes it.</summary>
    /// <returns>The status it is refused with, or <c>null</c> if it is let through.</returns>
    public async Task<int?> Ask(ActionDescriptor action, HttpContext http)
    {
        var context = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), action), []);
        await Get<LockdownAuthorizationFilter>().OnAuthorizationAsync(context);
        return (context.Result as StatusCodeResult)?.StatusCode;
    }

    /// <summary>Makes a request, from an address nobody has listed.</summary>
    public DefaultHttpContext Request(string? query = null, params (string Name, string Value)[] route)
    {
        var http = new DefaultHttpContext { RequestServices = _services.CreateScope().ServiceProvider };
        http.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        http.Request.QueryString = new QueryString(query is null ? null : "?" + query);
        foreach (var (name, value) in route)
        {
            http.Request.RouteValues[name] = value;
        }

        return http;
    }

    public void Dispose()
    {
        _services.Dispose();
        Directory.Delete(Folder, recursive: true);
    }

    // What Jellyfin does with the header the plugin builds.
    private AuthorizationInfo Identify(HttpRequest request)
    {
        var token = request.Headers.Authorization.ToString().Split("Token=\"")[1].TrimEnd('"');
        if (_keys.Exists(key => key.AccessToken == token))
        {
            return new AuthorizationInfo { IsAuthenticated = true, IsApiKey = true, Token = token };
        }

        var device = _devices.Find(candidate => candidate.AccessToken == token);
        return device is null
            ? new AuthorizationInfo { Token = token }
            : new AuthorizationInfo { IsAuthenticated = true, Token = token, User = Known.Find(user => user.Id == device.UserId) };
    }

    private sealed class Item(Func<User, bool> visible) : Video
    {
        public override bool IsVisibleStandalone(User user) => visible(user);
    }

    private sealed class Store(World world, ModuleRegistry registry) : SettingsStore(registry)
    {
        public override PluginConfiguration Saved => world.Settings;

        public override void Save(PluginConfiguration configuration) => world.Settings = configuration;
    }
}

public sealed class Clock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class LogLines : ILoggerProvider, ILogger
{
    public List<string> Lines { get; } = [];

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
        => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Lines.Add($"{logLevel}: {formatter(state, exception)} {exception?.Message}".Trim());

    public void Dispose()
    {
    }
}
