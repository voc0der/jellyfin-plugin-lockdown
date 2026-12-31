using System.Net;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Filters;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Jellyfin.Plugin.Lockdown.Tests;

public sealed class PluginTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lockdown-tests").FullName;
    private readonly IXmlSerializer _xml = Substitute.For<IXmlSerializer>();
    private readonly Plugin _plugin;

    public PluginTests()
    {
        var paths = Substitute.For<IApplicationPaths>();
        paths.PluginsPath.Returns(_folder);
        paths.PluginConfigurationsPath.Returns(_folder);
        _xml.DeserializeFromFile(typeof(PluginConfiguration), Arg.Any<string>()).Returns(_ => new PluginConfiguration());
        _plugin = new Plugin(paths, _xml);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void ThePluginNamesItself()
    {
        Assert.Equal("Lockdown", _plugin.Name);
        Assert.Equal(Guid.Parse("39ab642a-44c3-43b0-8352-a90a9394c4ae"), _plugin.Id);
        Assert.NotEmpty(_plugin.Description);
        Assert.Same(_plugin, Plugin.Current);
    }

    [Fact]
    public void ItsSettingsPageIsInTheAssembly()
    {
        var page = Assert.Single(_plugin.GetPages());

        Assert.Equal("Lockdown", page.Name);
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream(page.EmbeddedResourcePath);
        Assert.NotNull(stream);
    }

    [Fact]
    public void SavedSettingsAreUsedAtOnce()
    {
        var store = new SettingsStore(new ModuleRegistry());
        var before = store.Current;
        Assert.Same(before, store.Current);

        store.Save(new PluginConfiguration { GrantHours = 12 });

        Assert.Equal(TimeSpan.FromHours(12), store.Current.GrantLifetime);
        Assert.Equal(12, store.Saved.GrantHours);
        _xml.Received().SerializeToFile(Arg.Is<object>(saved => ((PluginConfiguration)saved).GrantHours == 12), Arg.Any<string>());
    }

    [Fact]
    public void BadSettingsAreRefusedWhoeverSendsThem()
    {
        var error = Assert.Throws<ArgumentException>(() => _plugin.UpdateConfiguration(new PluginConfiguration { GrantHours = 0 }));

        Assert.Contains("between 1 and 168 hours", error.Message);
        Assert.Equal(6, _plugin.Configuration.GrantHours);
    }

    [Fact]
    public void NobodyLocksThemselvesOutThroughJellyfinsOwnEndpointEither()
    {
        var restricted = new PluginConfiguration
        {
            Modules = [new ModuleSetting { Id = "PasswordLogin", Mode = "RestrictToNetworks" }],
            LoginNetworks = ["10.0.0.0/8"]
        };
        var request = new DefaultHttpContext();
        request.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        var accessor = new HttpContextAccessor { HttpContext = request };
        try
        {
            var error = Assert.Throws<ArgumentException>(() => _plugin.UpdateConfiguration(restricted));
            Assert.Contains("Your own address, 203.0.113.7, is not on", error.Message);
        }
        finally
        {
            accessor.HttpContext = null;
        }

        // With no request there is nobody to lock out.
        _plugin.UpdateConfiguration(restricted);
        Assert.Same(restricted, _plugin.Configuration);
    }

    [Fact]
    public void TheFiltersAreAddedToEveryAction()
    {
        using var world = new World();

        var filters = world.Get<IOptions<MvcOptions>>().Value.Filters
            .Cast<ServiceFilterAttribute>()
            .Select(filter => filter.CreateInstance(world.Get<IServiceProvider>()));

        Assert.Collection(
            filters,
            filter => Assert.Same(world.Get<HiddenPluginPageFilter>(), filter),
            filter => Assert.Same(world.Get<LockdownAuthorizationFilter>(), filter),
            filter => Assert.Same(world.Get<PlaybackInfoFilter>(), filter),
            filter => Assert.Same(world.Get<LivePlaylistFilter>(), filter),
            filter => Assert.Same(world.Get<PublicUsersResultFilter>(), filter),
            filter => Assert.Same(world.Get<RecentLoginFilter>(), filter),
            filter => Assert.Same(world.Get<WebhookPageFilter>(), filter));
    }
}
