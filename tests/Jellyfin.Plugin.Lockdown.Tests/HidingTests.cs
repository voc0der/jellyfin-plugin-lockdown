using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using Jellyfin.Plugin.Lockdown.Api;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Filters;
using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Rules;
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NSubstitute.Extensions;

namespace Jellyfin.Plugin.Lockdown.Tests;

/// <summary>
/// Hiding plugins from strangers.
/// </summary>
public sealed class HidingTests : IDisposable
{
    private const string Everything = "open signed-in 405 jellyfin", JellyfinsOwn = "jellyfin";

    private const string Id = "Jellyfin.Plugin.Lockdown.Tests/Calendar.GetImage";

    private const string Page = "<!doctype html><html><head><link rel=\"manifest\" href=\"manifest.json\"><style>a{}</style><script defer=\"defer\" src=\"main.bundle.js?1\"></script>"
        + "<link href=\"main.css?1\" rel=\"stylesheet\"></head><body><div></div></body></html>";

    private static readonly Endpoint _open = Plugins("GetImage");
    private static readonly Endpoint _signedIn = Plugins("GetHint", new AuthorizeAttribute());
    private static readonly Endpoint _notAllowed = new(null, EndpointMetadataCollection.Empty, "405 HTTP Method Not Supported");
    private static readonly Endpoint _jellyfins = Route(new ControllerActionDescriptor { ControllerName = "System", ActionName = "GetSystemInfo", ControllerTypeInfo = JellyfinType("Jellyfin.Api") });

    private readonly World _world = new();

    public HidingTests()
    {
        _world.Settings.HidePlugins = true;
    }

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task AStrangerFindsNothingOfAPlugin()
    {
        Assert.Equal(JellyfinsOwn, await Find(_world.Request()));

        // The one that asks for a login itself would have refused them anyway.
        Assert.Equal(
            new Activity("/Calendar/GetImage", string.Empty, "203.0.113.7", string.Empty, "Plugins are hidden from strangers", Outcome.Blocked),
            Assert.Single(_world.Get<ActivityLog>().Entries).Activity);
    }

    [Fact]
    public async Task NothingIsHiddenUntilAnAdminSaysSo_OrWithTheKillSwitch()
    {
        _world.Settings = new PluginConfiguration();
        Assert.Equal(Everything, await Find(_world.Request()));

        _world.Settings = new PluginConfiguration { HidePlugins = true };
        Directory.CreateDirectory(_world.Paths.Folder);
        await File.WriteAllTextAsync(_world.Paths.KillSwitch, string.Empty, TestContext.Current.CancellationToken);
        Assert.Equal(Everything, await Find(_world.Request()));
    }

    [Fact]
    public async Task WhatPeopleSignInWithStays_AndWhatAnAdminShows()
    {
        Assert.True(LockdownSettings.From(new PluginConfiguration { ShownToStrangers = null! }, new ModuleRegistry()).ShowsToStrangers("Jellyfin.Plugin.SsoAuthentication/SSO.OidPost"));

        _world.Settings.ShownToStrangers = [Id];
        _world.Set();
        Assert.Equal("open " + JellyfinsOwn, await Find(_world.Request()));
    }

    [Fact]
    public async Task WhoeverIsSignedInFindsEverything()
    {
        var (user, token) = _world.SignIn();
        var http = _world.Request();
        http.User = JellyfinClaims.For(user, token);
        Assert.Equal(Everything, await Find(http));

        var asKey = _world.Request();
        asKey.Request.Headers["X-Api-Key"] = token;
        Assert.Equal(Everything, await Find(asKey));
        Assert.Equal(Everything, await Find(_world.Request("api_key=" + token)));
        Assert.Equal(JellyfinsOwn, await Find(_world.Request("api_key=" + new string('0', 32))));
    }

