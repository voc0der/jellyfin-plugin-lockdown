using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Filters;
using Jellyfin.Plugin.Lockdown.Modules;
using Jellyfin.Plugin.Lockdown.Notifications;
using Jellyfin.Plugin.Lockdown.Rules;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Jellyfin.Plugin.Lockdown;

/// <summary>
/// Adds the plugin's services to the server, and its filters to every action.
/// </summary>
public sealed class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.TryAddSingleton(TimeProvider.System);
        serviceCollection.AddSingleton<LockdownPaths>();
        serviceCollection.AddSingleton<ModuleRegistry>(_ => new ModuleRegistry());
        serviceCollection.AddSingleton<SettingsStore>();
        serviceCollection.AddSingleton<KillSwitch>();

        serviceCollection.AddSingleton<LoginRules>();
        serviceCollection.AddSingleton<LegacyTokenReader>();
        serviceCollection.AddSingleton<GrantStore>();
        serviceCollection.AddSingleton<PlaylistGrants>();
        serviceCollection.AddSingleton<RecentLogins>();
        serviceCollection.AddSingleton<TagSigner>();
        serviceCollection.AddSingleton<CredentialResolver>();
        serviceCollection.AddSingleton<ImageTagVerifier>();
        serviceCollection.AddSingleton<DecisionCache>();

        serviceCollection.AddSingleton<ClientAddress>();
        serviceCollection.AddSingleton<IModuleRule, CredentialRule>();
        serviceCollection.AddSingleton<IModuleRule, PublicUsersRule>();
        serviceCollection.AddSingleton<IModuleRule, NetworkRule>();
        serviceCollection.AddSingleton<IModuleRule, LoginRule>();

        serviceCollection.AddSingleton<Strangers>();
        serviceCollection.TryAddEnumerable(ServiceDescriptor.Singleton<MatcherPolicy, HiddenEndpointPolicy>());

        // The first one sees what all the others made of a page.
        serviceCollection.Insert(0, ServiceDescriptor.Transient<IStartupFilter, StrangerPageStartupFilter>());

        serviceCollection.AddSingleton<ActivityLog>();
        serviceCollection.AddSingleton<StartupAudit>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<StartupAudit>());
        serviceCollection.AddHostedService<GrantRenewal>();
        serviceCollection.AddSingleton<WebhookBridge>();
        serviceCollection.AddSingleton<ActivityNotifier>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<ActivityNotifier>());

        serviceCollection.AddSingleton<HiddenPluginPageFilter>();
        serviceCollection.AddSingleton<LockdownAuthorizationFilter>();
        serviceCollection.AddSingleton<PlaybackInfoFilter>();
        serviceCollection.AddSingleton<LivePlaylistFilter>();
        serviceCollection.AddSingleton<PublicUsersResultFilter>();
        serviceCollection.AddSingleton<RecentLoginFilter>();
        serviceCollection.AddSingleton<WebhookPageFilter>();
        serviceCollection.PostConfigure<MvcOptions>(options =>
        {
            options.Filters.AddService<HiddenPluginPageFilter>();
            options.Filters.AddService<LockdownAuthorizationFilter>();
            options.Filters.AddService<PlaybackInfoFilter>();
            options.Filters.AddService<LivePlaylistFilter>();
            options.Filters.AddService<PublicUsersResultFilter>();
            options.Filters.AddService<RecentLoginFilter>();
            options.Filters.AddService<WebhookPageFilter>();
        });
    }
}