    [Fact]
    public async Task NobodyIsAStrangerForADayWhereSomeoneWasSignedIn()
    {
        var (user, token) = _world.SignIn();
        var http = _world.Request();
        http.User = JellyfinClaims.For(user, token);
        _world.Get<RecentLoginFilter>().OnResourceExecuting(new ResourceExecutingContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), [], []));

        Assert.Equal(Everything, await Find(_world.Request()));
        var elsewhere = _world.Request();
        elsewhere.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.8");
        Assert.Equal(JellyfinsOwn, await Find(elsewhere));

        // An address that may be a proxy's is everyone's.
        var proxied = _world.Request();
        proxied.Request.Headers["X-Forwarded-For"] = "198.51.100.1";
        Assert.Equal(JellyfinsOwn, await Find(proxied));

        _world.Clock.Now += Strangers.Remembered;
        Assert.Equal(JellyfinsOwn, await Find(_world.Request()));
    }

    [Fact]
    public async Task SigningInIsEnough()
    {
        var (user, token) = _world.SignIn();
        var action = new ActionContext(_world.Request(), new RouteData(), new ActionDescriptor());
        async Task<string> After(object? answer)
        {
            _world.Get<RecentLoginFilter>().OnResourceExecuted(new ResourceExecutedContext(action, []) { Result = new ObjectResult(answer) });
            return await Find(_world.Request());
        }

        Assert.Equal(JellyfinsOwn, await After("Wrong password"));
        Assert.Equal(JellyfinsOwn, await After(new AuthenticationResult { AccessToken = token }));
        Assert.Equal(JellyfinsOwn, await After(new AuthenticationResult { User = new UserDto { Id = user.Id } }));
        Assert.Equal(Everything, await After(new AuthenticationResult { User = new UserDto { Id = user.Id }, AccessToken = token }));
    }

    [Fact]
    public async Task TheServerItselfAndTheAllowListAreNoStrangers()
    {
        var server = _world.Request();
        server.Connection.RemoteIpAddress = IPAddress.Loopback;
        Assert.Equal(Everything, await Find(server));

        _world.Settings.LoginNetworks = ["203.0.113.0/24"];
        _world.Set();
        Assert.Equal(Everything, await Find(_world.Request()));
    }

    [Fact]
    public async Task WhoeverCannotBeCheckedIsAStranger()
    {
        _world.Authorization.Configure().GetAuthorizationInfo(Arg.Any<HttpRequest>()).ThrowsAsync(new InvalidOperationException("no database"));

        Assert.Equal(JellyfinsOwn, await Find(_world.Request("api_key=" + new string('0', 32))));
        Assert.Contains(_world.Log.Lines, line => line == "Error: Could not tell whether a request is from a stranger, and hid the plugins from it no database");
    }

    [Fact]
    public void OnlyWhatCanBeHiddenIsLookedAt()
    {
        var policy = _world.Get<IEnumerable<MatcherPolicy>>().OfType<HiddenEndpointPolicy>().Single();

        Assert.True(policy.AppliesToEndpoints([_jellyfins, _signedIn]));
        Assert.True(policy.AppliesToEndpoints([_notAllowed]));
        Assert.False(policy.AppliesToEndpoints([_jellyfins, Route()]));
        Assert.Equal(int.MaxValue, policy.Order);
    }

    [Theory]
    [InlineData("Dashboard", "GetDashboardConfigurationPage", true)]
    [InlineData("Plugins", "GetPluginImage", true)]
    [InlineData("System", "GetPublicSystemInfo", false)]
    [InlineData("Calendar", "GetImage", false)]
    public async Task PluginPagesAreNotThereForStrangers(string controller, string action, bool hidden)
    {
        async Task<IActionResult?> Ask(DefaultHttpContext http)
        {
            var context = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ControllerActionDescriptor { ControllerName = controller, ActionName = action }), []);
            await _world.Get<HiddenPluginPageFilter>().OnAuthorizationAsync(context);
            return context.Result;
        }

        // Its own page is no exception: its name would tell.
        Assert.Equal(hidden, await Ask(_world.Request("name=" + Plugin.PageName)) is NotFoundResult);
        Assert.Equal(hidden ? 1 : 0, _world.Get<ActivityLog>().Entries.Count);

        var (user, token) = _world.SignIn();
        var http = _world.Request();
        http.User = JellyfinClaims.For(user, token);
        Assert.Null(await Ask(http));
        _world.Settings = new PluginConfiguration();
        Assert.Null(await Ask(_world.Request()));
    }

    [Fact]
    public void TheirSettingsPagesWouldGoToo()
    {
        var hiding = new PluginConfiguration { HidePlugins = true };
        var http = _world.Request();
        Assert.Empty(LockdownSettings.Problems(hiding, new ModuleRegistry(), http));

        http.Request.Headers["X-Forwarded-For"] = "198.51.100.1";
        Assert.StartsWith("Lockdown cannot tell your address", Assert.Single(LockdownSettings.Problems(hiding, new ModuleRegistry(), http)), StringComparison.Ordinal);
        Assert.Empty(LockdownSettings.Problems(new PluginConfiguration(), new ModuleRegistry(), http));
        Assert.Empty(LockdownSettings.Problems(hiding, new ModuleRegistry(), null));
    }

    [Fact]
    public async Task TheLogSaysSo()
    {
        await _world.Get<StartupAudit>().StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Information: Lockdown is hiding plugins from strangers", _world.Log.Lines[^1]);
    }

    [Theory]
    [InlineData("/web/")]
    [InlineData("/web/index.html")]
    [InlineData("/jellyfin/Web//Index.html")]
    public async Task AStrangerGetsJellyfinWebsOwnPage(string path)
    {
        var (http, seen) = await Visit(path);

        Assert.Equal(Page.Replace("</head>", StrangerPage.Loader + "</head>", StringComparison.Ordinal), Body(http));
        Assert.Equal(Encoding.UTF8.GetByteCount(Body(http)), http.Response.ContentLength);
        Assert.Equal(("text/html", "no-cache"), (http.Response.ContentType, http.Response.Headers.CacheControl.ToString()));
        Assert.Equal(["Cache-Control", "Content-Length", "Content-Type"], http.Response.Headers.Keys.Order());
        Assert.False(seen!.Headers.ContainsKey("If-None-Match") || seen.Headers.ContainsKey("Accept-Encoding"));
    }

    [Fact]
    public async Task OnlyItsHeadersIfThatIsAllTheyAskedFor()
    {
        var (http, _) = await Visit("/web/", method: "HEAD");

        Assert.Empty(Body(http));
        Assert.Null(http.Response.ContentLength);
        Assert.False(http.Response.Headers.ContainsKey("ETag"));
    }

    [Theory]
    [InlineData("/web/main.bundle.js", false)]
    [InlineData("/web/", true)]
    public async Task EverythingElseIsAsItWas(string path, bool signedIn)
    {
        var (http, seen) = await Visit(path, signedIn);

        Assert.Equal(Changed, Body(http));
        Assert.Equal("\"1\"", http.Response.Headers.ETag);
        Assert.True(seen!.Headers.ContainsKey("If-None-Match"));
    }

    [Fact]
    public async Task APageThatIsNotThereIsLeftAlone()
    {
        var (http, _) = await Visit("/web/", status: StatusCodes.Status404NotFound);

        Assert.Equal(Changed, Body(http));
        Assert.Equal(StatusCodes.Status404NotFound, http.Response.StatusCode);
    }

    [Theory]
    [InlineData("/api-docs/openapi.json", "/api-docs")]
    [InlineData("/jellyfin//API-docs/swagger/index.html", "/jellyfin//API-docs")]
    public async Task TheListOfTheApiIsNotThere(string path, string asked)
    {
        Assert.Equal(asked, (await Visit(path)).Seen!.Path);
        Assert.Equal(path, (await Visit(path, signedIn: true)).Seen!.Path);
    }

    [Theory]
    [InlineData("<body>no head<script>1</script></body>", "<body>no head</body>")]
    [InlineData("<script src=https://elsewhere/web/x.js></script>\n<LINK HREF='/theme.css'>\n<script src=\"//elsewhere/web/x.js\"></script><script src=\"http://[\"></script><i>", "<i>")]
    [InlineData("<script src=/web/own.js></script><script src=\"/jellyfin/web/own.js\"></script>", "<script src=/web/own.js></script><script src=\"/jellyfin/web/own.js\"></script>")]
    [InlineData("<script src=\"configurationpage?name=Lockdown\"></script>", "")]
    public void WhatWasAddedIsTakenOut(string page, string expected) => Assert.Equal(expected, CleanPage(_world, page));

    [Theory]
    [InlineData("../Calendar/GetImage?a=1&amp;b=2", true)]
    [InlineData("/jellyfin/calendar/GetImage", true)]
    [InlineData("../Calendar/GetImages", false)]
    [InlineData("../Calendar/GetClient", false)]
    public async Task WhatStrangersCanSeeStaysInThePage(string address, bool stays)
    {
        using var world = new World([.. new[] { _open, Plugins("GetClient") }.Select(endpoint => endpoint.Metadata.GetRequiredMetadata<ControllerActionDescriptor>())]);
        world.Settings.ShownToStrangers = [Id];
        await world.Get<StartupAudit>().StartAsync(TestContext.Current.CancellationToken);
        var tag = $"<script src=\"{address}\"></script>";

        Assert.Equal(stays ? tag : string.Empty, CleanPage(world, tag));
    }

    [Fact]
    public void WhatStrangersGetNamesNothing()
    {
        Assert.StartsWith("<script>(function () {", StrangerPage.Loader, StringComparison.Ordinal);
        Assert.DoesNotContain("lockdown", StrangerPage.Loader, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("plugin", StrangerPage.Loader, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("//", StrangerPage.Loader, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ItSeesAPageAfterEveryOtherPlugin()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IStartupFilter, Other>();
        new PluginServiceRegistrator().RegisterServices(services, Substitute.For<MediaBrowser.Controller.IServerApplicationHost>());
        var first = services.First(service => service.ServiceType == typeof(IStartupFilter));
        Assert.Equal(typeof(StrangerPageStartupFilter), first.ImplementationType);

        // Once put in place, a request goes through it, and through what works out addresses, once.
        var app = new ApplicationBuilder(new ServiceCollection()
            .AddLogging()
            .AddSingleton(_world.Get<Strangers>())
            .AddSingleton(_world.Get<StartupAudit>())
            .AddSingleton(_world.Get<SettingsStore>())
            .Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
                options.KnownProxies.Add(IPAddress.Parse("203.0.113.7"));
            })
            .BuildServiceProvider());
        IPAddress? from = null;
        new StrangerPageStartupFilter().Configure(rest => rest.UseForwardedHeaders().Run(http =>
        {
            from = http.Connection.RemoteIpAddress;
            return Task.CompletedTask;
        }))(app);
        var http = _world.Request();
        http.Request.Headers["X-Forwarded-For"] = "192.0.2.1, 198.51.100.1";
        await app.Build()(http);

        Assert.Equal(IPAddress.Parse("198.51.100.1"), from);
    }

    // As plugins leave it: on disk, and in what the server sends.
    private static string Changed => Page
        .Replace("</head>", "<link rel=\"stylesheet\" href=\"../Seasonals/a.css\" />\n<script defer src=\"../JavaScriptInjector/public.js\"></script></head>", StringComparison.Ordinal)
        .Replace("</body>", "<!-- BEGIN -->\n  <script>\nfetch('/x')\n</script>\n<!-- END -->\n</body>", StringComparison.Ordinal);

    private static string CleanPage(World world, string page)
        => new StrangerPage(_ => Task.CompletedTask, world.Get<Strangers>(), world.Get<StartupAudit>(), world.Get<SettingsStore>()).Clean(page, "/jellyfin");

    private static string Body(HttpContext http) => Encoding.UTF8.GetString(((MemoryStream)http.Response.Body).ToArray());

    private static Endpoint Plugins(string name, params object[] metadata)
        => Route(
        [
            new ControllerActionDescriptor
            {
                ControllerName = "Calendar",
                ActionName = name,
                AttributeRouteInfo = new AttributeRouteInfo { Template = "Calendar/" + name },
                EndpointMetadata = metadata,
                ControllerTypeInfo = typeof(HidingTests).GetTypeInfo()
            }
        ]);

    private static RouteEndpoint Route(params object[] metadata)
        => new(_ => Task.CompletedTask, RoutePatternFactory.Parse("/x"), 0, new EndpointMetadataCollection(metadata), null);

    // The server's own controllers are in an assembly that plugins are not built against.
    private static TypeInfo JellyfinType(string assembly)
        => System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(assembly), System.Reflection.Emit.AssemblyBuilderAccess.Run)
            .DefineDynamicModule(assembly).DefineType("SystemController").CreateTypeInfo();

    // Which of a plugin's two endpoints, a 405 and one of Jellyfin's own the server still finds.
    private async Task<string> Find(HttpContext http)
    {
        var candidates = new CandidateSet([_open, _signedIn, _notAllowed, _jellyfins], [[], [], [], []], [0, 0, 0, 0]);
        await _world.Get<IEnumerable<MatcherPolicy>>().OfType<HiddenEndpointPolicy>().Single().ApplyAsync(http, candidates);
        return string.Join(' ', Everything.Split(' ').Where((_, i) => candidates.IsValidCandidate(i)));
    }

    private async Task<(DefaultHttpContext Http, HttpRequest? Seen)> Visit(string path, bool signedIn = false, int status = 200, string method = "GET")
    {
        var http = _world.Request();
        var login = AuthenticateResult.NoResult();
        if (signedIn)
        {
            var (user, token) = _world.SignIn();
            login = AuthenticateResult.Success(new AuthenticationTicket(JellyfinClaims.For(user, token), "Jellyfin"));
        }

        var authentication = Substitute.For<IAuthenticationService>();
        authentication.AuthenticateAsync(http, null).Returns(login);
        http.RequestServices = new ServiceCollection().AddSingleton(authentication).BuildServiceProvider();
        http.Request.Method = method;
        http.Request.Path = path;
        http.Request.Headers.AcceptEncoding = "br";
        http.Request.Headers.IfNoneMatch = "\"1\"";
        http.Response.Body = new MemoryStream();

        HttpRequest? seen = null;
        var file = Path.Combine(_world.Folder, "index.html");
        await File.WriteAllTextAsync(file, Changed, TestContext.Current.CancellationToken);
        await new StrangerPage(
            async context =>
            {
                seen = context.Request;
                context.Response.StatusCode = status;
                context.Response.ContentType = "text/html;charset=utf-8";
                context.Response.Headers.CacheControl = "no-cache";
                context.Response.Headers.ETag = "\"1\"";
                context.Response.Headers.LastModified = "Thu, 31 Dec 2026 12:00:00 GMT";
                context.Response.Headers.AcceptRanges = "bytes";
                if (HttpMethods.IsGet(method))
                {
                    await context.Response.SendFileAsync(file);
                }
            },
            _world.Get<Strangers>(),
            _world.Get<StartupAudit>(),
            _world.Get<SettingsStore>()).InvokeAsync(http);
        return (http, seen);
    }

    private sealed class Other : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => next;
    }
}
